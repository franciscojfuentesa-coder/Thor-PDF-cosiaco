using System.Runtime.InteropServices;

namespace ThorPdf.Core.Comparison;

public enum ChangeKind
{
    Added,
    Removed,
    Modified,

    /// <summary>El mismo texto, en otro lugar.</summary>
    Moved,
    PageAdded,
    PageRemoved,
    PageMoved,

    /// <summary>Un encabezado o un pie que se repite: un solo cambio, aunque esté en todas las páginas.</summary>
    Running,

    /// <summary>Una imagen, un sello o un dibujo. Solo si se pidió comparar las imágenes.</summary>
    FigureAdded,
    FigureRemoved,
    FigureModified,
    FigureMoved,
}

/// <summary>Palabras seguidas de un documento. Vacío, solo dice el lugar: ante cuál va lo que el otro tiene de más.</summary>
public readonly record struct WordSpan(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>Un cambio y su lugar en los dos documentos.</summary>
public sealed record DocumentChange(ChangeKind Kind, WordSpan Old, WordSpan New)
{
    /// <summary>La página que se agregó, se quitó o se movió, en cada documento; −1 si el cambio no es de una página entera. En una figura, la página a la que hay que ir.</summary>
    public int OldPage { get; init; } = -1;
    public int NewPage { get; init; } = -1;

    /// <summary>En <see cref="ChangeKind.Running"/>, el renglón en cada documento; null si no está.</summary>
    public RunningLine? OldRunning { get; init; }
    public RunningLine? NewRunning { get; init; }

    /// <summary>El renglón, o la figura, sigue igual, pero falta en estas páginas del documento en que no está.</summary>
    public IReadOnlyList<int> Missing { get; init; } = [];

    /// <summary>En una figura, dónde está en cada documento: la misma puede cambiar en muchas páginas. En <see cref="Old"/> y <see cref="New"/>, junto a qué palabra.</summary>
    public IReadOnlyList<ComparedFigure> OldFigures { get; init; } = [];
    public IReadOnlyList<ComparedFigure> NewFigures { get; init; } = [];

    /// <summary>En una página con texto reconocido (OCR), la diferencia es de las que ese reconocimiento deja por sí solo (<see cref="Misreading"/>). Puede ser un cambio de verdad: se muestra igual, y se dice.</summary>
    public bool Doubtful { get; init; }

    public bool IsFigure => Kind >= ChangeKind.FigureAdded;
}

/// <summary>El resultado: los cambios en el orden del documento nuevo, y lo que no se pudo comparar.</summary>
public sealed class ComparisonResult
{
    public required ComparedText Old { get; init; }
    public required ComparedText New { get; init; }
    public required IReadOnlyList<DocumentChange> Changes { get; init; }

    /// <summary>Casi nada coincide: no son versiones del mismo documento, y la lista de cambios no dice mucho.</summary>
    public bool Unrelated { get; init; }

    /// <summary>
    /// Se comparó todo lo que hay. Si no, «sin diferencias» sería falso: hay páginas sin texto, o con el que leyó un OCR, texto que no se ve o más del que se lee.
    /// </summary>
    public bool Complete => Old.RecognizedPages == 0 && New.RecognizedPages == 0 && Old.PagesWithoutText.Count == 0 && New.PagesWithoutText.Count == 0 && !Old.Truncated && !New.Truncated && Old.Hidden == 0 && New.Hidden == 0;

    /// <summary>Lo que se comparó de las imágenes; null si no se pidió.</summary>
    public FigureTotals? Figures { get; init; }

    /// <summary>Encabezados y pies que cambiaron y no están en la lista, porque se pidió ignorarlos.</summary>
    public int Ignored { get; init; }

    /// <summary>Los dudosos que no están en la lista, porque se pidió ignorarlos.</summary>
    public int IgnoredDoubtful { get; init; }

    /// <summary>Lo que se miró en las dos páginas porque un OCR leyó otra cosa; null si no hizo falta o no se pudo.</summary>
    public ScanChecks? Checks { get; init; }

    /// <summary>El mismo resultado sin los encabezados y pies. Lo que se saca se cuenta: quien lo lea tiene que saberlo.</summary>
    public ComparisonResult WithoutRunning() => Copy([.. Changes.Where(c => c.Kind != ChangeKind.Running)], Figures, Ignored + Count(ChangeKind.Running), IgnoredDoubtful);

    /// <summary>El mismo resultado sin los dudosos, que también se cuentan.</summary>
    public ComparisonResult WithoutDoubtful() => Copy([.. Changes.Where(c => !c.Doubtful)], Figures, Ignored, IgnoredDoubtful + Changes.Count(c => c.Doubtful));

    /// <summary>El mismo resultado, con lo que cambió en las imágenes en su lugar de la lista.</summary>
    internal ComparisonResult With(IEnumerable<DocumentChange> figures, FigureTotals totals)
    {
        var rest = Changes.Where(c => c.Kind != ChangeKind.Running && !c.IsFigure).Concat(figures).OrderBy(Page).ThenBy(c => c.New.Start).ThenBy(c => c.Old.Start).ThenBy(c => c.NewFigures.Count > 0 ? c.NewFigures[0].Y : 0);
        int Page(DocumentChange c) => c.IsFigure ? c.NewPage : New.Words.Count == 0 ? 0 : New.Words[Math.Min(c.New.Start, New.Words.Count - 1)].Page;
        return Copy([.. Changes.Where(c => c.Kind == ChangeKind.Running), .. rest], totals, Ignored, IgnoredDoubtful);
    }

    internal ComparisonResult With(ScanChecks checks) => new() { Old = Old, New = New, Changes = Changes, Unrelated = Unrelated, Kept = Kept, PagePartners = PagePartners, Figures = Figures, Ignored = Ignored, IgnoredDoubtful = IgnoredDoubtful, Checks = checks };

    private ComparisonResult Copy(IReadOnlyList<DocumentChange> changes, FigureTotals? figures, int ignored, int doubtful) =>
        new() { Old = Old, New = New, Changes = changes, Unrelated = Unrelated, Kept = Kept, PagePartners = PagePartners, Figures = figures, Ignored = ignored, IgnoredDoubtful = doubtful, Checks = Checks };

    public int Count(ChangeKind kind) => Changes.Count(c => c.Kind == kind);

    /// <summary>Los tramos que siguen iguales, en orden: dónde empieza y termina cada uno en los dos documentos.</summary>
    internal IReadOnlyList<(int OldStart, int OldEnd, int NewStart, int NewEnd)> Kept { get; init; } = [];

    /// <summary>La página del nuevo que corresponde a cada una del anterior; −1 si no tiene.</summary>
    internal IReadOnlyList<int> PagePartners { get; init; } = [];

    /// <summary>La palabra del otro documento que está en el mismo lugar del texto, para que los dos se muevan juntos. Dentro de un cambio, donde el cambio termina.</summary>
    public int Partner(int word, bool fromOld)
    {
        int low = 0, high = Kept.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if ((fromOld ? Kept[middle].OldEnd : Kept[middle].NewEnd) <= word) low = middle + 1; else high = middle;
        }
        if (low == Kept.Count) return Math.Max(0, (fromOld ? New : Old).Words.Count - 1);
        var (oldStart, oldEnd, newStart, newEnd) = Kept[low];
        var (from, fromEnd, to, toEnd) = fromOld ? (oldStart, oldEnd, newStart, newEnd) : (newStart, newEnd, oldStart, oldEnd);
        // El mismo tramo puede tener otra cantidad de palabras, si una se cortó al final de un renglón.
        return word <= from ? to : Math.Min(toEnd - 1, to + (int)((long)(word - from) * (toEnd - to) / (fromEnd - from)));
    }
}

/// <summary>
/// Compara el texto entero de dos documentos, no página contra página: un párrafo agregado al principio corre todo lo que sigue, y no por eso cambió. No interpreta lo que dice.
/// Ante la duda muestra la diferencia; nunca da por igual algo que no lo es.
/// </summary>
public static class DocumentComparison
{
    /// <summary>Desde cuántas palabras iguales en otro lugar se habla de un texto movido. Con menos, podría ser casualidad.</summary>
    private const int MinMoved = 8;

    /// <summary>Una página con menos palabras se muestra como texto cambiado, no como página cambiada.</summary>
    private const int MinPage = 15;

    /// <summary>Parecido desde el que dos páginas son la misma, movida.</summary>
    private const double SamePage = 0.8;

    public static ComparisonResult Compare(ComparedText old, ComparedText @new, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(@new);
        var work = new Work(old.Finish(), @new.Finish(), ct);
        return work.Run();
    }

    private sealed class Work(ComparedText old, ComparedText @new, CancellationToken ct)
    {
        private readonly ComparedWord[] _old = [.. old.Words], _new = [.. @new.Words];
        private int[] _a = [], _b = [];

        /// <summary>Por cada palabra, si sigue en el otro documento.</summary>
        private bool[] _keptOld = [], _keptNew = [];
        private readonly List<(int, int, int, int)> _kept = [];

        /// <summary>La página del nuevo que corresponde a cada una del anterior; se calcula si hay encabezados o pies.</summary>
        private int[] _partners = [];

        public ComparisonResult Run()
        {
            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            _a = Ids(_old, ids);
            _b = Ids(_new, ids);
            (_keptOld, _keptNew) = (new bool[_a.Length], new bool[_b.Length]);
            int[] pair = SequenceMatch.Find(_a, _b, ct);
            var edits = Edits(pair);
            Settle(edits);
            int same = 0;
            foreach (bool k in _keptOld) if (k) same++;
            int least = Math.Min(_a.Length, _b.Length);
            bool unrelated = least >= 60 && same < least * 0.2;

            var changes = new List<DocumentChange>();
            foreach (var edit in edits) Describe(edit, changes);
            FindMovedPages(changes);
            FindMovedText(changes);
            var running = CompareRunning(changes);
            changes.Sort(static (x, y) => x.New.Start != y.New.Start ? x.New.Start.CompareTo(y.New.Start) : x.Old.Start.CompareTo(y.Old.Start));
            return new ComparisonResult { Old = old, New = @new, Changes = [.. running.Concat(changes).Select(Doubt)], Unrelated = unrelated, Kept = _kept, PagePartners = PagePairs(changes) };
        }

        /// <summary>Señala lo que quizás no cambió, si alguna de las dos páginas pasó por un OCR.</summary>
        private DocumentChange Doubt(DocumentChange change)
        {
            if (old.RecognizedPages + @new.RecognizedPages == 0) return change;
            if (change.Kind == ChangeKind.Running)
            {
                if (change is not { OldRunning: { } o, NewRunning: { } n, Missing.Count: 0 }) return change;
                bool read = o.Places.Any(p => old.IsRecognized(p.Page)) || n.Places.Any(p => @new.IsRecognized(p.Page));
                return read && (Misreading.MayBe(o.Text.Replace(" ", ""), n.Text.Replace(" ", "")) || SamePageMisread(o, n)) ? change with { Doubtful = true } : change;
            }
            if (change.Kind is not (ChangeKind.Added or ChangeKind.Removed or ChangeKind.Modified)) return change;
            if ((change.Kind == ChangeKind.Added && Unsure(@new, change.New)) || (change.Kind == ChangeKind.Removed && Unsure(old, change.Old))) return change with { Doubtful = true };
            return (Read(old, change.Old) || Read(@new, change.New)) && Misreading.MayBe(Joined(old, change.Old), Joined(@new, change.New)) ? change with { Doubtful = true } : change;

            // «Página 19» y «Pagina 19»: la numeración se compara en la misma hoja, no con la primera en que está.
            bool SamePageMisread(RunningLine o, RunningLine n)
            {
                foreach (var (page, span) in n.Places)
                {
                    var before = o.Places.FirstOrDefault(p => _partners[p.Page] == page, (-1, default));
                    if (before.Page < 0 || !Misreading.MayBe(Line(old, before.Span), Line(@new, span))) return false;
                }
                return n.Places.Count > 0;
            }

            static string Line(ComparedText text, WordSpan span) => string.Concat(text.RunningWords.Skip(span.Start).Take(span.Length).Select(w => w.Text));

            static string Joined(ComparedText text, WordSpan span) => string.Concat(text.Words.Skip(span.Start).Take(span.Length).Select(w => w.Text));

            static bool Unsure(ComparedText text, WordSpan span) => text.Words.Skip(span.Start).Take(span.Length).All(w => (w.Flags & ComparedWordFlags.Unsure) != 0);

            // Donde no está, cuenta la página en que iría.
            static bool Read(ComparedText text, WordSpan span)
            {
                for (int i = span.Start; i < Math.Max(span.End, span.Start + 1) && text.Words.Count > 0; i++)
                {
                    if (text.IsRecognized(text.Words[Math.Min(i, text.Words.Count - 1)].Page)) return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Los encabezados y pies que cambiaron. Que la numeración se corra porque hay otra cantidad de páginas no es un cambio: es la consecuencia de los que ya se muestran.
        /// </summary>
        private List<DocumentChange> CompareRunning(List<DocumentChange> pages)
        {
            var changes = new List<DocumentChange>();
            List<RunningLine> before = [.. old.Running], after = [.. @new.Running];
            if (before.Count + after.Count == 0) return changes;
            bool samePages = old.PageCount == @new.PageCount && !pages.Exists(c => c.Kind is ChangeKind.PageAdded or ChangeKind.PageRemoved or ChangeKind.PageMoved);
            int[] partner = _partners = samePages ? [.. Enumerable.Range(0, old.PageCount)] : Partners(), back = new int[@new.PageCount];
            foreach (var gone in pages.Where(c => c.Kind == ChangeKind.PageRemoved)) partner[gone.OldPage] = -1;
            Array.Fill(back, -1);
            for (int p = 0; p < partner.Length; p++) if (partner[p] >= 0) back[partner[p]] = p;
            foreach (var added in pages.Where(c => c.Kind == ChangeKind.PageAdded))
            {
                if (back[added.NewPage] >= 0) partner[back[added.NewPage]] = -1;
                back[added.NewPage] = -1;
            }
            foreach (var line in old.Running)
            {
                var same = after.Find(n => n.Top == line.Top && RunningText.Same(line.Pattern, old.PageCount, n.Pattern, @new.PageCount));
                if (same is null) continue;
                before.Remove(line);
                after.Remove(same);
                // Está en los dos, pero en uno falta en alguna página. Se mira hoja por hoja, con la suya del otro documento: contarlas no basta, porque con una hoja menos cada encabezado parecía
                // faltar en una página más. Las que se agregaron o se quitaron ya se dicen.
                var (absentOld, absentNew) = (Absent(old, line, same, back), Absent(@new, same, line, partner));
                if (absentNew.Count > 0) changes.Add(new DocumentChange(ChangeKind.Running, default, default) { OldRunning = line, Missing = absentNew });
                if (absentOld.Count > 0) changes.Add(new DocumentChange(ChangeKind.Running, default, default) { NewRunning = same, Missing = absentOld });
            }
            foreach (var line in before)
            {
                // El que ocupa su lugar: el del mismo borde y casi la misma altura.
                // O el que quizás dice lo mismo, mal leído por un OCR: ese puede estar a otra altura.
                var instead = after.Find(n => old.RecognizedPages + @new.RecognizedPages > 0 && n.Top == line.Top && Misreading.MayBe(line.Text.Replace(" ", ""), n.Text.Replace(" ", "")))
                    ?? after.Where(n => n.Top == line.Top && Math.Abs(n.Y - line.Y) < 0.03f).OrderBy(n => Math.Abs(n.Places[0].Page - line.Places[0].Page)).ThenBy(n => Math.Abs(n.Y - line.Y)).FirstOrDefault();
                if (instead is not null) after.Remove(instead);
                changes.Add(new DocumentChange(ChangeKind.Running, default, default) { OldRunning = line, NewRunning = instead ?? Usual(@new, line) });
            }
            changes.AddRange(after.Select(line => new DocumentChange(ChangeKind.Running, default, default) { OldRunning = Usual(old, line), NewRunning = line }));
            return changes;

            // Las páginas de este documento que no tienen nada en ese lugar, y cuya hoja en el otro sí tiene ese renglón.
            static List<int> Absent(ComparedText text, RunningLine line, RunningLine other, int[] mine)
            {
                var there = text.Running.Where(n => n.Top == line.Top && Math.Abs(n.Y - line.Y) < RunningText.SamePlace).SelectMany(n => n.Places.Select(p => p.Page)).ToHashSet();
                return [.. other.Places.Select(p => mine[p.Page]).Where(p => p >= 0 && !there.Contains(p)).Order()];
            }

            // El renglón que ocupa ese lugar en las demás páginas.
            static RunningLine? Usual(ComparedText text, RunningLine line) => text.Running.FirstOrDefault(n => n.Top == line.Top && Math.Abs(n.Y - line.Y) < RunningText.SamePlace);
        }

        /// <summary>
        /// Qué página del nuevo corresponde a cada una del anterior: la que comparte más texto con ella y, si casi no tiene, la que queda entre las mismas vecinas. -1: ninguna, es una hoja de más o de menos.
        /// </summary>
        /// <param name="least">Palabras en común que hacen falta.</param>
        private int[] Partners(int least = 1)
        {
            int[] partner = new int[old.PageCount];
            bool[] taken = new bool[@new.PageCount];
            Array.Fill(partner, -1);
            var votes = new Dictionary<(int Old, int New), int>();
            foreach (var (a0, a1, b0, b1) in _kept)
            {
                for (int i = 0; i < Math.Min(a1 - a0, b1 - b0); i++) CollectionsMarshal.GetValueRefOrAddDefault(votes, (_old[a0 + i].Page, _new[b0 + i].Page), out _)++;
            }
            foreach (var ((o, n), _) in votes.Where(v => v.Value >= least).OrderByDescending(v => v.Value).ThenBy(v => v.Key))
            {
                if (partner[o] >= 0 || taken[n]) continue;
                (partner[o], taken[n]) = (n, true);
            }
            Fill(partner);
            return partner;
        }

        /// <summary>Las que quedan entre las mismas vecinas, si en los dos son la misma cantidad.</summary>
        private void Fill(int[] partner)
        {
            bool[] taken = new bool[@new.PageCount];
            foreach (int n in partner) if (n >= 0) taken[n] = true;
            for (int from = 0; from < partner.Length; from++)
            {
                if (partner[from] >= 0) continue;
                int to = from;
                while (to < partner.Length && partner[to] < 0) to++;
                int first = from == 0 ? 0 : partner[from - 1] + 1, end = to == partner.Length ? taken.Length : partner[to];
                if (end - first == to - from && !taken.AsSpan(first, end - first).Contains(true)) for (int i = from; i < to; i++) (partner[i], taken[first + i - from]) = (first + i - from, true);
                from = to;
            }
        }

        /// <summary>
        /// Lo mismo, para moverse por los dos: pocas palabras no bastan para decir que una hoja es otra, y una hoja reemplazada en su lugar por otra sigue siendo la que hay que mirar.
        /// </summary>
        private int[] PagePairs(List<DocumentChange> changes)
        {
            int[] partner = Partners(least: 5);
            foreach (var gone in changes.Where(c => c.Kind == ChangeKind.PageRemoved)) partner[gone.OldPage] = -1;
            foreach (var added in changes.Where(c => c.Kind == ChangeKind.PageAdded))
            {
                int at = Array.IndexOf(partner, added.NewPage);
                if (at >= 0) partner[at] = -1;
            }
            Fill(partner);
            return partner;
        }

        private static int[] Ids(ComparedWord[] words, Dictionary<string, int> ids)
        {
            int[] result = new int[words.Length];
            for (int i = 0; i < words.Length; i++)
            {
                ref int id = ref CollectionsMarshal.GetValueRefOrAddDefault(ids, words[i].Text, out bool known);
                if (!known) id = ids.Count;
                result[i] = id;
            }
            return result;
        }

        private struct Edit
        {
            public int A0, A1, B0, B1;
        }

        /// <summary>Los tramos distintos. Una o dos palabras iguales por casualidad entre dos cambios grandes, como «de la», no los separan.</summary>
        private List<Edit> Edits(int[] pair)
        {
            var edits = new List<Edit>();
            int a = 0, b = 0;
            while (a < _a.Length || b < _b.Length)
            {
                if (a < _a.Length && pair[a] == b)
                {
                    (a, b) = (a + 1, b + 1);
                    continue;
                }
                var edit = new Edit { A0 = a, B0 = b };
                while (a < _a.Length && pair[a] < 0) a++;
                b = a < _a.Length ? pair[a] : _b.Length;
                (edit.A1, edit.B1) = (a, b);
                while (edits.Count > 0 && Casual(edits[^1], edit))
                {
                    (edit.A0, edit.B0) = (edits[^1].A0, edits[^1].B0);
                    edits.RemoveAt(edits.Count - 1);
                }
                edits.Add(edit);
            }
            return edits;

            static bool Casual(Edit left, Edit right)
            {
                int between = right.A0 - left.A1;
                int leftOld = left.A1 - left.A0, leftNew = left.B1 - left.B0, rightOld = right.A1 - right.A0, rightNew = right.B1 - right.B0;
                return between < Math.Max(leftOld, leftNew) && between < Math.Max(rightOld, rightNew) && between < leftOld + rightOld && between < leftNew + rightNew && between <= 12;
            }
        }

        /// <summary>
        /// Deja cada cambio donde una persona lo pondría. «A B A C» contra «A C» puede ser que sobre «A B» o «B A»: se elige lo que empieza con un párrafo o una página. Y quita lo que
        /// solo es otra manera de cortar las palabras.
        /// </summary>
        private void Settle(List<Edit> edits)
        {
            for (int i = 0; i < edits.Count; i++)
            {
                var e = edits[i];
                int back = Room(edits, i, before: true), ahead = Room(edits, i, before: false);
                if (e.A0 == e.A1)
                {
                    (e.B0, e.B1, e.A0) = Slide(_new, _b, e.B0, e.B1, e.A0, back, ahead);
                    e.A1 = e.A0;
                }
                else if (e.B0 == e.B1)
                {
                    (e.A0, e.A1, e.B0) = Slide(_old, _a, e.A0, e.A1, e.B0, back, ahead);
                    e.B1 = e.B0;
                }
                edits[i] = Trim(e);
            }
            edits.RemoveAll(e => e.A0 == e.A1 && e.B0 == e.B1);
            int a = 0, b = 0;
            foreach (var e in edits)
            {
                Array.Fill(_keptOld, true, a, e.A0 - a);
                Array.Fill(_keptNew, true, b, e.B0 - b);
                if (e.A0 > a && e.B0 > b) _kept.Add((a, e.A0, b, e.B0));
                (a, b) = (e.A1, e.B1);
            }
            Array.Fill(_keptOld, true, a, _keptOld.Length - a);
            Array.Fill(_keptNew, true, b, _keptNew.Length - b);
            if (a < _keptOld.Length && b < _keptNew.Length) _kept.Add((a, _keptOld.Length, b, _keptNew.Length));
        }

        /// <summary>Cuántas palabras iguales hay entre un cambio y su vecino.</summary>
        private int Room(List<Edit> edits, int i, bool before) => before
            ? edits[i].A0 - (i > 0 ? edits[i - 1].A1 : 0)
            : (i + 1 < edits.Count ? edits[i + 1].A0 : _a.Length) - edits[i].A1;

        private static (int Start, int End, int Other) Slide(ComparedWord[] words, int[] ids, int start, int end, int other, int back, int ahead)
        {
            const int Farthest = 4000;
            int best = 0, bestScore = Score(words, start) + Score(words, end);
            for (int s = 1; s <= Math.Min(back, Farthest) && ids[start - s] == ids[end - s]; s++) Try(-s);
            for (int s = 1; s <= Math.Min(ahead, Farthest) && ids[start + s - 1] == ids[end + s - 1]; s++) Try(s);
            return (start + best, end + best, other + best);

            void Try(int by)
            {
                int score = Score(words, start + by) + Score(words, end + by);
                if (score > bestScore) (best, bestScore) = (by, score);
            }
        }

        private static int Score(ComparedWord[] words, int at)
        {
            if (at == 0 || at == words.Length) return 8;
            var flags = words[at].Flags;
            if ((flags & ComparedWordFlags.Page) != 0) return 8;
            if ((flags & ComparedWordFlags.Paragraph) != 0) return 4;
            return words[at - 1].Text[^1] is '.' or ':' or ';' or '!' or '?' ? 1 : 0;
        }

        /// <summary>
        /// Un programa escribe «Total: 500» y otro «Total:500»; uno corta «docu-mento» al final del renglón y otro no. Las letras son las mismas: no es un cambio. Se quita de los dos
        /// extremos lo que se lee igual, y si no queda nada, no había diferencia.
        /// </summary>
        private Edit Trim(Edit e)
        {
            while (e.A0 < e.A1 && e.B0 < e.B1 && SameStart(e, out int a, out int b)) (e.A0, e.B0) = (e.A0 + a, e.B0 + b);
            while (e.A0 < e.A1 && e.B0 < e.B1 && SameEnd(e, out int a, out int b)) (e.A1, e.B1) = (e.A1 - a, e.B1 - b);
            return e;
        }

        private const int MostJoined = 24;

        private bool SameStart(Edit e, out int a, out int b)
        {
            for (a = 1, b = 1; ;)
            {
                switch (Compare(_old.AsSpan(e.A0, a), _new.AsSpan(e.B0, b)))
                {
                    case 0: return true;
                    case -1 when e.A0 + a < e.A1 && a < MostJoined: a++; break;
                    case 1 when e.B0 + b < e.B1 && b < MostJoined: b++; break;
                    default: return false;
                }
            }
        }

        private bool SameEnd(Edit e, out int a, out int b)
        {
            for (a = 1; a <= Math.Min(MostJoined, e.A1 - e.A0); a++)
            {
                for (b = 1; b <= Math.Min(MostJoined, e.B1 - e.B0); b++)
                {
                    if (Compare(_old.AsSpan(e.A1 - a, a), _new.AsSpan(e.B1 - b, b)) == 0) return true;
                }
            }
            (a, b) = (0, 0);
            return false;
        }

        /// <returns>0: se leen igual. −1 o 1: a la izquierda o a la derecha le faltan letras. 2: son distintas.</returns>
        private static int Compare(ReadOnlySpan<ComparedWord> x, ReadOnlySpan<ComparedWord> y)
        {
            int xw = 0, xc = 0, yw = 0, yc = 0;
            while (true)
            {
                while (xw < x.Length && xc == x[xw].Text.Length) (xw, xc) = (xw + 1, 0);
                while (yw < y.Length && yc == y[yw].Text.Length) (yw, yc) = (yw + 1, 0);
                if (xw == x.Length && yw == y.Length) return 0;
                if (xw == x.Length) return Cut(y[yw], yc) && yw == y.Length - 1 ? 0 : -1;
                if (yw == y.Length) return Cut(x[xw], xc) && xw == x.Length - 1 ? 0 : 1;
                if (x[xw].Text[xc] == y[yw].Text[yc]) (xc, yc) = (xc + 1, yc + 1);
                else if (Cut(x[xw], xc)) xc++;
                else if (Cut(y[yw], yc)) yc++;
                else return 2;
            }

            static bool Cut(in ComparedWord word, int at) => (word.Flags & ComparedWordFlags.Broken) != 0 && at == word.Text.Length - 1;
        }

        // ------------------------------------------------------------ De tramos a cambios

        /// <summary>Separa las páginas enteras que se quitaron o se agregaron del texto que cambió a su alrededor.</summary>
        private void Describe(Edit e, List<DocumentChange> changes)
        {
            var removed = WholePages(old, e.A0, e.A1);
            var added = WholePages(@new, e.B0, e.B1);
            if (removed.Count == 0 && added.Count == 0)
            {
                changes.Add(Text(e.A0, e.A1, e.B0, e.B1));
                return;
            }
            // Lo que queda antes de la primera página entera y después de la última, a cada lado.
            var (a0, a1, tailA) = Around(old, removed, e.A0, e.A1);
            var (b0, b1, tailB) = Around(@new, added, e.B0, e.B1);
            if (a0 > e.A0 || b0 > e.B0) changes.Add(Text(e.A0, a0, e.B0, b0));
            foreach (int page in removed)
            {
                var (start, end) = old.PageRange(page);
                changes.Add(new DocumentChange(ChangeKind.PageRemoved, new WordSpan(start, end - start), new WordSpan(b0, 0)) { OldPage = page });
            }
            foreach (int page in added)
            {
                var (start, end) = @new.PageRange(page);
                changes.Add(new DocumentChange(ChangeKind.PageAdded, new WordSpan(a1, 0), new WordSpan(start, end - start)) { NewPage = page });
            }
            if (tailA > a1 || tailB > b1) changes.Add(Text(a1, tailA, b1, tailB));

            static (int, int, int) Around(ComparedText text, List<int> pages, int from, int to) => pages.Count == 0
                ? (from, from, to)
                : (text.PageRange(pages[0]).Start, text.PageRange(pages[^1]).End, to);
        }

        private static DocumentChange Text(int a0, int a1, int b0, int b1) =>
            new(a0 == a1 ? ChangeKind.Added : b0 == b1 ? ChangeKind.Removed : ChangeKind.Modified, new WordSpan(a0, a1 - a0), new WordSpan(b0, b1 - b0));

        /// <summary>Las páginas que están enteras dentro de un tramo.</summary>
        private static List<int> WholePages(ComparedText text, int from, int to)
        {
            var pages = new List<int>();
            if (to - from < MinPage) return pages;
            for (int page = text.Words[from].Page; page < text.PageCount; page++)
            {
                var (start, end) = text.PageRange(page);
                if (end > to || start >= to) break;
                if (start >= from && end - start >= MinPage) pages.Add(page);
            }
            return pages;
        }

        // ------------------------------------------------------------ Lo que cambió de lugar

        private void FindMovedPages(List<DocumentChange> changes)
        {
            var removed = changes.Where(c => c.Kind == ChangeKind.PageRemoved).ToList();
            var added = changes.Where(c => c.Kind == ChangeKind.PageAdded).ToList();
            if (removed.Count == 0 || added.Count == 0) return;
            // Qué páginas comparten trozos poco comunes: así no hay que comparar todas contra todas.
            var where = new Dictionary<(int, int, int), List<int>>();
            for (int i = 0; i < removed.Count; i++)
            {
                foreach (var piece in Pieces(_a, removed[i].Old))
                {
                    if (!where.TryGetValue(piece, out var list)) where[piece] = list = [];
                    if (list.Count < 6) list.Add(i);
                }
            }
            var candidates = new List<(double Likeness, int Added, int Removed)>();
            for (int j = 0; j < added.Count; j++)
            {
                ct.ThrowIfCancellationRequested();
                var votes = new Dictionary<int, int>();
                foreach (var piece in Pieces(_b, added[j].New))
                {
                    if (where.TryGetValue(piece, out var list)) foreach (int i in list) votes[i] = votes.GetValueOrDefault(i) + 1;
                }
                foreach (var (i, _) in votes.OrderByDescending(v => v.Value).ThenBy(v => v.Key).Take(4))
                {
                    double likeness = Likeness(removed[i].Old, added[j].New);
                    if (likeness >= SamePage) candidates.Add((likeness, j, i));
                }
            }
            HashSet<int> usedRemoved = [], usedAdded = [];
            foreach (var (_, j, i) in candidates.OrderByDescending(c => c.Likeness).ThenBy(c => c.Added).ThenBy(c => c.Removed))
            {
                if (usedAdded.Contains(j) || !usedRemoved.Add(i)) continue;
                usedAdded.Add(j);
                changes.Remove(removed[i]);
                changes.Remove(added[j]);
                changes.Add(new DocumentChange(ChangeKind.PageMoved, removed[i].Old, added[j].New) { OldPage = removed[i].OldPage, NewPage = added[j].NewPage });
                Inside(removed[i].Old, added[j].New, changes);
            }
        }

        /// <summary>Lo que además cambió dentro de una página movida.</summary>
        private void Inside(WordSpan from, WordSpan to, List<DocumentChange> changes)
        {
            int[] a = _a[from.Start..from.End], b = _b[to.Start..to.End];
            int[] pair = SequenceMatch.Find(a, b, ct);
            int i = 0, j = 0;
            while (i < a.Length || j < b.Length)
            {
                if (i < a.Length && pair[i] == j)
                {
                    (i, j) = (i + 1, j + 1);
                    continue;
                }
                int a0 = i, b0 = j;
                while (i < a.Length && pair[i] < 0) i++;
                j = i < a.Length ? pair[i] : b.Length;
                var e = Trim(new Edit { A0 = from.Start + a0, A1 = from.Start + i, B0 = to.Start + b0, B1 = to.Start + j });
                if (e.A0 < e.A1 || e.B0 < e.B1) changes.Add(Text(e.A0, e.A1, e.B0, e.B1));
            }
        }

        private static HashSet<(int, int, int)> Pieces(int[] ids, WordSpan span)
        {
            var pieces = new HashSet<(int, int, int)>();
            for (int i = span.Start; i + 3 <= span.End; i++) pieces.Add((ids[i], ids[i + 1], ids[i + 2]));
            return pieces;
        }

        private double Likeness(WordSpan x, WordSpan y)
        {
            var counts = new Dictionary<int, int>();
            for (int i = x.Start; i < x.End; i++) counts[_a[i]] = counts.GetValueOrDefault(_a[i]) + 1;
            int shared = 0;
            for (int i = y.Start; i < y.End; i++)
            {
                int left = counts.GetValueOrDefault(_b[i]);
                if (left == 0) continue;
                counts[_b[i]] = left - 1;
                shared++;
            }
            return 2.0 * shared / (x.Length + y.Length);
        }

        private void FindMovedText(List<DocumentChange> changes)
        {
            var removed = new Dictionary<ulong, List<DocumentChange>>();
            foreach (var change in changes)
            {
                if (change.Kind != ChangeKind.Removed || change.Old.Length < MinMoved) continue;
                ulong hash = Hash(_a.AsSpan(change.Old.Start, change.Old.Length));
                if (!removed.TryGetValue(hash, out var list)) removed[hash] = list = [];
                list.Add(change);
            }
            if (removed.Count == 0) return;
            foreach (var change in changes.Where(c => c.Kind == ChangeKind.Added && c.New.Length >= MinMoved).ToList())
            {
                var here = _b.AsSpan(change.New.Start, change.New.Length);
                if (!removed.TryGetValue(Hash(here), out var list)) continue;
                var from = list.Find(c => _a.AsSpan(c.Old.Start, c.Old.Length).SequenceEqual(_b.AsSpan(change.New.Start, change.New.Length)));
                if (from is null) continue;
                list.Remove(from);
                changes.Remove(from);
                changes[changes.IndexOf(change)] = new DocumentChange(ChangeKind.Moved, from.Old, change.New);
            }
        }

        private static ulong Hash(ReadOnlySpan<int> items)
        {
            ulong hash = 14695981039346656037;
            foreach (int i in items) hash = (hash ^ (uint)i) * 1099511628211 ^ (hash >> 29);
            return hash;
        }
    }
}
