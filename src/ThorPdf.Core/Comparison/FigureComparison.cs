namespace ThorPdf.Core.Comparison;

/// <summary>Lo que se comparó de las imágenes.</summary>
/// <param name="Nearly">Las que se ven igual pero no lo son punto por punto: puede ser solo la manera de guardarlas, o un detalle muy pequeño.</param>
/// <param name="Undrawn">Las que no se pudieron dibujar, o no se pudieron buscar en la foto de su página, y por eso no se compararon.</param>
/// <param name="Scanned">Las que se buscaron en la foto de su página, porque el otro documento es un escaneo.</param>
public sealed record FigureTotals(int Old, int New, int Nearly, int Undrawn, int Scanned = 0);

/// <summary>
/// Qué imágenes, sellos y dibujos cambiaron. Se busca cada una por cómo se ve, no por su lugar: si un párrafo nuevo las corre, no cambiaron. La misma en muchas páginas, como un logotipo,
/// es un solo cambio.
/// </summary>
public static class FigureComparison
{
    /// <summary>Desde cuántas páginas una figura que se repite se trata como un encabezado.</summary>
    private const int MinRunning = 3;

    /// <param name="old">Cómo se ve cada una de <see cref="ComparedText.Figures"/>; null si no se pudo dibujar.</param>
    /// <returns>El mismo resultado, con las imágenes.</returns>
    public static ComparisonResult Add(ComparisonResult text, IReadOnlyList<FigureLook?> old, IReadOnlyList<FigureLook?> @new, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(@new);
        if (old.Count != text.Old.Figures.Count || @new.Count != text.New.Figures.Count) throw new ArgumentException("Falta cómo se ve alguna figura.");
        return new Work(text, old, @new, ct).Run();
    }

    private sealed class Work(ComparisonResult text, IReadOnlyList<FigureLook?> old, IReadOnlyList<FigureLook?> @new, CancellationToken ct)
    {
        private readonly List<DocumentChange> _changes = [];
        private readonly List<(ComparedFigure Old, ComparedFigure New)> _anchors = [];
        private int _nearly, _scanned, _unseen;

        private sealed record Item(ComparedFigure Figure, FigureLook Look, int Id);

        public ComparisonResult Run()
        {
            var ids = Identify();
            List<Item> before = Items(text.Old, old, ids, ChangeKind.PageRemoved), after = Items(text.New, @new, ids, ChangeKind.PageAdded);
            TakeScanned(before, fromOld: true);
            TakeScanned(after, fromOld: false);
            TakeRunning(before, after);

            // Las que siguen, en el mismo orden.
            int[] pair = SequenceMatch.Find([.. before.Select(i => i.Id)], [.. after.Select(i => i.Id)], ct);
            var free = new HashSet<int>(Enumerable.Range(0, after.Count));
            var left = new List<int>();
            for (int i = 0; i < pair.Length; i++)
            {
                if (pair[i] < 0) left.Add(i);
                else
                {
                    free.Remove(pair[i]);
                    Same(before[i], after[pair[i]]);
                }
            }

            // Las mismas, en otro lugar. En la misma parte del documento solo se acomodaron de otra manera.
            var moved = new List<(Item, Item)>();
            foreach (int i in left.ToList())
            {
                int to = free.Where(n => after[n].Id == before[i].Id).DefaultIfEmpty(-1).MinBy(n => n < 0 ? 0 : Math.Abs(after[n].Figure.Page - NewPageOf(before[i].Figure)));
                if (to < 0) continue;
                left.Remove(i);
                free.Remove(to);
                Same(before[i], after[to]);
                if (Math.Abs(after[to].Figure.Page - NewPageOf(before[i].Figure)) > 1 && !WithItsPage(before[i], after[to])) moved.Add((before[i], after[to]));
            }

            // Una ocupa el lugar de otra: es la misma, cambiada.
            var changed = new List<(Item, Item)>();
            foreach (var (i, n, _) in left.SelectMany(i => free.Select(n => (I: i, N: n, Away: Distance(before[i].Figure, after[n].Figure)))).Where(p => p.Away < 1).OrderBy(p => p.Away).ToList())
            {
                if (!left.Contains(i) || !free.Contains(n)) continue;
                left.Remove(i);
                free.Remove(n);
                changed.Add((before[i], after[n]));
            }
            foreach (var g in changed.GroupBy(c => (c.Item1.Id, c.Item2.Id))) Told(ChangeKind.FigureModified, g.Select(c => c.Item1.Figure), g.Select(c => c.Item2.Figure));
            foreach (var g in moved.GroupBy(c => c.Item1.Id)) Told(ChangeKind.FigureMoved, g.Select(c => c.Item1.Figure), g.Select(c => c.Item2.Figure));
            // Un logotipo que cambió en todas las páginas: que ahora haya una página más no es otro cambio.
            var renewed = changed.GroupBy(c => (c.Item1.Id, c.Item2.Id)).Where(g => g.Count() >= MinRunning).Select(g => g.Key).ToList();
            foreach (var g in left.Select(i => before[i]).GroupBy(i => i.Id).Where(g => !renewed.Exists(r => r.Item1 == g.Key))) Told(ChangeKind.FigureRemoved, g.Select(i => i.Figure), []);
            foreach (var g in free.Order().Select(n => after[n]).GroupBy(i => i.Id).Where(g => !renewed.Exists(r => r.Item2 == g.Key))) Told(ChangeKind.FigureAdded, [], g.Select(i => i.Figure));

            var totals = new FigureTotals(text.Old.Figures.Count, text.New.Figures.Count, _nearly, old.Count(l => l is null) + @new.Count(l => l is null) + _unseen, _scanned);
            return text.With(_changes, totals);
        }

        /// <summary>
        /// Las que en el otro documento caen en una página escaneada. Ahí no hay imágenes sueltas: la página entera es una foto, y un logotipo que está en las dos parecía eliminado. Se dice lo que se vio al
        /// buscarlas en la foto; si no se pudo, que no se compararon.
        /// </summary>
        private void TakeScanned(List<Item> items, bool fromOld)
        {
            var there = fromOld ? text.New : text.Old;
            if (there.RecognizedPages == 0) return;
            var found = new Dictionary<ComparedFigure, SeenFigure>();
            var pages = (text.Checks?.Seen ?? new Dictionary<(bool, int), SeenPage>()).Where(p => p.Key.Old != fromOld).OrderBy(p => p.Key.Page).Select(p => p.Value).ToList();
            // La misma página puede haberse mirado junto a dos: vale donde esté.
            foreach (var f in pages.SelectMany(p => p.Figures)) if (!found.TryGetValue(f.Figure, out var known) || f.Same < known.Same) found[f.Figure] = f;
            var differ = new List<(Item Item, SeenFigure Seen)>();
            items.RemoveAll(item =>
            {
                if (found.TryGetValue(item.Figure, out var seen))
                {
                    _scanned++;
                    if (seen.Same != SameZone.Yes) differ.Add((item, seen));
                    return true;
                }
                if (!there.IsRecognized(PageOf(item.Figure, fromOld))) return false;
                _unseen++;
                return true;
            });
            foreach (var g in differ.GroupBy(d => (d.Item.Id, d.Seen.Same, d.Seen.Empty)))
            {
                List<ComparedFigure> here = [.. g.Select(d => d.Item.Figure)], other = g.Key.Empty ? [] : [.. g.Select(d => d.Seen.There)];
                Told(!g.Key.Empty ? ChangeKind.FigureModified : fromOld ? ChangeKind.FigureRemoved : ChangeKind.FigureAdded, fromOld ? here : other, fromOld ? other : here, doubtful: g.Key.Same == SameZone.Unsure);
            }
            foreach (var ink in pages.SelectMany(p => p.Ink)) Told(fromOld ? ChangeKind.FigureAdded : ChangeKind.FigureRemoved, fromOld ? [] : [ink], fromOld ? [ink] : []);
        }

        private void Same(Item a, Item b)
        {
            _anchors.Add((a.Figure, b.Figure));
            if (a.Look.Key != b.Look.Key) _nearly++;
        }

        /// <summary>Un número por cada figura distinta de los dos documentos.</summary>
        private Dictionary<string, int> Identify()
        {
            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            var kinds = new List<FigureLook>();
            foreach (var look in old.Concat(@new).OfType<FigureLook>())
            {
                if (ids.ContainsKey(look.Key)) continue;
                ct.ThrowIfCancellationRequested();
                int id = kinds.FindIndex(k => k.Resembles(look));
                if (id < 0)
                {
                    id = kinds.Count;
                    kinds.Add(look);
                }
                ids[look.Key] = id;
            }
            return ids;
        }

        /// <summary>Lo de una página que se agregó o se quitó entera ya está dicho.</summary>
        private List<Item> Items(ComparedText from, IReadOnlyList<FigureLook?> looks, Dictionary<string, int> ids, ChangeKind whole)
        {
            var told = text.Changes.Where(c => c.Kind == whole).Select(c => whole == ChangeKind.PageAdded ? c.NewPage : c.OldPage).ToHashSet();
            return [.. from.Figures.Select((f, i) => (Figure: f, Look: looks[i])).Where(x => x.Look is not null && !told.Contains(x.Figure.Page)).Select(x => new Item(x.Figure, x.Look!, ids[x.Look!.Key]))];
        }

        /// <summary>Las que están en casi todas las páginas de los dos: solo importa en cuáles faltan.</summary>
        private void TakeRunning(List<Item> before, List<Item> after)
        {
            foreach (int id in before.Select(i => i.Id).Intersect(after.Select(i => i.Id)).ToList())
            {
                List<Item> a = before.FindAll(i => i.Id == id), b = after.FindAll(i => i.Id == id);
                HashSet<int> inOld = [.. a.Select(i => i.Figure.Page)], inNew = [.. b.Select(i => i.Figure.Page)];
                if (inOld.Count < MinRunning || inNew.Count < MinRunning || inOld.Count * 2 <= text.Old.PageCount || inNew.Count * 2 <= text.New.PageCount) continue;
                before.RemoveAll(i => i.Id == id);
                after.RemoveAll(i => i.Id == id);
                if (a.Exists(i => b.TrueForAll(j => j.Look.Key != i.Look.Key))) _nearly++;
                var goneOld = Absent(text.Old.PageCount, inOld, ChangeKind.PageRemoved);
                var goneNew = Absent(text.New.PageCount, inNew, ChangeKind.PageAdded);
                if (goneNew.Count > goneOld.Count) Told(ChangeKind.FigureRemoved, [a[0].Figure], [], goneNew);
                else if (goneOld.Count > goneNew.Count) Told(ChangeKind.FigureAdded, [], [b[0].Figure], goneOld);
            }

            List<int> Absent(int pages, HashSet<int> there, ChangeKind whole) =>
                [.. Enumerable.Range(0, pages).Except(there).Except(text.Changes.Where(c => c.Kind == whole).Select(c => whole == ChangeKind.PageAdded ? c.NewPage : c.OldPage))];
        }

        private bool WithItsPage(Item a, Item b) => text.Changes.Any(c => c.Kind == ChangeKind.PageMoved && c.OldPage == a.Figure.Page && c.NewPage == b.Figure.Page);

        /// <summary>La página del nuevo en que debería estar: la del texto que la acompaña y, si no hay, la de la figura anterior.</summary>
        private int NewPageOf(ComparedFigure f) => PageOf(f, fromOld: true);

        private int PageOf(ComparedFigure f, bool fromOld)
        {
            var (here, there) = fromOld ? (text.Old, text.New) : (text.New, text.Old);
            var (start, end) = here.PageRange(f.Page);
            if (start < end && there.Words.Count > 0) return there.Words[text.Partner(Nearest(here, f), fromOld)].Page;
            int shift = 0, closest = int.MaxValue;
            foreach (var (o, n) in _anchors)
            {
                var (mine, other) = fromOld ? (o, n) : (n, o);
                if (Math.Abs(mine.Page - f.Page) is var away && away < closest) (closest, shift) = (away, other.Page - mine.Page);
            }
            return Math.Clamp(f.Page + shift, 0, Math.Max(0, there.PageCount - 1));
        }

        /// <summary>La primera palabra que sigue a la figura en su página, o la última antes de ella.</summary>
        private static int Nearest(ComparedText from, ComparedFigure f)
        {
            var (start, end) = from.PageRange(f.Page);
            for (int i = start; i < end; i++) if (from.Words[i].Y >= f.Y) return i;
            return Math.Max(start, end - 1);
        }

        /// <summary>De 0 a 1: cuánto se parecen sus lugares. 1 o más: una no está donde estaba la otra.</summary>
        private double Distance(ComparedFigure a, ComparedFigure b)
        {
            int pages = Math.Abs(NewPageOf(a) - b.Page);
            if (pages > 1) return 2;
            double shape = Math.Abs(Math.Log(a.W * b.H / (double)(a.H * b.W))), size = Math.Abs(Math.Log(a.W * a.H / (double)(b.W * b.H)));
            // Otra forma y otro tamaño: una se quitó y otra se puso.
            if (shape > 0.7 || size > 1.6) return 2;
            double place = Math.Abs(a.X + a.W / 2 - b.X - b.W / 2) + Math.Abs(a.Y + a.H / 2 - b.Y - b.H / 2);
            return Math.Min(0.99, place / 2 + pages * 0.3 + shape / 10 + size / 10);
        }

        private void Told(ChangeKind kind, IEnumerable<ComparedFigure> before, IEnumerable<ComparedFigure> after, IReadOnlyList<int>? missing = null, bool doubtful = false)
        {
            List<ComparedFigure> a = [.. before.OrderBy(f => f.Page)], b = [.. after.OrderBy(f => f.Page)];
            int oldPage = a.Count > 0 ? a[0].Page : missing?[0] ?? PageOf(b[0], fromOld: false), newPage = b.Count > 0 ? b[0].Page : missing?[0] ?? PageOf(a[0], fromOld: true);
            _changes.Add(new DocumentChange(kind, At(text.Old, a.Count > 0 ? a[0] : b[0] with { Page = oldPage }), At(text.New, b.Count > 0 ? b[0] : a[0] with { Page = newPage }))
            {
                OldFigures = a, NewFigures = b, OldPage = oldPage, NewPage = newPage, Missing = missing ?? [], Doubtful = doubtful,
            });
        }

        private static WordSpan At(ComparedText from, ComparedFigure f)
        {
            var (start, end) = from.PageRange(f.Page);
            for (int i = start; i < end; i++) if (from.Words[i].Y >= f.Y) return new WordSpan(i, 0);
            return new WordSpan(end, 0);
        }
    }
}
