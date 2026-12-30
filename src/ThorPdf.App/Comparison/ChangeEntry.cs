using System.Windows.Media;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Comparison;

namespace ThorPdf.App;

/// <summary>Un cambio en la lista: qué es, dónde y el texto, en una frase.</summary>
internal sealed class ChangeEntry
{
    private const int MostWords = 24;

    public ChangeEntry(ComparisonResult result, DocumentChange change, int number)
    {
        (Change, Number) = (change, number);
        (Kind, Glyph) = change.Kind switch
        {
            ChangeKind.Added => (L.T("Agregado"), "+"),
            ChangeKind.Removed => (L.T("Eliminado"), "−"),
            ChangeKind.Modified => (L.T("Modificado"), "≠"),
            ChangeKind.Moved => (L.T("Cambió de lugar"), "⇄"),
            ChangeKind.PageAdded => (L.T("Página agregada"), "+"),
            ChangeKind.PageRemoved => (L.T("Página eliminada"), "−"),
            ChangeKind.PageMoved => (L.T("Página movida"), "⇄"),
            ChangeKind.FigureAdded => (L.T("Imagen agregada"), "+"),
            ChangeKind.FigureRemoved => (L.T("Imagen eliminada"), "−"),
            ChangeKind.FigureModified => (L.T("Imagen cambiada"), "≠"),
            ChangeKind.FigureMoved => (L.T("Imagen que cambió de lugar"), "⇄"),
            _ => (L.T("Encabezado o pie"), "≠"),
        };
        if (change.Doubtful) Kind = L.F($"{Kind} (dudoso)");
        (Fill, Line) = ChangePaints.Of(change.Kind == ChangeKind.Running
            ? change.OldRunning is null ? ChangeKind.Added : change.NewRunning is null ? ChangeKind.Removed : ChangeKind.Modified
            : change.Kind);
        OldPage = change.IsFigure ? change.OldPage : PageOf(result.Old, change.Old, change.OldRunning, change.NewRunning is null ? change.Missing : []);
        NewPage = change.IsFigure ? change.NewPage : PageOf(result.New, change.New, change.NewRunning, change.OldRunning is null ? change.Missing : []);
        Where = change.Kind switch
        {
            _ when change.IsFigure && FigurePages(change) is > 1 and var many => L.F($"en {many} páginas"),
            ChangeKind.FigureAdded => L.F($"pág. {NewPage + 1}"),
            ChangeKind.FigureRemoved => L.F($"pág. {OldPage + 1} del anterior"),
            ChangeKind.Added or ChangeKind.PageAdded => L.F($"pág. {NewPage + 1}"),
            ChangeKind.Removed or ChangeKind.PageRemoved => L.F($"pág. {OldPage + 1} del anterior"),
            ChangeKind.Running => Places(change),
            _ => OldPage == NewPage ? L.F($"pág. {NewPage + 1}") : L.F($"pág. {OldPage + 1} → {NewPage + 1}"),
        };
        Text = change.Kind switch
        {
            ChangeKind.FigureAdded => change.Missing.Count > 0 ? L.T("En esas páginas no estaba.") : L.T("Una imagen, un sello o un dibujo que no estaba."),
            ChangeKind.FigureRemoved => change.Missing.Count > 0 ? L.T("En esas páginas ya no está.") : L.T("Una imagen, un sello o un dibujo que ya no está."),
            ChangeKind.FigureModified => L.T("En su lugar hay otra, o la misma con cambios."),
            ChangeKind.FigureMoved => L.T("Es la misma, en otra parte del documento."),
            ChangeKind.Added => Quote(result.New, change.New),
            ChangeKind.Removed or ChangeKind.Moved => Quote(result.Old, change.Old),
            ChangeKind.Modified => Quote(result.Old, change.Old) + " → " + Quote(result.New, change.New),
            ChangeKind.PageAdded => Quote(result.New, change.New),
            ChangeKind.PageRemoved or ChangeKind.PageMoved => Quote(result.Old, change.Old),
            _ => Running(change),
        };
    }

    public DocumentChange Change { get; }
    public int Number { get; }
    public string Kind { get; }
    public string Glyph { get; }
    public string Where { get; }
    public string Text { get; }
    public Brush Fill { get; }
    public Brush Line { get; }

    /// <summary>La página a la que lleva en cada documento, desde 0.</summary>
    public int OldPage { get; }
    public int NewPage { get; }

    /// <summary>Para el lector de pantalla y al buscar escribiendo en la lista.</summary>
    public string AccessibleName => $"{Number}. {Kind}, {Where}. {Text}";
    public override string ToString() => AccessibleName;

    private static int FigurePages(DocumentChange change) => change.Missing.Count > 0 ? change.Missing.Count
        : Math.Max(change.OldFigures.Select(f => f.Page).Distinct().Count(), change.NewFigures.Select(f => f.Page).Distinct().Count());

    private static int PageOf(ComparedText text, WordSpan span, RunningLine? line, IReadOnlyList<int> missing)
    {
        if (missing.Count > 0) return missing[0];
        if (line is not null) return line.Places[0].Page;
        return text.Words.Count == 0 ? 0 : text.Words[Math.Min(span.Start, text.Words.Count - 1)].Page;
    }

    private static string Places(DocumentChange change)
    {
        int pages = change.Missing.Count > 0 ? change.Missing.Count : Math.Max(1, Fewest(change));
        int first = change.Missing.Count > 0 ? change.Missing[0] : ((change.OldRunning, change.NewRunning) switch
        {
            ({ } o, { } n) => o.Places.Count < n.Places.Count ? o : n,
            var (o, n) => n ?? o!,
        }).Places[0].Page;
        return pages == 1 ? L.F($"pág. {first + 1}") : L.F($"en {pages} páginas");
    }

    private static int Fewest(DocumentChange change) => (change.OldRunning, change.NewRunning) switch
    {
        ({ } o, { } n) => Math.Min(o.Places.Count, n.Places.Count),
        var (o, n) => (n ?? o!).Places.Count,
    };

    private static string Running(DocumentChange change) => (change.OldRunning, change.NewRunning) switch
    {
        ({ } o, { } n) => $"«{o.Text}» → «{n.Text}»",
        ({ } o, null) => L.F($"Ya no está: «{o.Text}»"),
        var (_, n) => L.F($"Nuevo: «{n!.Text}»"),
    };

    private static string Quote(ComparedText text, WordSpan span)
    {
        var sb = new System.Text.StringBuilder("«");
        int shown = Math.Min(span.Length, MostWords);
        for (int i = 0; i < shown; i++)
        {
            string word = text.Words[span.Start + i].Text;
            sb.Append(i > 0 ? " " : "").Append(word.Length > 60 ? word[..60] + "…" : word);
        }
        return sb.Append(shown < span.Length ? "…»" : "»").ToString();
    }
}

/// <summary>
/// Los colores del comparador. Van sobre la hoja, que es clara en los dos temas. No bastan solos: lo eliminado va tachado, lo agregado subrayado, y la lista lo dice con palabras.
/// </summary>
internal static class ChangePaints
{
    private static readonly (Brush Fill, Brush Line) Green = Pair(0x2E9E5B), Red = Pair(0xD23B32), Amber = Pair(0xD98A00), Blue = Pair(0x2F6FE0);

    public static Brush Focus { get; } = Freeze(new SolidColorBrush(Color.FromRgb(0x1B, 0x1D, 0x22)));

    public static (Brush Fill, Brush Line) Of(ChangeKind kind) => kind switch
    {
        ChangeKind.Added or ChangeKind.PageAdded or ChangeKind.FigureAdded => Green,
        ChangeKind.Removed or ChangeKind.PageRemoved or ChangeKind.FigureRemoved => Red,
        ChangeKind.Moved or ChangeKind.PageMoved or ChangeKind.FigureMoved => Blue,
        _ => Amber,
    };

    private static (Brush, Brush) Pair(uint rgb) => (Freeze(new SolidColorBrush(ThorTheme.ToColor(rgb, 0x3C))), Freeze(new SolidColorBrush(ThorTheme.ToColor(rgb))));

    private static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }
}

/// <summary>Qué se marca en cada página de uno de los dos documentos.</summary>
internal sealed class ChangeMarks
{
    private readonly ComparedText _text;
    private readonly bool _old;
    private readonly Dictionary<int, List<ChangeEntry>> _byPage = [];

    public ChangeMarks(ComparedText text, bool old, IReadOnlyList<ChangeEntry> entries)
    {
        (_text, _old) = (text, old);
        foreach (var entry in entries)
        {
            var pages = new SortedSet<int>();
            if (entry.Change.IsFigure)
            {
                foreach (var figure in Figures(entry)) pages.Add(figure.Page);
            }
            else if (entry.Change.Kind == ChangeKind.Running)
            {
                foreach (var (page, _) in Line(entry)?.Places ?? []) pages.Add(page);
            }
            else if (text.Words.Count > 0)
            {
                var span = Span(entry);
                int last = text.Words[Math.Clamp(span.End - 1, Math.Min(span.Start, text.Words.Count - 1), text.Words.Count - 1)].Page;
                for (int page = text.Words[Math.Min(span.Start, text.Words.Count - 1)].Page; page <= last; page++) pages.Add(page);
            }
            foreach (int page in pages)
            {
                if (!_byPage.TryGetValue(page, out var list)) _byPage[page] = list = [];
                list.Add(entry);
            }
        }
    }

    private WordSpan Span(ChangeEntry entry) => _old ? entry.Change.Old : entry.Change.New;

    private IReadOnlyList<ComparedFigure> Figures(ChangeEntry entry) => _old ? entry.Change.OldFigures : entry.Change.NewFigures;

    private RunningLine? Line(ChangeEntry entry) => _old ? entry.Change.OldRunning : entry.Change.NewRunning;

    /// <summary>El recuadro del cambio en su primera página, o el punto en que iría si aquí no está. De 0 a 1.</summary>
    public (int Page, double Top)? Place(ChangeEntry entry)
    {
        if (entry.Change.IsFigure)
        {
            var (here, there) = _old ? (entry.Change.OldFigures, entry.Change.NewFigures) : (entry.Change.NewFigures, entry.Change.OldFigures);
            int page = Math.Clamp(_old ? entry.OldPage : entry.NewPage, 0, Math.Max(0, _text.PageCount - 1));
            return (page, (here.Count > 0 ? here : there)[0].Y); // donde no está, el lugar en que estaría
        }
        if (entry.Change.Kind == ChangeKind.Running)
        {
            if ((Line(entry) ?? (_old ? entry.Change.NewRunning : entry.Change.OldRunning)) is not { } line) return null;
            int page = Math.Clamp(_old ? entry.OldPage : entry.NewPage, 0, Math.Max(0, _text.PageCount - 1));
            return (page, line.Y);
        }
        if (_text.Words.Count == 0) return null;
        var word = _text.Words[Math.Min(Span(entry).Start, _text.Words.Count - 1)];
        return (word.Page, word.Y);
    }

    public IEnumerable<ChangeMark> Of(PageViewModel page, ChangeEntry? current)
    {
        if (!_byPage.TryGetValue(page.Index, out var entries)) yield break;
        foreach (var entry in entries)
        {
            bool strong = entry == current;
            if (entry.Change.IsFigure)
            {
                // Solo el borde: teñirla cambiaría sus colores, que es justo lo que se quiere mirar.
                foreach (var f in Figures(entry))
                {
                    if (f.Page != page.Index) continue;
                    yield return new ChangeMark(f.X * 1000, f.Y * 1000, f.W * 1000, f.H * 1000, System.Windows.Media.Brushes.Transparent, strong ? ChangePaints.Focus : entry.Line);
                    foreach (var side in Frame(f, strong ? 6 : 3)) yield return side with { Fill = entry.Line };
                }
                continue;
            }
            if (entry.Change.Kind == ChangeKind.Running)
            {
                foreach (var (at, span) in Line(entry)!.Places)
                {
                    if (at == page.Index) foreach (var mark in Marks(_text.RunningWords, span, entry, strong)) yield return mark;
                }
                continue;
            }
            var all = Span(entry);
            if (all.Length == 0)
            {
                // Aquí no está: una raya fina señala entre qué palabras iría.
                bool end = all.Start >= _text.Words.Count;
                var next = _text.Words[end ? _text.Words.Count - 1 : all.Start];
                if (next.Page == page.Index) yield return new ChangeMark((next.X + (end ? next.W : 0)) * 1000 - 4, next.Y * 1000, strong ? 4 : 2.5, Math.Max(6, next.H * 1000), entry.Line);
                continue;
            }
            var (start, stop) = _text.PageRange(page.Index);
            int from = Math.Max(start, all.Start), to = Math.Min(stop, all.End);
            if (from < to) foreach (var mark in Marks(_text.Words, new WordSpan(from, to - from), entry, strong)) yield return mark;
        }
    }

    private static ChangeMark[] Frame(ComparedFigure f, double thick)
    {
        double x = f.X * 1000, y = f.Y * 1000, w = f.W * 1000, h = f.H * 1000, across = Math.Min(thick, w), down = Math.Min(thick, h);
        return [new(x, y, w, down, null!), new(x, y + h - down, w, down, null!), new(x, y, across, h, null!), new(x + w - across, y, across, h, null!)];
    }

    /// <summary>Un recuadro por renglón, con su raya: abajo en lo agregado, por el medio en lo eliminado.</summary>
    private static IEnumerable<ChangeMark> Marks(IReadOnlyList<ComparedWord> words, WordSpan span, ChangeEntry entry, bool strong)
    {
        for (int i = span.Start; i < span.End;)
        {
            var word = words[i];
            double x0 = word.X, y0 = word.Y, x1 = word.X + word.W, y1 = word.Y + word.H;
            for (i++; i < span.End && Math.Abs(words[i].Y + words[i].H / 2 - (y0 + y1) / 2) < 0.6 * Math.Max(words[i].H, y1 - y0) && words[i].X >= x0; i++)
            {
                (y0, x1, y1) = (Math.Min(y0, words[i].Y), Math.Max(x1, words[i].X + words[i].W), Math.Max(y1, words[i].Y + words[i].H));
            }
            double x = x0 * 1000, y = y0 * 1000, w = Math.Max(2, (x1 - x0) * 1000), h = Math.Max(2, (y1 - y0) * 1000);
            yield return new ChangeMark(x, y, w, h, entry.Fill, strong ? ChangePaints.Focus : null);
            bool removed = entry.Fill == ChangePaints.Of(ChangeKind.Removed).Fill;
            yield return new ChangeMark(x, removed ? y + h * 0.52 : y + h - 1.2, w, 1.4, entry.Line);
        }
    }
}
