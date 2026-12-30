using ThorPdf.Core.Ipc;

namespace ThorPdf.Core.Comparison;

/// <summary>Lo que se comprobó mirando.</summary>
/// <param name="Pages">Páginas reconocidas que se miraron junto a la suya del otro documento.</param>
/// <param name="Misread">Palabras que el OCR leyó de otra manera, o que no leyó, y que se ven iguales en las dos páginas.</param>
/// <param name="Noise">Lo que el OCR creyó leer en un logotipo, una raya o una mancha que está igual en las dos.</param>
public sealed record ScanChecks(int Pages, int Misread, int Noise)
{
    /// <summary>Lo que se vio de las imágenes en cada página reconocida del anterior o del nuevo.</summary>
    internal IReadOnlyDictionary<(bool Old, int Page), SeenPage> Seen { get; init; } = new Dictionary<(bool, int), SeenPage>();
}

/// <summary>Una imagen de la página digital, buscada en la foto de la misma página.</summary>
/// <param name="There">Su lugar en la foto.</param>
/// <param name="Empty">En la foto, ahí no hay nada.</param>
internal sealed record SeenFigure(ComparedFigure Figure, SameZone Same, ComparedFigure There, bool Empty);

/// <param name="Ink">Lo dibujado que solo está en la foto: un timbre, una firma, una nota a mano.</param>
internal sealed record SeenPage(IReadOnlyList<SeenFigure> Figures, IReadOnlyList<ComparedFigure> Ink);

/// <summary>
/// Comprueba con los ojos lo que leyó un OCR. Una página digital y su foto dicen lo mismo, pero el OCR lee un logotipo como texto, se salta los puntos de un índice y recorre una tabla por columnas: con
/// 223 páginas iguales salían más de setecientos cambios. Aquí cada palabra se busca en su lugar de la otra hoja: si el texto coincide, o si las dos <em>se ven</em> iguales, es la misma, diga lo que diga
/// el OCR. Lo que no se ve igual se deja como se leyó, y sigue siendo un cambio. Nunca se da por igual algo solo porque se parece al leerlo.
/// </summary>
public sealed class ScanReading
{
    /// <summary>Dos hojas que muestran lo mismo, y cómo hay que dibujarlas para que la letra quede del mismo tamaño.</summary>
    public sealed record Pair(int ModelPage, int ReadPage, RenderPartRequest Model, RenderPartRequest Read)
    {
        internal PageFit Fit { get; init; }
    }

    /// <summary>De una hoja a la otra, en puntos tipográficos.</summary>
    internal readonly record struct PageFit(SheetFit Map, bool Known);

    private const float Pixels = SheetImage.Dpi / 72f;

    /// <summary>Palabras que coinciden desde las que dos páginas son la misma sin mirar nada más.</summary>
    private const int EnoughVotes = 4;

    /// <summary>Cuántas cosas se miran a la vez. Se deja libre un procesador para la ventana.</summary>
    internal static readonly int Hands = Math.Clamp(Environment.ProcessorCount - 1, 1, 4);

    private enum State : byte { Open, Matched, Seen }

    private sealed class Word(ComparedWord value, int order, int line)
    {
        public readonly ComparedWord Value = value;

        /// <summary>Su lugar en el texto; en un encabezado o pie, el renglón en <see cref="Line"/>.</summary>
        public readonly int Order = order;
        public readonly int Line = line;
        public State State;
        public Word? Other;
        public (float X0, float Y0, float X1, float Y1) Box;
        public bool Dropped;

        /// <summary>Las del otro documento que se ven en su lugar, si el OCR las leyó como esta.</summary>
        public List<Word>? Means;

        /// <summary>La página en que se ve sin que el OCR la leyera; −1 si no pasó.</summary>
        public int SkippedIn = -1;

        /// <summary>Es de un párrafo que cambió de lugar: ya se sabe adónde fue, y mirarlo palabra por palabra lo desarmaría.</summary>
        public bool Moved;

        /// <summary>Cuánto más allá de su lugar se la encontró, en puntos de la imagen: un texto nuevo corre lo que sigue.</summary>
        public (float X, float Y) Shift;

        /// <summary>Las dos hojas se parecen ahí, pero no lo bastante para afirmarlo: tiene una cifra.</summary>
        public bool Unsure;
    }

    private readonly ComparisonResult _first;
    private readonly bool _readIsNew;
    private readonly ComparedText _model, _read;
    private readonly IReadOnlyList<(float W, float H)> _modelSizes, _readSizes;
    private readonly List<Word>[] _modelPages, _readPages;
    private readonly List<Pair> _pairs = [];
    private readonly HashSet<int> _done = [];

    /// <summary>Páginas en que el texto no está en el mismo lugar que en el otro documento.</summary>
    private readonly HashSet<int> _flowed = [];
    private readonly Dictionary<(bool, int), SeenPage> _seen = [];
    private readonly Dictionary<int, HashSet<int>> _pagesOfModel = [];
    private int _misread, _noise;

    /// <summary>Las páginas que hay que dibujar y mirar, en orden.</summary>
    public IReadOnlyList<Pair> Pairs => _pairs;

    /// <param name="result">Lo que dio comparar solo el texto.</param>
    /// <param name="readIsNew">Cuál de los dos se comprueba: el nuevo, o el anterior.</param>
    /// <param name="oldSizes">El tamaño de cada página, en puntos, tal como se ve.</param>
    /// <returns>Null si no hay nada que mirar.</returns>
    public static ScanReading? Plan(ComparisonResult result, bool readIsNew, IReadOnlyList<(float W, float H)> oldSizes, IReadOnlyList<(float W, float H)> newSizes)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(oldSizes);
        ArgumentNullException.ThrowIfNull(newSizes);
        if ((readIsNew ? result.New : result.Old).RecognizedPages == 0 || result.Unrelated) return null;
        var plan = new ScanReading(result, readIsNew, oldSizes, newSizes);
        return plan._pairs.Count == 0 ? null : plan;
    }

    private ScanReading(ComparisonResult result, bool readIsNew, IReadOnlyList<(float W, float H)> oldSizes, IReadOnlyList<(float W, float H)> newSizes)
    {
        (_first, _readIsNew) = (result, readIsNew);
        (_model, _read) = readIsNew ? (result.Old, result.New) : (result.New, result.Old);
        (_modelSizes, _readSizes) = readIsNew ? (oldSizes, newSizes) : (newSizes, oldSizes);
        if (_modelSizes.Count != _model.PageCount || _readSizes.Count != _read.PageCount) throw new ArgumentException("Falta el tamaño de alguna página.");
        (_modelPages, _readPages) = (PagesOf(_model, _modelSizes), PagesOf(_read, _readSizes));
        MatchByText();
        FindPairs();
    }

    private static List<Word>[] PagesOf(ComparedText text, IReadOnlyList<(float W, float H)> sizes)
    {
        var pages = new List<Word>[text.PageCount];
        for (int i = 0; i < pages.Length; i++) pages[i] = [];
        // Primero el texto, en orden; al final, los encabezados y pies.
        for (int i = 0; i < text.Words.Count; i++) Add(text.Words[i], i, -1);
        for (int l = 0; l < text.Running.Count; l++)
        {
            foreach (var (_, span) in text.Running[l].Places) for (int i = span.Start; i < span.End; i++) Add(text.RunningWords[i], i, l);
        }
        return pages;

        void Add(in ComparedWord w, int order, int line)
        {
            var (pw, ph) = sizes[w.Page];
            pages[w.Page].Add(new Word(w, order, line) { Box = (w.X * pw, w.Y * ph, (w.X + w.W) * pw, (w.Y + w.H) * ph) });
        }
    }

    /// <summary>Lo que la comparación del texto ya encontró igual.</summary>
    private void MatchByText()
    {
        var (model, read) = (Body(_modelPages), Body(_readPages));
        foreach (var kept in _first.Kept)
        {
            var (m0, m1, r0, r1) = _readIsNew ? (kept.OldStart, kept.OldEnd, kept.NewStart, kept.NewEnd) : (kept.NewStart, kept.NewEnd, kept.OldStart, kept.OldEnd);
            for (int m = m0, r = r0; m < m1 && r < r1;)
            {
                if (model[m].Value.Text == read[r].Value.Text)
                {
                    Join(model[m++], read[r++]);
                    continue;
                }
                // La misma, cortada de otra manera: se busca dónde vuelven a coincidir.
                (int M, int R) next = (1, 1);
                for (int far = 1; far <= 8 && next == (1, 1); far++)
                {
                    for (int k = 0; k <= far; k++)
                    {
                        if (Meet(m + far, r + k)) next = (far, k);
                        else if (Meet(m + k, r + far)) next = (k, far);
                        else continue;
                        break;
                    }
                }
                (m, r) = (m + next.M, r + next.R);
            }

            bool Meet(int m, int r) => m < m1 && r < r1 && model[m].Value.Text == read[r].Value.Text && (m + 1 >= m1 || r + 1 >= r1 || model[m + 1].Value.Text == read[r + 1].Value.Text || model[m].Value.Text.Length > 6);
        }

        foreach (var moved in _first.Changes.Where(c => c.Kind == ChangeKind.Moved))
        {
            var (m, r) = _readIsNew ? (moved.Old, moved.New) : (moved.New, moved.Old);
            foreach (var w in model[m.Start..m.End].Concat(read[r.Start..r.End])) w.Moved = true;
        }

        static Word[] Body(List<Word>[] pages) => [.. pages.SelectMany(p => p.Where(w => w.Line < 0))];
    }

    private static void Join(Word model, Word read)
    {
        (model.State, read.State) = (State.Matched, State.Matched);
        (model.Other, read.Other) = (read, model);
    }

    private static void Part(Word model)
    {
        if (model.Other is { } read) (read.State, read.Other) = (State.Open, null);
        (model.State, model.Other) = (State.Open, null);
    }

    // ---------------------------------------------------------------- Qué página es cuál

    private void FindPairs()
    {
        var votes = new Dictionary<(int Model, int Read), int>();
        foreach (var page in _modelPages)
        {
            foreach (var w in page)
            {
                if (w.Other is null) continue;
                var key = (w.Value.Page, w.Other.Value.Page);
                votes[key] = votes.GetValueOrDefault(key) + 1;
            }
        }
        // Una página que se movió entera ya se sabe adónde fue.
        foreach (var moved in _first.Changes.Where(c => c.Kind == ChangeKind.PageMoved)) votes[_readIsNew ? (moved.OldPage, moved.NewPage) : (moved.NewPage, moved.OldPage)] = 100;

        var main = new int[_read.PageCount];
        Array.Fill(main, -1);
        foreach (var g in votes.Where(v => v.Value >= EnoughVotes).GroupBy(v => v.Key.Read)) main[g.Key] = g.MaxBy(v => v.Value).Key.Model;
        FillGaps(main);

        var found = new SortedSet<(int Read, int Model)>();
        for (int r = 0; r < main.Length; r++) if (main[r] >= 0) found.Add((r, main[r]));
        // Si el texto se corrió, parte de una página está en la siguiente.
        foreach (var (key, count) in votes) if (count >= 2 * EnoughVotes) found.Add((key.Read, key.Model));

        var usual = new Dictionary<((int, int), (int, int)), SheetFit>();
        var fits = new List<((int Read, int Model) Pages, SheetFit? Fit)>();
        foreach (var pages in found)
        {
            // Si las dos se leyeron con un OCR, basta mirarlas una vez.
            if (!_read.IsRecognized(pages.Read) || (!_readIsNew && _model.IsRecognized(pages.Model))) continue;
            var fit = FitOf(pages.Model, pages.Read);
            fits.Add((pages, fit));
            if (fit is { } f) usual.TryAdd((Size(_modelSizes[pages.Model]), Size(_readSizes[pages.Read])), f);
        }
        foreach (var (pages, fit) in fits)
        {
            var (mw, mh) = _modelSizes[pages.Model];
            var (rw, rh) = _readSizes[pages.Read];
            if (mw < 1 || mh < 1 || rw < 1 || rh < 1) continue;
            // Sin palabras que lo digan, como las demás de su tamaño; y si no hay, ajustada al papel y centrada.
            float least = Math.Min(rw / mw, rh / mh);
            var map = fit ?? (usual.TryGetValue((Size((mw, mh)), Size((rw, rh))), out var other) ? other : new SheetFit(least, 0, (rw - mw * least) / 2, (rh - mh * least) / 2));
            float scale = MathF.Sqrt(map.A * map.A + map.B * map.B);
            if (scale is < 0.2f or > 5f) continue;
            if (!Pixel(mw, mh, 1, out int w0, out int h0) || !Pixel(rw, rh, 1 / scale, out int w1, out int h1)) continue;
            if (found.Count(f => f.Model == pages.Model) > 1 || found.Count(f => f.Read == pages.Read) > 1) _flowed.Add(pages.Read);
            _pairs.Add(new Pair(pages.Model, pages.Read, Whole(pages.Model, w0, h0), Whole(pages.Read, w1, h1)) { Fit = new PageFit(map, fit is not null) });
        }

        static (int, int) Size((float W, float H) s) => ((int)MathF.Round(s.W), (int)MathF.Round(s.H));
        static RenderPartRequest Whole(int page, int w, int h) => new(page, 0, 0, 1, 1, w, h, WithText: true, Reading: true);
        static bool Pixel(float w, float h, float scale, out int pw, out int ph)
        {
            (pw, ph) = ((int)MathF.Round(w * scale * Pixels), (int)MathF.Round(h * scale * Pixels));
            return pw >= 16 && ph >= 16 && (long)pw * ph <= 40_000_000; // un plano enorme se compara solo por su texto
        }
    }

    /// <summary>Una lámina casi sin palabras está entre las dos que la rodean.</summary>
    private void FillGaps(int[] main)
    {
        for (int r = 0; r < main.Length; r++)
        {
            if (main[r] >= 0) continue;
            int from = r;
            while (r + 1 < main.Length && main[r + 1] < 0) r++;
            int before = from == 0 ? -1 : main[from - 1], after = r + 1 < main.Length ? main[r + 1] : _model.PageCount;
            if (after - before == r - from + 2) // la misma cantidad de páginas en los dos
            {
                for (int i = from; i <= r; i++) main[i] = before + 1 + i - from;
                continue;
            }
            // Se agregó o se quitó alguna: la que más palabras comparta.
            for (int i = from; i <= r; i++)
            {
                var words = _readPages[i].Select(w => w.Value.Text).Where(t => t.Length > 2).ToHashSet();
                var best = Enumerable.Range(before + 1, Math.Clamp(after - before - 1, 0, 40)).Where(m => m < _model.PageCount && !main.Contains(m))
                    .Select(m => (Page: m, Shared: Shared(words, _modelPages[m]))).OrderByDescending(m => m.Shared).FirstOrDefault((-1, 0));
                if (best.Item2 > 0.35) main[i] = best.Item1;
            }
        }

        static double Shared(HashSet<string> words, List<Word> page)
        {
            var other = page.Select(w => w.Value.Text).Where(t => t.Length > 2).ToHashSet();
            return words.Count == 0 || other.Count == 0 ? 0 : 2.0 * other.Count(words.Contains) / (words.Count + other.Count);
        }
    }

    /// <summary>La escala, el giro y el margen entre las dos hojas, según dónde quedaron las palabras que coinciden. Se usan medianas: alguna puede estar mal emparejada.</summary>
    private SheetFit? FitOf(int model, int read)
    {
        if (FitOf([.. _modelPages[model].Where(w => w.Other is { } o && o.Value.Page == read && w.Value.Text.Length > 1).Select(w => (Middle(w.Box), Middle(w.Other!.Box)))], 6) is { } fit) return fit;
        // Una lámina: lo que se lee una sola vez en cada hoja, contando el encabezado y el pie.
        var there = _readPages[read].GroupBy(w => w.Value.Text).Where(g => g.Count() == 1 && g.Key.Length > 1).ToDictionary(g => g.Key, g => g.First());
        return FitOf([.. _modelPages[model].GroupBy(w => w.Value.Text).Where(g => g.Count() == 1 && there.ContainsKey(g.Key)).Select(g => (Middle(g.First().Box), Middle(there[g.Key].Box)))], 4);
    }

    private static SheetFit? FitOf(List<((float X, float Y) M, (float X, float Y) R)> dots, int enough)
    {
        if (dots.Count < enough) return null;
        List<float> scales = [], turns = [];
        for (int step = dots.Count / 2; step >= Math.Max(1, dots.Count / 4); step--)
        {
            for (int i = 0; i + step < dots.Count && scales.Count < 4000; i++)
            {
                var (a, b) = (dots[i], dots[i + step]);
                float mx = b.M.X - a.M.X, my = b.M.Y - a.M.Y, rx = b.R.X - a.R.X, ry = b.R.Y - a.R.Y, long1 = MathF.Sqrt(mx * mx + my * my);
                if (long1 < 60) continue;
                scales.Add(MathF.Sqrt(rx * rx + ry * ry) / long1);
                turns.Add(MathF.Atan2(mx * ry - my * rx, mx * rx + my * ry));
            }
        }
        if (scales.Count < 3) return null;
        float scale = Median(scales), turn = Median(turns);
        if (MathF.Abs(turn) > 0.12f || scale is < 0.2f or > 5f) return null;
        var (map, off) = Placed(turn);
        // Una hoja derecha es lo corriente: el giro vale si de verdad acomoda mejor las palabras.
        if (Placed(0) is var (straight, plain) && plain <= off * 1.3f + 0.3f) map = straight;
        // Con pocas palabras, unas cuantas mal emparejadas bastan para calzar cualquier cosa: la mayoría tiene que caer en su lugar.
        int right = dots.Count(d => map.Map(d.M.X, d.M.Y) is var (x, y) && MathF.Abs(x - d.R.X) < 6 && MathF.Abs(y - d.R.Y) < 6);
        return right < enough || (dots.Count < 30 && right * 2 < dots.Count) ? null : map;

        (SheetFit Map, float Off) Placed(float turn)
        {
            var map = new SheetFit(scale * MathF.Cos(turn), scale * MathF.Sin(turn), 0, 0);
            map = map with { Dx = Median([.. dots.Select(d => d.R.X - map.Map(d.M.X, d.M.Y).X)]), Dy = Median([.. dots.Select(d => d.R.Y - map.Map(d.M.X, d.M.Y).Y)]) };
            return (map, Median([.. dots.Select(d => map.Map(d.M.X, d.M.Y) is var (x, y) ? MathF.Abs(x - d.R.X) + MathF.Abs(y - d.R.Y) : 0)]));
        }
    }

    private static (float X, float Y) Middle((float X0, float Y0, float X1, float Y1) b) => ((b.X0 + b.X1) / 2, (b.Y0 + b.Y1) / 2);

    private static float Median(List<float> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }

    // ---------------------------------------------------------------- Mirar

    /// <summary>Mira una página junto a la otra.</summary>
    public void Look(Pair pair, SheetImage model, SheetImage read)
    {
        ArgumentNullException.ThrowIfNull(pair);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(read);
        new Sheets(this, pair, model, read).Run();
    }

    private sealed class Sheets
    {
        private readonly ScanReading _all;
        private readonly Pair _pair;
        private readonly SheetImage _a, _b;
        private readonly List<Word> _model, _read;
        private readonly (float X, float Y) _toModel, _toRead;
        private SheetFit _fit;

        // Medido en 2.700 palabras a cinco calidades de foto, con un signo cambiado en cada una. Si falta o sobra uno, o cambian varios, la diferencia nunca bajó de 83. Si es un signo por otro
        // parecido, como «8» y «B» o «,» y «.», nunca bajó de 59 en letra de 10 puntos o más, de 47 en la de 9 y de 22 en la de 7. Lo que no cambió queda casi siempre bajo 35, y bajo 65 en una
        // foto hecha por otro programa.
        private const float Different = 65;

        /// <summary>Hasta dónde se acepta un signo parecido, según el alto de la letra en la imagen.</summary>
        private static float Alike(int height) => height >= 29 ? 48 : height >= 25 ? 40 : 30;

        /// <summary>En una foto buena se exige más.</summary>
        private float _most = 48;

        private float Limit(int height) => Math.Min(_most, Alike(height));

        /// <summary>Cuánto se corre cada parte de la página, si no es lo mismo en toda: un párrafo nuevo baja lo que sigue.</summary>
        private readonly List<(float X, float Y, float Dx, float Dy)> _moves = [];

        public Sheets(ScanReading all, Pair pair, SheetImage model, SheetImage read)
        {
            (_all, _pair, _a, _b) = (all, pair, model, read);
            (_model, _read) = (all._modelPages[pair.ModelPage], all._readPages[pair.ReadPage]);
            var (mw, mh) = all._modelSizes[pair.ModelPage];
            var (rw, rh) = all._readSizes[pair.ReadPage];
            (_toModel, _toRead) = ((model.Width / mw, model.Height / mh), (read.Width / rw, read.Height / rh));
            var m = pair.Fit.Map;
            float kx = _toRead.X / _toModel.X;
            _fit = new SheetFit(m.A * kx, m.B * kx, m.Dx * _toRead.X, m.Dy * _toRead.Y);
        }

        public void Run()
        {
            if (!Settle()) return;
            KeepAgreed();
            MatchByPlace();
            var unsure = _model.FindAll(w => w.State == State.Open && !w.Moved);
            bool[] alike = new bool[unsure.Count];
            // Mirar no cambia nada: se puede de a varias.
            Parallel.For(0, alike.Length, new ParallelOptions { MaxDegreeOfParallelism = Hands }, i => alike[i] = Same(unsure[i]));
            for (int i = 0; i < alike.Length; i++) if (alike[i]) unsure[i].State = State.Seen;
            List<Word> seen = unsure.FindAll(m => m.State == State.Seen), open = _model.FindAll(m => m.State == State.Open);
            // Lo que el OCR leyó y no está en el otro: si las dos hojas se ven iguales ahí, lo inventó.
            // Lo que se encontró en otra página, aquí es una palabra cualquiera: hay que verla.
            List<Word> known = _model.FindAll(m => m.Other?.Value.Page == _pair.ReadPage || seen.Contains(m)), dropped = _read.FindAll(w => w.State == State.Open && !w.Dropped && !w.Moved);
            int noise = 0;
            Parallel.ForEach(dropped, new ParallelOptions { MaxDegreeOfParallelism = Hands }, w =>
            {
                float told = Covered(w, seen);
                // Es lo que se leyó donde el otro dice algo que aquí no se ve igual: es el cambio.
                if (told < 0.6f && open.Exists(m => Over(Moved(m), On(w)) > 0.3f)) return;
                // Aunque casi todo sea de palabras comprobadas, lo que sobra también se mira: «US$» donde decía «$».
                var same = OnlyRules(w, seen) ? SameZone.Yes : SameBack(w, known);
                w.Unsure = same == SameZone.Unsure && told < 0.2f;
                if (same != SameZone.Yes) return;
                if (told < 0.2f) Interlocked.Increment(ref noise);
                w.Dropped = true;
            });
            // Lo que se leyó ahí tiene algo de más que no está en el otro: la palabra entera cambió.
            foreach (var w in _read)
            {
                if (w.State != State.Open || w.Dropped) continue;
                foreach (var m in seen) if (m.State == State.Seen && Over(Moved(m), On(w)) > 0.7f) m.State = State.Open;
            }
            _all._noise += noise;
            // Lo que se leyó mal, qué decía. También si esa palabra ya se encontró en otra página: el mismo pie está en todas.
            dropped.RemoveAll(w => !w.Dropped);
            foreach (var m in _model)
            {
                if (m.State == State.Open || m.Other?.Value.Page == _pair.ReadPage) continue;
                bool here = seen.Contains(m);
                if (dropped.Find(w => Over(Moved(m), On(w)) > 0.5f) is not { } there)
                {
                    if (here) m.SkippedIn = _pair.ReadPage;
                }
                else if (here || ZoneLook.Compare(_a, Zone(m), _b, _fit, 3).Score <= Different) (there.Means ??= []).Add(m);
            }
            foreach (var m in seen) m.Shift = default;
            if (_moves.Count >= 3 || _model.Exists(w => w.Moved) || _read.Exists(w => w.Moved)) _all._flowed.Add(_pair.ReadPage);
            _all._misread += _model.Count(w => w.State == State.Seen);
            _all._done.Add(_pair.ReadPage);
            if (!_all._pagesOfModel.TryGetValue(_pair.ReadPage, out var pages)) _all._pagesOfModel[_pair.ReadPage] = pages = [];
            pages.Add(_pair.ModelPage);
            LookAtFigures(); 
        }

        /// <summary>
        /// Afina dónde cae una hoja sobre la otra con las palabras que ya coinciden, y mide con ellas mismas cuánto cambia una letra igual en esta foto: de ahí sale qué se acepta. Si ni esas se
        /// ven iguales, son otra letra u otro diseño, y mirar no sirve.
        /// </summary>
        private bool Settle()
        {
            var sure = _model.Where(w => w.Other is { } o && o.Value.Page == _pair.ReadPage && w.Value.Text.Length is > 2 and < 30).ToList();
            var near = sure.Where(w => Away(w) is var (dx, dy) && Math.Abs(dx) < 12 && Math.Abs(dy) < 12).ToList();
            if (near.Count < 6) return SettleByEye();
            // Primero, pocas y lejos entre sí, para corregir también la escala: si las palabras son pocas, sale solo aproximada, y en el pie de la página ya no calza.
            for (int pass = 0; pass < 3; pass++)
            {
                int step = Math.Max(1, near.Count / (pass == 0 ? 16 : pass == 1 ? 24 : 40)), reach = pass switch { 0 => 12, 1 => 5, _ => 3 };
                var (moves, scores) = LookAt([.. near.Where((_, i) => i % step == 0).Select(Zone)], reach, 60);
                if (moves.Count * 3 < scores.Count) return false;
                Adjust(moves);
                scores.Sort();
                _most = Math.Max(26, scores[scores.Count * 9 / 10] * 1.5f);
            }
            return true;

            // Una lámina o una tabla que es una foto: no hay palabras que coincidan. Se calza con lo que leyó el OCR, mirando el mismo lugar en la otra.
            bool SettleByEye()
            {
                var spread = _read.Where(w => w.State == State.Open && w.Value.Text.Length is > 1 and < 30).ToList();
                for (int pass = 0; pass < 2; pass++)
                {
                    int step = Math.Max(1, spread.Count / 24);
                    var (moves, _) = LookAt([.. spread.Where((_, i) => i % step == 0).Select(w => BackZone(w, _fit))], pass == 0 ? 14 : 5, Different);
                    if (moves.Count < 4) break;
                    Adjust(moves);
                }
                return true; // si no, se mira con lo que se sabe de las demás páginas
            }

            // Cuánto hay que correr cada lugar para que calce, y cuánto se aparta. Mirar no cambia nada: se puede de a varios.
            (List<(float X, float Y, float Dx, float Dy)> Moves, List<float> Scores) LookAt(List<(int X0, int Y0, int X1, int Y1)> zones, int reach, float most)
            {
                var seen = new ZoneLook.Fit[zones.Count];
                var fit = _fit;
                Parallel.For(0, seen.Length, new ParallelOptions { MaxDegreeOfParallelism = Hands }, i => seen[i] = ZoneLook.Compare(_a, zones[i], _b, fit, reach));
                return ([.. zones.Zip(seen).Where(z => z.Second.Score <= most).Select(z => ((z.First.X0 + z.First.X1) / 2f, (z.First.Y0 + z.First.Y1) / 2f, (float)z.Second.Dx, (float)z.Second.Dy))], [.. seen.Select(z => z.Score)]);
            }

            (float, float) Away(Word w)
            {
                var m = Middle(Moved(w));
                var o = Middle(w.Other!.Box);
                return (m.X - o.X * _toRead.X, m.Y - o.Y * _toRead.Y);
            }
        }

        /// <summary>Corrige dónde cae una hoja sobre la otra, según cuánto hubo que correr cada lugar. La escala, solo si hay lugares lejos entre sí que coincidan en lo mismo.</summary>
        private void Adjust(List<(float X, float Y, float Dx, float Dy)> moves)
        {
            // De a dos lugares: cuánto cambia el corrimiento por cada punto que se alejan, a lo ancho y a lo alto.
            List<float> grows = [], turns = [];
            for (int i = 0; i < moves.Count; i++)
            {
                for (int j = i + 1; j < moves.Count; j++)
                {
                    var (a, b) = (moves[i], moves[j]);
                    float x = b.X - a.X, y = b.Y - a.Y, mx = b.Dx - a.Dx, my = b.Dy - a.Dy, far = x * x + y * y;
                    if (far < 350 * 350) continue;
                    grows.Add((mx * x + my * y) / far);
                    turns.Add((my * x - mx * y) / far);
                }
            }
            bool sure = grows.Count >= 10;
            float grow = sure ? Median(grows) : 0, turn = sure ? Median(turns) : 0;
            if (MathF.Abs(grow) > 0.03f || MathF.Abs(turn) > 0.03f) grow = turn = 0;
            var turned = (A: _fit.A * (1 + grow) - _fit.B * turn, B: _fit.B * (1 + grow) + _fit.A * turn);
            float dx = Median([.. moves.Select(m => m.Dx - grow * m.X + turn * m.Y)]), dy = Median([.. moves.Select(m => m.Dy - grow * m.Y - turn * m.X)]);
            _fit = Moved(_fit, dx, dy) with { A = turned.A, B = turned.B };
        }

        /// <summary>Lo mismo, corrido unos puntos de la primera hoja.</summary>
        private static SheetFit Moved(SheetFit fit, float dx, float dy) => fit with { Dx = fit.Dx + dx * fit.A - dy * fit.B, Dy = fit.Dy + dy * fit.A + dx * fit.B };

        /// <summary>
        /// Una palabra corriente, como «de», pudo emparejarse con la de otra fila. Vale si las que la rodean se corrieron lo mismo; si no, se vuelve a buscar por su lugar.
        /// </summary>
        private void KeepAgreed()
        {
            var linked = _model.Where(w => w.Other is { } o && o.Value.Page == _pair.ReadPage).ToList();
            var moves = linked.Select(w =>
            {
                var (m, o) = (Middle(Moved(w)), Middle(w.Other!.Box));
                return (Dx: o.X * _toRead.X - m.X, Dy: o.Y * _toRead.Y - m.Y);
            }).ToList();
            float line = LineHeight() * 0.7f;
            var parted = new List<Word>();
            for (int i = 0; i < linked.Count; i++)
            {
                var here = moves[i];
                bool still = Math.Abs(here.Dx) < line && Math.Abs(here.Dy) < line;
                int agree = 0;
                for (int j = Math.Max(0, i - 4); j <= Math.Min(linked.Count - 1, i + 4); j++) if (j != i && Math.Abs(moves[j].Dx - here.Dx) < line && Math.Abs(moves[j].Dy - here.Dy) < line) agree++;
                if (!still && agree < 3) parted.Add(linked[i]);
                else if (!still) _moves.Add((Middle(Moved(linked[i])).X, Middle(Moved(linked[i])).Y, here.Dx, here.Dy));
            }
            foreach (var w in parted) Part(w);
        }

        private float LineHeight() => _model.Count == 0 ? 30 : Median([.. _model.Select(w => (w.Box.Y1 - w.Box.Y0) * _toModel.Y)]);

        /// <summary>La misma palabra en el mismo lugar, aunque el OCR la haya leído en otro orden.</summary>
        private void MatchByPlace()
        {
            var free = _read.Where(w => w.State == State.Open && !w.Moved).ToLookup(w => w.Value.Text, StringComparer.Ordinal);
            float line = LineHeight() * 0.7f;
            foreach (var w in _model)
            {
                if (w.State != State.Open || w.Moved) continue;
                Word? best = null;
                float least = 2 * line;
                foreach (var (dx, dy) in Places(w))
                {
                    var m = Middle(Moved(w));
                    foreach (var r in free[w.Value.Text])
                    {
                        if (r.State != State.Open) continue;
                        var o = Middle(r.Box);
                        float ax = Math.Abs(o.X * _toRead.X - m.X - dx), ay = Math.Abs(o.Y * _toRead.Y - m.Y - dy);
                        if (ax > line || ay > line || ax + ay >= least) continue;
                        (best, least) = (r, ax + ay);
                    }
                }
                if (best is not null) Join(w, best);
            }
        }

        /// <summary>Dónde puede estar: en su lugar, o corrida como lo que tiene más cerca.</summary>
        private IEnumerable<(float Dx, float Dy)> Places(Word w)
        {
            yield return (0, 0);
            if (_moves.Count == 0) yield break;
            var m = Middle(Moved(w));
            var (_, _, dx, dy) = _moves.MinBy(v => Math.Abs(v.Y - m.Y) * 3 + Math.Abs(v.X - m.X));
            yield return (dx, dy);
        }

        private bool Same(Word w)
        {
            var zone = Zone(w);
            foreach (var (dx, dy) in Places(w))
            {
                var fit = _fit with { Dx = _fit.Dx + dx, Dy = _fit.Dy + dy };
                var look = ZoneLook.Compare(_a, zone, _b, fit, 3);
                w.Shift = (dx, dy);
                if (look.Score <= Limit(zone.Y1 - zone.Y0)) return true;
                if (look.Score > Different) continue;
                // Se parecen. Si lo que se leyó cambia un signo o dos, eso es lo que hay que mirar de cerca; si cambia más, una página distinta se vería muy distinta.
                var signs = SignsApart(w.Value.Text, ReadAt(w, dx, dy));
                fit = Moved(fit, look.Dx, look.Dy);
                if (signs.TrueForAll(at => Sign(w.Value.Text, at, zone, fit))) return true;
            }
            w.Shift = default;
            return false;
        }

        /// <summary>Mira solo un signo de la palabra, con algo de lo que tiene a los lados.</summary>
        private bool Sign(string text, int at, (int X0, int Y0, int X1, int Y1) zone, SheetFit fit)
        {
            var (from, to) = PlaceOf(text, at);
            int wide = zone.X1 - zone.X0, around = (zone.Y1 - zone.Y0) / 4;
            int x0 = Math.Max(zone.X0, zone.X0 + (int)(from * wide) - around), x1 = Math.Min(zone.X1, zone.X0 + (int)MathF.Ceiling(to * wide) + around);
            return ZoneLook.Compare(_a, (x0, zone.Y0, x1, zone.Y1), _b, fit, 1).Score <= Limit(zone.Y1 - zone.Y0);
        }

        /// <summary>Lo que el OCR leyó en ese lugar.</summary>
        private string ReadAt(Word w, float dx, float dy)
        {
            var (x0, y0, x1, y1) = Moved(w);
            var here = (x0 + dx, y0 + dy, x1 + dx, y1 + dy);
            return string.Concat(_read.Where(r => r.State == State.Open && Over(here, On(r)) > 0.3f).OrderBy(r => r.Box.X0).Select(r => r.Value.Text));
        }

        private (float X0, float Y0, float X1, float Y1) On(Word read) => (read.Box.X0 * _toRead.X, read.Box.Y0 * _toRead.Y, read.Box.X1 * _toRead.X, read.Box.Y1 * _toRead.Y);

        /// <summary>
        /// Qué signos cambian, si lo que se leyó es la misma palabra con uno o dos distintos. Eso es lo único que cuesta distinguir a la vista, y ahí se exige más. Ninguno si no se leyó nada, si es
        /// la misma, pegada a la de al lado, o si es de otro largo o muy distinta.
        /// </summary>
        internal static List<int> SignsApart(string text, string read)
        {
            List<int> found = [];
            int fewest = 3;
            for (int from = 0; from + text.Length <= read.Length && fewest > 0; from++)
            {
                var apart = new List<int>();
                for (int i = 0; i < text.Length && apart.Count < fewest; i++) if (text[i] != read[from + i]) apart.Add(i);
                if (apart.Count < fewest) (fewest, found) = (apart.Count, apart);
            }
            return found;
        }

        /// <summary>Qué parte del ancho de la palabra ocupa ese signo, más o menos: una «i» es más angosta que una «m».</summary>
        private static (float From, float To) PlaceOf(string text, int at)
        {
            float before = 0, until = 0, all = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (i == at) before = all;
                all += text[i] switch { 'i' or 'í' or 'l' or 'j' or 'I' or '.' or ',' or ';' or ':' or '\'' or '|' or '!' => 0.5f, 't' or 'f' or 'r' or '-' or '(' or ')' => 0.65f, 'm' or 'w' or 'M' or 'W' or '%' => 1.5f, >= 'A' and <= 'Z' => 1.2f, _ => 1 };
                if (i == at) until = all;
            }
            return (before / all, until / all);
        }

        /// <summary>Está donde hay palabras que ya se comprobaron: es la mala lectura de ellas.</summary>
        private float Covered(Word read, List<Word> seen)
        {
            var (x0, y0, x1, y1) = On(read);
            float covered = 0;
            foreach (var m in seen)
            {
                var b = Moved(m);
                float w = Math.Min(b.X1, x1) - Math.Max(b.X0, x0), h = Math.Min(b.Y1, y1) - Math.Max(b.Y0, y0);
                if (w > 0 && h > 0) covered += w * h;
            }
            return covered / Math.Max(1, (x1 - x0) * (y1 - y0));
        }

        /// <summary>Son las mismas letras, y lo que sobra son las rayas entre las celdas de una tabla, que el OCR lee como «|».</summary>
        private bool OnlyRules(Word read, List<Word> seen)
        {
            string text = read.Value.Text;
            return text.Contains('|', StringComparison.Ordinal)
                && text.Replace("|", "", StringComparison.Ordinal) == string.Concat(seen.Where(m => Over(Moved(m), On(read)) > 0.5f).OrderBy(m => m.Box.X0).Select(m => m.Value.Text.Replace("|", "", StringComparison.Ordinal)));
        }

        /// <summary>
        /// Lo que se leyó y el otro no dice: si las dos hojas se ven iguales ahí, está en las dos, como un logotipo o la raya de una tabla. Las palabras ya comprobadas que toque no se vuelven a mirar.
        /// </summary>
        private SameZone SameBack(Word read, List<Word> known)
        {
            var (x0, y0, x1, y1) = On(read);
            IEnumerable<(float Dx, float Dy)> places = [(0, 0)];
            if (_moves.Count > 0)
            {
                var (_, _, dx, dy) = _moves.MinBy(v => Math.Abs(v.Y + v.Dy - (y0 + y1) / 2) * 3 + Math.Abs(v.X + v.Dx - (x0 + x1) / 2));
                places = [(0, 0), (dx, dy)];
            }
            // Los tramos que no son de una palabra conocida.
            List<(float From, float To)> parts = [];
            float at = x0;
            foreach (var b in known.Select(Moved).Where(b => Math.Min(b.Y1, y1) - Math.Max(b.Y0, y0) > 0.5f * Math.Min(b.Y1 - b.Y0, y1 - y0) && b.X1 > x0 && b.X0 < x1).OrderBy(b => b.X0))
            {
                if (b.X0 - at > 5) parts.Add((at, b.X0));
                at = Math.Max(at, b.X1);
            }
            bool alone = at == x0;
            if (x1 - at > 5) parts.Add((at, x1));
            bool strict = alone && read.Value.Text.Any(char.IsDigit);
            var best = SameZone.No;
            foreach (var (dx, dy) in places)
            {
                var fit = _fit with { Dx = _fit.Dx + dx, Dy = _fit.Dy + dy };
                float worst = 0;
                foreach (var (from, to) in parts) worst = Math.Max(worst, ZoneLook.Compare(_a, BackZone((from, y0, to, y1), fit), _b, fit, 3).Score);
                if (worst <= (strict ? Limit((int)(y1 - y0)) : Different)) return SameZone.Yes;
                if (worst <= Different) best = SameZone.Unsure;
            }
            return best;
        }

        private (int X0, int Y0, int X1, int Y1) BackZone(Word read, SheetFit fit) => BackZone(On(read), fit);

        /// <summary>El mismo lugar en la primera hoja.</summary>
        private static (int X0, int Y0, int X1, int Y1) BackZone((float X0, float Y0, float X1, float Y1) box, SheetFit fit)
        {
            var (a, b) = (fit.Back(box.X0, box.Y0), fit.Back(box.X1, box.Y1));
            return ((int)MathF.Floor(Math.Min(a.X, b.X)), (int)MathF.Floor(Math.Min(a.Y, b.Y)), (int)MathF.Ceiling(Math.Max(a.X, b.X)), (int)MathF.Ceiling(Math.Max(a.Y, b.Y)));
        }

        private (int X0, int Y0, int X1, int Y1) Zone(Word w) =>
            ((int)MathF.Floor(w.Box.X0 * _toModel.X), (int)MathF.Floor(w.Box.Y0 * _toModel.Y), (int)MathF.Ceiling(w.Box.X1 * _toModel.X), (int)MathF.Ceiling(w.Box.Y1 * _toModel.Y));

        /// <summary>El lugar de una palabra del modelo en la otra hoja, en puntos de la imagen.</summary>
        private (float X0, float Y0, float X1, float Y1) Moved(Word w)
        {
            var (a, b) = (_fit.Map(w.Box.X0 * _toModel.X, w.Box.Y0 * _toModel.Y), _fit.Map(w.Box.X1 * _toModel.X, w.Box.Y1 * _toModel.Y));
            return (Math.Min(a.X, b.X) + w.Shift.X, Math.Min(a.Y, b.Y) + w.Shift.Y, Math.Max(a.X, b.X) + w.Shift.X, Math.Max(a.Y, b.Y) + w.Shift.Y);
        }

        // Medido con 415 logotipos, tablas y láminas en su foto. De lejos, la misma se aparta hasta 18, y otra cualquiera desde 60. De cerca, la misma llega a 94, y casi siempre a menos de 65; una letra
        // cambiada pasa casi siempre de 75.
        private const float FarLimit = 30, NearLimit = 75, NearMost = 110;

        /// <summary>Cada imagen de la página digital, en la foto; y la tinta que solo está en la foto.</summary>
        private void LookAtFigures()
        {
            var cells = new SheetCells(_a, _b, _fit);
            var figures = new List<SeenFigure>();
            var (mw, mh) = ((float)_a.Width, (float)_a.Height);
            foreach (var f in _all._model.Figures)
            {
                if (f.Page != _pair.ModelPage) continue;
                var zone = ((int)(f.X * mw), (int)(f.Y * mh), (int)MathF.Ceiling((f.X + f.W) * mw), (int)MathF.Ceiling((f.Y + f.H) * mh));
                var same = SameZone.No;
                if (cells.Apart(zone) <= FarLimit)
                {
                    float near = ZoneLook.Largest(_a, zone, _b, _fit, 2);
                    same = near <= NearLimit ? SameZone.Yes : near <= NearMost ? SameZone.Unsure : SameZone.No;
                }
                figures.Add(new SeenFigure(f, same, There(zone), same == SameZone.No && cells.OnlyPaper(zone)));
            }
            var ink = new List<ComparedFigure>();
            foreach (var (zone, count) in cells.Added())
            {
                // Una raya fina de una tabla se dibuja en una sí y en la otra no; y en la orilla, la sombra del escáner.
                if (count < 12 || Math.Min(zone.X1 - zone.X0, zone.Y1 - zone.Y0) < 3 * SheetCells.Side) continue;
                var box = There(zone);
                if (box.X < 0.02f || box.Y < 0.015f || box.X + box.W > 0.98f || box.Y + box.H > 0.985f) continue;
                // Lo que se leyó ahí ya está dicho con el texto.
                float told = 0, x0 = box.X * _b.Width, y0 = box.Y * _b.Height, x1 = (box.X + box.W) * _b.Width, y1 = (box.Y + box.H) * _b.Height;
                foreach (var w in _read)
                {
                    if (w.Dropped) continue;
                    var b = On(w);
                    float wide = Math.Min(b.X1, x1) - Math.Max(b.X0, x0), high = Math.Min(b.Y1, y1) - Math.Max(b.Y0, y0);
                    if (wide > 0 && high > 0) told += wide * high;
                }
                if (told < 0.4f * (x1 - x0) * (y1 - y0)) Join(ink, box);
            }
            var key = (!_all._readIsNew, _pair.ReadPage);
            // Si parte de esta página está en otra, la tinta de más es la de esa otra: solo vale la que las dos dejan sin explicar, y eso no se sabe mirando de a una.
            _all._seen[key] = _all._seen.TryGetValue(key, out var before) ? new SeenPage([.. before.Figures, .. figures], []) : new SeenPage(figures, ink);

            // Las partes de un timbre, o el nombre y la rúbrica: a menos de medio centímetro son lo mismo.
            void Join(List<ComparedFigure> all, ComparedFigure f)
            {
                float gx = SheetImage.Dpi * 0.2f / _b.Width, gy = SheetImage.Dpi * 0.2f / _b.Height;
                while (all.FindIndex(o => o.X < f.X + f.W + gx && f.X < o.X + o.W + gx && o.Y < f.Y + f.H + gy && f.Y < o.Y + o.H + gy) is >= 0 and var at)
                {
                    var o = all[at];
                    all.RemoveAt(at);
                    float x0 = Math.Min(o.X, f.X), y0 = Math.Min(o.Y, f.Y);
                    f = new ComparedFigure(f.Page, x0, y0, Math.Max(o.X + o.W, f.X + f.W) - x0, Math.Max(o.Y + o.H, f.Y + f.H) - y0);
                }
                all.Add(f);
            }

            ComparedFigure There((int X0, int Y0, int X1, int Y1) zone)
            {
                var (a, b) = (_fit.Map(zone.X0, zone.Y0), _fit.Map(zone.X1, zone.Y1));
                float x0 = Math.Clamp(Math.Min(a.X, b.X) / _b.Width, 0, 1), y0 = Math.Clamp(Math.Min(a.Y, b.Y) / _b.Height, 0, 1), x1 = Math.Clamp(Math.Max(a.X, b.X) / _b.Width, 0, 1), y1 = Math.Clamp(Math.Max(a.Y, b.Y) / _b.Height, 0, 1);
                return new ComparedFigure(_pair.ReadPage, x0, y0, x1 - x0, y1 - y0);
            }
        }

        /// <summary>Qué parte de la más chica queda dentro de la otra.</summary>
        private static float Over((float X0, float Y0, float X1, float Y1) a, (float X0, float Y0, float X1, float Y1) b)
        {
            float w = Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0), h = Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0);
            float least = Math.Min((a.X1 - a.X0) * (a.Y1 - a.Y0), (b.X1 - b.X0) * (b.Y1 - b.Y0));
            return w <= 0 || h <= 0 || least <= 0 ? 0 : w * h / least;
        }

        /// <summary>Lo que hace falta para armar la página: dónde queda cada palabra comprobada, de 0 a 1 en la otra hoja.</summary>
        internal static (float X, float Y, float W, float H) There((float X0, float Y0, float X1, float Y1) box, SheetFit map, (float W, float H) size)
        {
            var (a, b) = (map.Map(box.X0, box.Y0), map.Map(box.X1, box.Y1));
            return (Math.Min(a.X, b.X) / size.W, Math.Min(a.Y, b.Y) / size.H, Math.Abs(b.X - a.X) / size.W, Math.Abs(b.Y - a.Y) / size.H);
        }
    }

    // ---------------------------------------------------------------- El documento, leído de nuevo

    /// <summary>Compara otra vez, con lo que se vio.</summary>
    public ComparisonResult Finish(CancellationToken ct = default)
    {
        if (_done.Count == 0) return _first;
        var read = Rebuild();
        var result = _readIsNew ? DocumentComparison.Compare(_model, read, ct) : DocumentComparison.Compare(read, _model, ct);
        var before = _first.Checks ?? new ScanChecks(0, 0, 0);
        var seen = before.Seen.ToDictionary(s => s.Key, s => s.Value);
        foreach (var (key, value) in _seen) seen[key] = value;
        return result.With(new ScanChecks(before.Pages + _done.Count, before.Misread + _misread, before.Noise + _noise) { Seen = seen });
    }

    /// <summary>Una palabra de la página nueva y su lugar en el orden de lectura.</summary>
    private readonly record struct Item(double Key, int Tie, ComparedWord Word);

    private ComparedText Rebuild()
    {
        var pages = new List<IReadOnlyList<ComparedWord>>();
        var runningWords = new List<ComparedWord>();
        var lines = new Dictionary<(string Pattern, bool Top), (string Text, float Y, List<(int, WordSpan)> Places)>();
        var fits = _pairs.GroupBy(p => (p.ModelPage, p.ReadPage)).ToDictionary(g => g.Key, g => g.First().Fit.Map);

        for (int page = 0; page < _read.PageCount; page++)
        {
            if (!_done.Contains(page))
            {
                pages.Add([.. _readPages[page].Where(w => w.Line < 0).Select(w => w.Value)]);
                foreach (var line in _readPages[page].Where(w => w.Line >= 0).GroupBy(w => w.Line))
                {
                    var from = _read.Running[line.Key];
                    Line(from.Text, from.Pattern, from.Top, from.Y, page, [.. line.Select(w => w.Value)]);
                }
                continue;
            }
            if (_flowed.Contains(page))
            {
                Corrected(page);
                continue;
            }
            // Lo comprobado, con las letras y el orden del otro documento.
            var body = new List<Item>();
            var running = new Dictionary<int, List<(Word Model, ComparedWord Word)>>();
            var open = new List<(Word Model, (float X, float Y, float W, float H) Box)>();
            foreach (int m in _pagesOfModel[page])
            {
                var map = fits[(m, page)];
                foreach (var w in _modelPages[m])
                {
                    if (w.State == State.Matched && w.Other!.Value.Page != page) continue;
                    var box = w.State == State.Matched ? (w.Other!.Value.X, w.Other.Value.Y, w.Other.Value.W, w.Other.Value.H) : Sheets.There(w.Box, map, _readSizes[page]);
                    if (w.State == State.Open)
                    {
                        open.Add((w, box));
                        continue;
                    }
                    var word = w.Value with { Page = page, X = box.X, Y = box.Y, W = box.W, H = box.H };
                    if (w.Line < 0) body.Add(new Item(w.Order, 0, word));
                    else
                    {
                        if (!running.TryGetValue(w.Line * 100_000 + m, out var list)) running[w.Line * 100_000 + m] = list = [];
                        list.Add((w, word));
                    }
                }
            }
            // Una que coincidió con otra página que no se miró junto a esta: queda en su lugar.
            foreach (var r in _readPages[page]) if (r.State == State.Matched && !_pagesOfModel[page].Contains(r.Other!.Value.Page) && r.Other.Line < 0) body.Add(new Item(r.Other.Order, 0, r.Value));

            // Lo que no se ve igual queda como se leyó, donde estaba lo que reemplaza.
            var left = new Dictionary<int, List<ComparedWord>>();
            foreach (var (line, words) in Leftovers(page, body, open, left))
            {
                var from = _read.Running[line];
                bool whole = from.Places.Any(p => p.Page == page && p.Span.Length == words.Count);
                string text = string.Join(' ', words.Select(w => w.Text));
                Line(whole ? from.Text : text, whole ? from.Pattern : text, from.Top, from.Y, page, words);
            }

            foreach (var key in running.Keys.Union(left.Keys).Union(open.Where(o => o.Model.Line >= 0).Select(o => o.Model.Line * 100_000 + o.Model.Value.Page)).ToList())
            {
                var from = _model.Running[key / 100_000];
                var kept = running.GetValueOrDefault(key) ?? [];
                var extra = left.GetValueOrDefault(key) ?? [];
                bool whole = extra.Count == 0 && !open.Exists(o => o.Model.Line * 100_000 + o.Model.Value.Page == key);
                List<ComparedWord> words = [.. kept.Select(k => k.Word).Concat(extra).OrderBy(w => w.X)];
                if (words.Count == 0) continue;
                string text = string.Join(' ', words.Select(w => w.Text));
                if (whole) Line(from.Text, from.Pattern, from.Top, from.Y, page, words);
                else Line(text, text, from.Top, from.Y, page, words);
            }

            var sorted = body.OrderBy(i => i.Key).ThenBy(i => i.Tie).Select(i => i.Word).ToList();
            if (sorted.Count > 0) sorted[0] = sorted[0] with { Flags = sorted[0].Flags | ComparedWordFlags.Page | ComparedWordFlags.Paragraph };
            for (int i = 1; i < sorted.Count; i++) if ((sorted[i].Flags & ComparedWordFlags.Page) != 0) sorted[i] = sorted[i] with { Flags = sorted[i].Flags & ~ComparedWordFlags.Page };
            pages.Add(sorted);
        }
        var result = lines.OrderBy(l => l.Value.Places[0].Item1).ThenBy(l => l.Value.Y).Select(l => new RunningLine(l.Value.Text, l.Key.Pattern, l.Key.Top, l.Value.Y, l.Value.Places)).ToList();
        return _read.Reread(pages, runningWords, result);

        // Un párrafo de más corrió lo que sigue, o hay partes de dos páginas: vale el orden en que se leyó, y solo se corrige lo que se leyó mal.
        void Corrected(int page)
        {
            var body = new List<(int Order, ComparedWord Word)>();
            foreach (var w in _readPages[page].Where(w => w.Line < 0)) body.AddRange(Said(w).Select(s => (s.From is { Line: < 0 } m ? m.Order : -1, s.Word)));
            foreach (var m in _pagesOfModel[page].SelectMany(m => _modelPages[m]).Where(m => m is { State: State.Seen, Line: < 0 } && m.SkippedIn == page))
            {
                int after = body.FindLastIndex(b => b.Order >= 0 && b.Order < m.Order && m.Order - b.Order < 40);
                if (after >= 0) body.Insert(after + 1, (m.Order, Here(m)));
            }
            pages.Add([.. body.Select(b => b.Word)]);
            foreach (var line in _readPages[page].Where(w => w.Line >= 0).GroupBy(w => w.Line))
            {
                var said = line.SelectMany(Said).ToList();
                if (said.Count == 0) continue;
                List<ComparedWord> words = [.. said.Select(s => s.Word)];
                var from = _read.Running[line.Key];
                if (line.All(w => !w.Dropped)) Line(from.Text, from.Pattern, from.Top, from.Y, page, words);
                else if (said[0].From is { Line: >= 0 } m && said.TrueForAll(s => s.From?.Line == m.Line) && said.Count == _modelPages[m.Value.Page].Count(w => w.Line == m.Line))
                {
                    var other = _model.Running[m.Line];
                    Line(other.Text, other.Pattern, other.Top, other.Y, page, words);
                }
                else
                {
                    string text = string.Join(' ', words.Select(w => w.Text));
                    Line(text, text, from.Top, from.Y, page, words);
                }
            }

            IEnumerable<(Word? From, ComparedWord Word)> Said(Word w) => !w.Dropped ? [(w.Other, w.Unsure ? w.Value with { Flags = w.Value.Flags | ComparedWordFlags.Unsure } : w.Value)]
                : (w.Means ?? []).OrderBy(m => m.Order).Select((m, i) => ((Word?)m, (i == 0 ? w.Value with { Text = m.Value.Text } : Here(m)) with { Page = page }));
            ComparedWord Here(Word m)
            {
                var (x, y, w, h) = Sheets.There(m.Box, fits[(m.Value.Page, page)], _readSizes[page]);
                return m.Value with { Page = page, X = x, Y = y, W = w, H = h };
            }
        }

        void Line(string text, string pattern, bool top, float y, int page, List<ComparedWord> words)
        {
            if (!lines.TryGetValue((pattern, top), out var line)) lines[(pattern, top)] = line = (text, y, []);
            line.Places.Add((page, new WordSpan(runningWords.Count, words.Count)));
            runningWords.AddRange(words);
        }
    }

    /// <summary>Pone cada palabra que quedó sin comprobar donde estaba la que reemplaza, o después de la que se leyó antes.</summary>
    /// <returns>Por renglón, lo que era un encabezado o un pie y no reemplaza a otro.</returns>
    private Dictionary<int, List<ComparedWord>> Leftovers(int page, List<Item> body, List<(Word Model, (float X, float Y, float W, float H) Box)> open, Dictionary<int, List<ComparedWord>> running)
    {
        var words = _readPages[page].OrderBy(w => w.Line >= 0).ToList();
        double before = double.NaN;
        var own = new Dictionary<int, List<ComparedWord>>();
        var run = new List<(Word Word, double? Key)>();
        int tie = 1;
        var waiting = new List<(Word Word, double? Key)>();
        foreach (var w in words)
        {
            if (w.State == State.Matched)
            {
                if (w.Other!.Line >= 0) continue;
                Close(w.Other.Order);
                before = w.Other.Order;
                continue;
            }
            if (w.Dropped)
            {
                // Lo que se leyó mal y se vio igual también dice por dónde va.
                double at = Covered(w);
                if (double.IsNaN(at)) continue;
                Close(at);
                before = at;
                continue;
            }
            var (over, best) = (default(Word), 0f);
            foreach (var (m, box) in open)
            {
                float share = Share(w.Value, box);
                if (share > 0.3f && share > best) (over, best) = (m, share);
            }
            if (over is { Line: >= 0 })
            {
                int key = over.Line * 100_000 + over.Value.Page;
                if (!running.TryGetValue(key, out var list)) running[key] = list = [];
                list.Add(w.Value);
                continue;
            }
            if (w.Line >= 0)
            {
                // Un encabezado o un pie que el otro no tiene ahí sigue siéndolo: no es un párrafo nuevo.
                if (!own.TryGetValue(w.Line, out var line)) own[w.Line] = line = [];
                line.Add(w.Value);
                continue;
            }
            run.Add((w, over?.Order));
        }
        Close(double.NaN);
        double first = body.Count > 0 ? body.Min(i => i.Key) - 0.5 : 0;
        foreach (var (w, key) in waiting) body.Add(new Item(key ?? first, tie++, Fresh(w)));
        return own;

        void Close(double next)
        {
            if (run.Count == 0) return;
            // Si ocupan el lugar de otras, en el mismo orden, van ahí; si no, todas seguidas.
            var keys = run.Where(r => r.Key is not null).Select(r => r.Key!.Value).ToList();
            bool ordered = keys.Count > 0 && keys.Zip(keys.Skip(1)).All(p => p.First <= p.Second);
            double last = double.IsNaN(before) ? double.NaN : before + 0.5;
            if (ordered && double.IsNaN(last)) last = keys[0] - 0.25;
            if (double.IsNaN(last) && !double.IsNaN(next)) last = next - 0.5;
            foreach (var (w, key) in run)
            {
                if (ordered && key is { } k) last = k;
                if (double.IsNaN(last)) waiting.Add((w, null));
                else body.Add(new Item(last, tie++, Fresh(w)));
            }
            run.Clear();
        }

        static ComparedWord Fresh(Word w) => w.Unsure ? w.Value with { Flags = w.Value.Flags | ComparedWordFlags.Unsure } : w.Value;

        double Covered(Word w)
        {
            double most = double.NaN;
            foreach (var item in body)
            {
                if (item.Tie != 0 || Share(w.Value, (item.Word.X, item.Word.Y, item.Word.W, item.Word.H)) < 0.5f) continue;
                if (double.IsNaN(most) || item.Key > most) most = item.Key;
            }
            return most;
        }

        static float Share(in ComparedWord w, (float X, float Y, float W, float H) box)
        {
            float x = Math.Min(w.X + w.W, box.X + box.W) - Math.Max(w.X, box.X), y = Math.Min(w.Y + w.H, box.Y + box.H) - Math.Max(w.Y, box.Y), least = Math.Min(w.W * w.H, box.W * box.H);
            return x <= 0 || y <= 0 || least <= 0 ? 0 : x * y / least;
        }
    }
}
