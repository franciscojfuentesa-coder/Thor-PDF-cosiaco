using ThorPdf.Core.Conversion;
using ThorPdf.Core.Ipc;

namespace ThorPdf.Core.Comparison;

[Flags]
public enum ComparedWordFlags : byte
{
    None = 0,

    /// <summary>Termina en un guion al final de un renglón: puede ser parte de la palabra o solo un corte.</summary>
    Broken = 1,

    /// <summary>Empieza un párrafo.</summary>
    Paragraph = 2,

    /// <summary>Es la primera de su página.</summary>
    Page = 4,

    /// <summary>Empieza un renglón.</summary>
    Line = 8,

    /// <summary>La leyó un OCR donde el otro documento no dice nada, y las dos hojas se parecen ahí: quizás está en las dos.</summary>
    Unsure = 16,
}

/// <summary>Una palabra y su lugar: <paramref name="X"/>, <paramref name="Y"/>, <paramref name="W"/> y <paramref name="H"/> van de 0 a 1 dentro de la página.</summary>
public readonly record struct ComparedWord(string Text, int Page, float X, float Y, float W, float H, ComparedWordFlags Flags);

/// <summary>
/// El texto de un documento, de corrido y en orden de lectura, con el lugar de cada palabra. Es lo que se ve: lo tapado o invisible no se compara, pero se cuenta para poder decirlo.
/// </summary>
public sealed class ComparedText
{
    /// <summary>Palabras que se guardan de un documento, como máximo. Un libro de 2.000 páginas tiene unas 800.000.</summary>
    public const int MaxWords = 2_000_000;

    private readonly List<ComparedWord> _words = [];
    private readonly List<int> _starts = [];
    private readonly List<int> _silent = [];
    private readonly HashSet<int> _recognized = [];
    private readonly List<ComparedFigure> _figures = [];
    private readonly Dictionary<string, string> _known = new(StringComparer.Ordinal);
    private readonly List<RunningText.Candidate> _edges = [];
    private readonly List<(int Index, string Text, float X, float Y, float Size)> _edgeWords = [];
    private readonly List<ComparedWord> _runningWords = [];
    private readonly List<RunningLine> _running = [];
    private bool _finished;

    /// <summary>Los encabezados y pies, aparte del texto.</summary>
    public IReadOnlyList<RunningLine> Running => _running;
    public IReadOnlyList<ComparedWord> RunningWords => _runningWords;

    public IReadOnlyList<ComparedWord> Words => _words;

    public int PageCount => _starts.Count;

    /// <summary>Páginas con algo dibujado pero sin texto, como un escaneo: no se pueden comparar. Desde 0.</summary>
    public IReadOnlyList<int> PagesWithoutText => _silent;

    /// <summary>Páginas cuyo texto viene de un reconocimiento (OCR): puede tener errores que parecen cambios.</summary>
    public int RecognizedPages => _recognized.Count;

    internal bool IsRecognized(int page) => _recognized.Contains(page);

    /// <summary>Figuras que se guardan de un documento, como máximo: comparar cómo se ven ocupa unos 20 KB por cada una.</summary>
    public const int MaxFigures = 3000;

    /// <summary>Las imágenes, sellos y dibujos, en orden. De una página con texto reconocido (OCR) no va su foto, que es ese mismo texto; de una sin texto, la página entera.</summary>
    public IReadOnlyList<ComparedFigure> Figures => _figures;

    /// <summary>Hay más figuras de las que se guardan.</summary>
    public bool FiguresTruncated { get; private set; }

    /// <summary>Palabras que están en el archivo pero no se ven.</summary>
    public int Hidden { get; private set; }

    /// <summary>Alguna página, o el documento, tenía más texto del que se lee.</summary>
    public bool Truncated { get; private set; }

    /// <summary>Primera palabra de una página, y la que sigue a su última.</summary>
    public (int Start, int End) PageRange(int page) => (_starts[page], page + 1 < _starts.Count ? _starts[page + 1] : _words.Count);

    /// <summary>Después de la última página: separa los encabezados y pies. Hace falta para comparar.</summary>
    public ComparedText Finish()
    {
        if (_finished) return this;
        _finished = true;
        var repeated = RunningText.Repeated(_edges, _starts.Count);
        if (repeated.Count > 0) TakeOut(repeated);
        for (int i = 0; i < _words.Count; i++)
        {
            // El corte de una palabra puede quedar entre dos columnas o dos páginas: se sabe recién ahora qué palabra sigue.
            bool broken = _words[i].Text is [_, .., '-'] && i + 1 < _words.Count && (_words[i + 1].Flags & ComparedWordFlags.Line) != 0;
            bool first = i == 0 || _words[i - 1].Page != _words[i].Page;
            if (!broken && !first) continue;
            _words[i] = _words[i] with { Flags = _words[i].Flags | (broken ? ComparedWordFlags.Broken : 0) | (first ? ComparedWordFlags.Page | ComparedWordFlags.Paragraph : 0) };
        }
        _edges.Clear();
        _known.Clear();
        return this;
    }

    /// <summary>El mismo documento con sus páginas leídas de nuevo: ver <see cref="ScanReading"/>.</summary>
    internal ComparedText Reread(IEnumerable<IReadOnlyList<ComparedWord>> pages, IEnumerable<ComparedWord> runningWords, IEnumerable<RunningLine> running)
    {
        var text = new ComparedText { FiguresTruncated = FiguresTruncated, Hidden = Hidden, Truncated = Truncated };
        text._silent.AddRange(_silent);
        text._recognized.UnionWith(_recognized);
        text._figures.AddRange(_figures);
        foreach (var page in pages)
        {
            text._starts.Add(text._words.Count);
            text._words.AddRange(page);
        }
        text._runningWords.AddRange(runningWords);
        text._running.AddRange(running);
        text._finished = true;
        return text;
    }

    private void TakeOut(List<(string Pattern, List<RunningText.Candidate> Lines)> repeated)
    {
        bool[] taken = new bool[_words.Count];
        foreach (var (pattern, lines) in repeated.OrderBy(r => r.Lines[0].Page).ThenBy(r => r.Lines[0].Y))
        {
            var places = new List<(int, WordSpan)>();
            foreach (var line in lines)
            {
                places.Add((line.Page, new WordSpan(_runningWords.Count, line.Words.Length)));
                foreach (int i in line.Words)
                {
                    _runningWords.Add(_words[i]);
                    taken[i] = true;
                }
            }
            _running.Add(new RunningLine(lines[0].Text, pattern, lines[0].Top, lines[0].Y, places));
        }
        int kept = 0, page = 0;
        var carried = ComparedWordFlags.None;
        for (int i = 0; i < taken.Length; i++)
        {
            while (page < _starts.Count && _starts[page] <= i) _starts[page++] = kept;
            if (taken[i])
            {
                carried |= _words[i].Flags;
                continue;
            }
            _words[kept++] = carried == 0 ? _words[i] : _words[i] with { Flags = _words[i].Flags | carried };
            carried = ComparedWordFlags.None;
        }
        while (page < _starts.Count) _starts[page++] = kept;
        _words.RemoveRange(kept, _words.Count - kept);
    }

    /// <summary>Una página que no se pudo leer: ocupa su lugar, y se dirá que no se comparó.</summary>
    public void AddUnreadable()
    {
        if (_finished) throw new InvalidOperationException("El texto ya se terminó de leer.");
        _silent.Add(_starts.Count);
        _starts.Add(_words.Count);
    }

    /// <summary>Agrega la página que sigue.</summary>
    public void Add(PageContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (_finished) throw new InvalidOperationException("El texto ya se terminó de leer.");
        int page = _starts.Count;
        _starts.Add(_words.Count);
        Truncated |= content.Truncated;
        var model = PageReader.Read(content, page);
        Hidden += model.Covered;
        if (model.Kind == PageKind.Recognized) _recognized.Add(page);
        AddFigures(content, page, model);
        if (_words.Count >= MaxWords)
        {
            Truncated = true;
            return;
        }
        bool any = false;
        foreach (var group in model.Kind == PageKind.Recognized ? AsRecognized(content.Words) : Order(content, model)) any |= AddGroup(content, page, group);
        if (!any && model.Kind != PageKind.Blank) _silent.Add(page);
        _edges.AddRange(RunningText.Edges(page, _edgeWords));
        _edgeWords.Clear();
    }

    private void AddFigures(PageContent content, int page, PageModel model)
    {
        foreach (var box in model.All().OfType<FigureBlock>().Select(f => f.Box).OrderBy(b => b.Y0).ThenBy(b => b.X0))
        {
            float x0 = Math.Clamp(box.X0 / content.Width, 0, 1), y0 = Math.Clamp(box.Y0 / content.Height, 0, 1), x1 = Math.Clamp(box.X1 / content.Width, 0, 1), y1 = Math.Clamp(box.Y1 / content.Height, 0, 1);
            if (x1 - x0 < 0.002f || y1 - y0 < 0.002f) continue; // una raya
            if (_figures.Count >= MaxFigures)
            {
                FiguresTruncated = true;
                return;
            }
            _figures.Add(new ComparedFigure(page, x0, y0, x1 - x0, y1 - y0));
        }
    }

    private bool AddGroup(PageContent content, int page, List<ContentWord> group)
    {
        bool first = true, added = false;
        ContentWord? last = null;
        for (int i = 0; i < group.Count && _words.Count < MaxWords; i++)
        {
            var word = group[i];
            string text = word.Text;
            var (x0, y0, x1, y1) = (word.X0, word.Y0, word.X1, word.Y1);
            // Una palabra partida solo porque cambió su aspecto, como media en negrita, sigue siendo una.
            while (i + 1 < group.Count && group[i + 1].Joined && SameLine(group[i], group[i + 1]))
            {
                var next = group[++i];
                text += next.Text;
                (x0, y0, x1, y1) = (Math.Min(x0, next.X0), Math.Min(y0, next.Y0), Math.Max(x1, next.X1), Math.Max(y1, next.Y1));
            }
            text = Plain(text);
            if (text.Length == 0) continue;
            var flags = ComparedWordFlags.None;
            if (first) flags |= ComparedWordFlags.Paragraph;
            if (first || !SameLine(last!, word)) flags |= ComparedWordFlags.Line;
            // Encabezados y pies: solo texto derecho, cerca de los bordes.
            if (word.Angle == 0 && word.Baseline / content.Height is < RunningText.Margin or > 1 - RunningText.Margin) _edgeWords.Add((_words.Count, text, x0, word.Baseline / content.Height, word.Size / content.Height));
            last = group[i];
            _words.Add(new ComparedWord(Once(text), page, x0 / content.Width, y0 / content.Height, (x1 - x0) / content.Width, (y1 - y0) / content.Height, flags));
            (first, added) = (false, true);
        }
        return added;
    }

    /// <summary>Las palabras de cada párrafo, en el orden en que se leen. Lo que quedó fuera de los párrafos, como el texto girado, va al final.</summary>
    private static List<List<ContentWord>> Order(PageContent content, PageModel model)
    {
        var blocks = Whole(model.Blocks).ToList();
        var groups = new List<ContentWord>[blocks.Count];
        var rest = new List<ContentWord>();
        int near = 0;
        foreach (var word in content.Words)
        {
            if (word.Unseen) continue;
            float x = (word.X0 + word.X1) / 2, y = word.Baseline - 0.3f * word.Size;
            int at = word.Angle == 0 ? Find(blocks, x, y, near) : -1;
            if (at < 0) rest.Add(word);
            else (groups[at] ??= []).Add(word);
            if (at >= 0) near = at;
        }
        var result = new List<List<ContentWord>>();
        foreach (var group in groups)
        {
            if (group is null) continue;
            result.Add(ByLines(group));
        }
        foreach (var turned in rest.GroupBy(w => w.Angle).OrderBy(g => g.Key)) result.Add(turned.Key == 0 ? ByLines([.. turned]) : [.. turned]);
        return result;
    }

    /// <summary>
    /// Un texto reconocido (OCR) queda escrito en el orden en que se leyó, y ese vale más que el que se puede deducir de los lugares: una hoja escaneada casi siempre está algo torcida, y el
    /// final de un renglón queda a la altura del siguiente. Ordenarlo de nuevo mezclaba los renglones, y cada mezcla parecía un cambio.
    /// </summary>
    private static List<List<ContentWord>> AsRecognized(ContentWord[] words)
    {
        var result = new List<List<ContentWord>>();
        if (words.Length == 0) return result;
        float[] sizes = [.. words.Select(w => w.Size).Order()];
        float size = sizes[sizes.Length / 2];
        ContentWord? last = null;
        foreach (var word in words)
        {
            // Empieza otro párrafo si baja más que un renglón, o si vuelve a subir: otra columna.
            if (last is null || word.Baseline - last.Baseline > 1.9f * size || last.Baseline - word.Baseline > 1.5f * size) result.Add([]);
            result[^1].Add(word);
            last = word;
        }
        return result;
    }

    /// <summary>
    /// Los párrafos, en orden. Un renglón justificado con un hueco grande puede parecer dos columnas: si lo «puesto lado a lado» no pasa de unos pocos renglones y no tiene líneas
    /// dibujadas, se lee renglón por renglón, que es lo que da igual en los dos documentos.
    /// </summary>
    private static IEnumerable<PageBlock> Whole(IEnumerable<PageBlock> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case ParagraphBlock:
                    yield return block;
                    break;
                case TableBlock table:
                    float size = PageModel.Walk([table]).OfType<ParagraphBlock>().Select(p => p.Size).DefaultIfEmpty(0).Max();
                    if (table.Kind is TableKind.Layout or TableKind.Open && table.Box.Height < 4 * size) yield return table;
                    else foreach (var inside in table.Cells.SelectMany(c => Whole(c.Blocks))) yield return inside;
                    break;
                case ColumnsBlock columns:
                    foreach (var inside in columns.Columns.SelectMany(Whole)) yield return inside;
                    break;
            }
        }
    }

    private static int Find(List<PageBlock> blocks, float x, float y, int near)
    {
        int best = -1;
        float smallest = float.MaxValue;
        // Las palabras vienen casi en orden: primero, el párrafo de la anterior. Solo se acepta si ningún otro más chico la contiene.
        for (int i = 0; i < blocks.Count; i++)
        {
            var box = blocks[i].Box;
            if (!box.Has(x, y)) continue;
            float area = i == near ? box.Area * 0.99f : box.Area;
            if (area >= smallest) continue;
            (best, smallest) = (i, area);
        }
        if (best >= 0) return best;
        // Quedó apenas fuera de todos, como el final de un renglón más largo que los demás: es del que está al lado, a su altura.
        float closest = 40;
        for (int i = 0; i < blocks.Count; i++)
        {
            var box = blocks[i].Box;
            if (y < box.Y0 || y > box.Y1) continue;
            float distance = Math.Max(box.X0 - x, x - box.X1);
            if (distance < closest) (best, closest) = (i, distance);
        }
        return best;
    }

    private static bool SameLine(ContentWord a, ContentWord b) => Math.Abs(a.Baseline - b.Baseline) <= 0.45f * Math.Max(a.Size, b.Size);

    private static List<ContentWord> ByLines(List<ContentWord> words)
    {
        // Ordenar de a pares «misma línea» no sirve: con letras voladas no es una relación estable. Se arman las líneas de arriba abajo.
        var sorted = words.Select((w, i) => (Word: w, At: i)).OrderBy(p => p.Word.Baseline).ThenBy(p => p.At).ToList();
        var result = new List<ContentWord>(words.Count);
        for (int i = 0; i < sorted.Count;)
        {
            int j = i + 1;
            while (j < sorted.Count && SameLine(sorted[j - 1].Word, sorted[j].Word) && sorted[j].Word.Baseline - sorted[i].Word.Baseline <= 0.8f * sorted[i].Word.Size) j++;
            result.AddRange(sorted[i..j].OrderBy(p => p.Word.X0).ThenBy(p => p.At).Select(p => p.Word));
            i = j;
        }
        return result;
    }

    /// <summary>
    /// La misma palabra escrita de otra manera por otro programa: las tildes, en una pieza; las letras ligadas, separadas; sin guiones invisibles. Nada que cambie lo que se lee: un
    /// «²» sigue siendo distinto de un «2».
    /// </summary>
    internal static string Plain(string text)
    {
        bool plain = true;
        foreach (char c in text) plain &= c < 0x80 && c > 0x20;
        if (plain) return text;
        var sb = new System.Text.StringBuilder(text.Length + 4);
        foreach (char c in text)
        {
            _ = c switch
            {
                '\uFB00' => sb.Append("ff"),
                '\uFB01' => sb.Append("fi"),
                '\uFB02' => sb.Append("fl"),
                '\uFB03' => sb.Append("ffi"),
                '\uFB04' => sb.Append("ffl"),
                '\uFB05' or '\uFB06' => sb.Append("st"),
                '\u00AD' or '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF' => sb,
                '\u2010' or '\u2011' => sb.Append('-'),
                _ when char.IsWhiteSpace(c) || char.IsControl(c) => sb,
                _ => sb.Append(c),
            };
        }
        string clean = sb.ToString();
        try
        {
            return clean.IsNormalized() ? clean : clean.Normalize();
        }
        catch (ArgumentException)
        {
            return clean; // un PDF dañado puede traer medias letras
        }
    }

    /// <summary>Una sola copia de cada palabra: en un libro se repiten cientos de miles de veces.</summary>
    private string Once(string text)
    {
        if (_known.TryGetValue(text, out string? known)) return known;
        _known[text] = text;
        return text;
    }
}
