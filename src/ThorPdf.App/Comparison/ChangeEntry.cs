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
    /// <summary>Lo menos que mide una marca, en milésimas de la página: una palabra de una letra tiene que encontrarse de un vistazo.</summary>
    private const double Wide = 14, Tall = 10, ChosenWide = 36, ChosenTall = 17;

    private readonly ComparedText _text, _other;
    private readonly PlaceMap? _map;
    private readonly bool _old;
    private readonly Dictionary<int, List<ChangeEntry>> _byPage = [];

    /// <param name="map">Dónde iría lo que en este documento no está; null si no se sabe.</param>
    public ChangeMarks(ComparisonResult result, bool old, IReadOnlyList<ChangeEntry> entries, PlaceMap? map)
    {
        (_text, _other, _old, _map) = (old ? result.Old : result.New, old ? result.New : result.Old, old, map);
        var text = _text;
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
                if (span.Length == 0) pages.Add(Gap(entry).Word.Page);
                else for (int page = text.Words[span.Start].Page; page <= text.Words[span.End - 1].Page; page++) pages.Add(page);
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

    /// <summary>
    /// Entre qué palabras iría lo que aquí no está: después de la anterior o antes de la siguiente. Cuando una termina una hoja y la otra empieza la que sigue, la que está más cerca del lugar que ocupa en
    /// el otro documento.
    /// </summary>
    private (ComparedWord Word, bool After) Gap(ChangeEntry entry)
    {
        int next = Span(entry).Start;
        if (next <= 0) return (_text.Words[0], false);
        if (next >= _text.Words.Count) return (_text.Words[^1], true);
        var (before, after) = (_text.Words[next - 1], _text.Words[next]);
        if (before.Page == after.Page && before.Y + before.H / 2 > after.Y) return (after, false); // el mismo renglón
        var there = _old ? entry.Change.New : entry.Change.Old;
        if (_map is null || there.Length == 0) return (after, false);
        var word = _other.Words[there.Start];
        var (page, part) = _map.Find(word.Page, word.Y + word.H / 2, fromOld: !_old, TogetherMode.ByContent);
        return Away(before) < Away(after) ? (before, true) : (after, false);
        double Away(ComparedWord w) => Math.Abs(w.Page + w.Y + w.H / 2 - page - part);
    }

    /// <summary>El lugar del cambio en su primera página, o el punto en que iría si aquí no está. De 0 a 1.</summary>
    public (int Page, double X, double Y, double W, double H)? Place(ChangeEntry entry)
    {
        int page = Math.Clamp(_old ? entry.OldPage : entry.NewPage, 0, Math.Max(0, _text.PageCount - 1));
        if (entry.Change.IsFigure)
        {
            var (here, there) = _old ? (entry.Change.OldFigures, entry.Change.NewFigures) : (entry.Change.NewFigures, entry.Change.OldFigures);
            var figure = (here.Count > 0 ? here : there)[0]; // donde no está, el lugar en que estaría
            return (page, figure.X, figure.Y, figure.W, figure.H);
        }
        if (entry.Change.Kind == ChangeKind.Running)
        {
            if ((Line(entry) ?? (_old ? entry.Change.NewRunning : entry.Change.OldRunning)) is not { } line) return null;
            var words = Line(entry) is { } own ? own.Places.Where(p => p.Page == page).SelectMany(p => _text.RunningWords.Skip(p.Span.Start).Take(p.Span.Length)).ToList() : [];
            return words.Count > 0 ? Around(page, words) : (page, 0, line.Y, 1, 0.012);
        }
        if (_text.Words.Count == 0) return null;
        var span = Span(entry);
        if (span.Length == 0)
        {
            var (word, after) = Gap(entry);
            return (word.Page, word.X + (after ? word.W : 0), word.Y, 0, word.H);
        }
        int first = _text.Words[span.Start].Page;
        var (_, stop) = _text.PageRange(first);
        return Around(first, [.. Enumerable.Range(span.Start, Math.Min(stop, span.End) - span.Start).Select(i => _text.Words[i])]);
    }

    private static (int, double, double, double, double) Around(int page, List<ComparedWord> words)
    {
        double x = words.Min(w => w.X), y = words.Min(w => w.Y);
        return (page, x, y, words.Max(w => w.X + w.W) - x, words.Max(w => w.Y + w.H) - y);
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
                    yield return AtTheMargin(f.Y * 1000, f.H * 1000, entry, strong);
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
                // Aquí no está: una raya señala entre qué palabras iría.
                var (word, after) = Gap(entry);
                if (word.Page != page.Index) continue;
                double x = Math.Clamp((word.X + (after ? word.W + 0.003 : -0.004)) * 1000, 9, 991), h = Math.Max(strong ? ChosenTall : Tall, word.H * 1000), y = Inside((word.Y + word.H / 2) * 1000 - h / 2, h);
                yield return new ChangeMark(x - (strong ? 2.5 : 1.25), y, strong ? 5 : 2.5, h, entry.Line);
                if (strong) foreach (double end in new[] { y, y + h - 2 }) yield return new ChangeMark(x - 9, end, 18, 2, entry.Line);
                yield return AtTheMargin(y, h, entry, strong);
                continue;
            }
            var (start, stop) = _text.PageRange(page.Index);
            int from = Math.Max(start, all.Start), to = Math.Min(stop, all.End);
            if (from < to) foreach (var mark in Marks(_text.Words, new WordSpan(from, to - from), entry, strong)) yield return mark;
        }
    }

    /// <summary>Una barra en el borde de la hoja, a la altura del cambio: se ve aunque sea una sola letra, y sin tapar nada.</summary>
    private static ChangeMark AtTheMargin(double y, double h, ChangeEntry entry, bool strong)
    {
        double tall = Math.Max(strong ? ChosenTall : Tall, h);
        return new ChangeMark(2, Inside(y + h / 2 - tall / 2, tall), strong ? 14 : 6, tall, entry.Line);
    }

    /// <summary>Que no se salga de la hoja.</summary>
    private static double Inside(double at, double length) => Math.Clamp(at, 0, Math.Max(0, 1000 - length));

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
            // El recuadro deja aire alrededor, y más el del elegido: si no, el de una coma o una cifra suelta no se distingue.
            double wide = Math.Min(996, Math.Max(w + (strong ? 10 : 2), strong ? ChosenWide : Wide)), tall = Math.Min(996, Math.Max(h + (strong ? 6 : 0), strong ? ChosenTall : Tall));
            double left = Inside(x + w / 2 - wide / 2, wide), top = Inside(y + h / 2 - tall / 2, tall);
            yield return new ChangeMark(left, top, wide, tall, entry.Fill, strong ? ChangePaints.Focus : null);
            if (strong && left > 3 && top > 3 && left + wide < 997 && top + tall < 997) yield return new ChangeMark(left - 3, top - 2, wide + 6, tall + 4, System.Windows.Media.Brushes.Transparent, entry.Line);
            bool removed = entry.Fill == ChangePaints.Of(ChangeKind.Removed).Fill;
            yield return new ChangeMark(x, removed ? y + h * 0.52 : y + h - 1.2, w, 1.4, entry.Line);
            yield return AtTheMargin(y, h, entry, strong);
        }
    }
}
