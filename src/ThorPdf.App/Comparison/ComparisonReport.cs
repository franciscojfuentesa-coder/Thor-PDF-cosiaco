using System.Globalization;
using System.Text;
using System.Windows;
using ThorPdf.App.Printing;
using ThorPdf.Core.Comparison;
using ThorPdf.Core.Conversion;

namespace ThorPdf.App;

/// <summary>
/// La lista de cambios, tal como se ve en pantalla, en un libro de Excel o en un PDF. Lleva el texto completo de cada cambio y los nombres de los archivos, sin su carpeta, que puede decir quién es
/// la persona. Todo se escribe como texto: un párrafo que empiece con «=» no se ejecuta.
/// </summary>
internal static class ComparisonReport
{
    /// <summary>Lo que cabe en una celda es algo más; así queda lugar para decir que sigue.</summary>
    private const int MostChars = 30_000, Columns = 6;

    private static readonly SheetStyle Plain = new("Calibri", 11, Wrap: true, Literal: true), Title = new("Calibri", 14, Bold: true), Header = new("Calibri", 11, Bold: true, Back: 0xE8ECF4, Bottom: true, Wrap: true),
        Number = new("Calibri", 11, Wrap: true, Align: TextAlign.Center);

    public static byte[] Write(ComparisonResult result, IReadOnlyList<ChangeEntry> entries, string oldName, string newName) => SheetWriter.Write([Build(result, entries, oldName, newName)]);

    /// <summary>Lo mismo para leerlo o imprimirlo: un cambio debajo del otro, en hojas de ese tamaño.</summary>
    public static byte[] WritePdf(ComparisonResult result, IReadOnlyList<ChangeEntry> entries, string oldName, string newName, Size paper)
    {
        const double Indent = 18;
        var sheets = new TextSheets(paper, (i, total) => L.F($"Comparación de documentos · {i} de {total}"));
        sheets.Write(L.T("Comparación de documentos"), 18, strong: true);
        sheets.Write(L.F($"Documento anterior: {oldName}"), 12);
        sheets.Write(L.F($"Documento nuevo: {newName}"), 12);
        sheets.Space(6);
        sheets.Write(ComparisonWords.Summary(result), 12, strong: true);
        sheets.Write(ComparisonWords.Notes(result), 11);
        foreach (var entry in entries)
        {
            sheets.Space(12);
            string where = string.Join(" · ", new[] { (Name: L.T("Página en el anterior"), Pages: Pages(entry, old: true)), (Name: L.T("Página en el nuevo"), Pages: Pages(entry, old: false)) }
                .Where(p => p.Pages.Length > 0).Select(p => $"{p.Name}: {p.Pages}"));
            sheets.Write($"{entry.Number}. {entry.Kind}", 12.5, strong: true, keepBelow: 48);
            if (where.Length > 0) sheets.Write(where, 11, indent: Indent, keepBelow: 24);
            var (before, after) = Texts(result, entry.Change);
            if (before.Length > 0) sheets.Write($"{L.T("Decía")}: {before}", 12, indent: Indent);
            if (after.Length > 0) sheets.Write($"{L.T("Dice")}: {after}", 12, indent: Indent);
        }
        return PdfSheets.Write(sheets.Finish(), paper, L.T("Comparación de documentos"));
    }

    internal static Sheet Build(ComparisonResult result, IReadOnlyList<ChangeEntry> entries, string oldName, string newName)
    {
        var sheet = new Sheet { Name = L.T("Cambios"), Landscape = true };
        sheet.Widths.AddRange([32, 96, 62, 62, 250, 250]);
        int row = 0;
        Line(L.T("Comparación de documentos"), Title);
        Line(L.F($"Documento anterior: {oldName}"), Plain);
        Line(L.F($"Documento nuevo: {newName}"), Plain);
        Line(ComparisonWords.Summary(result), Plain with { Bold = true });
        Line(ComparisonWords.Notes(result), Plain, height: 48);
        row++;
        string[] titles = [L.T("N.º"), L.T("Cambio"), L.T("Página en el anterior"), L.T("Página en el nuevo"), L.T("Decía"), L.T("Dice")];
        for (int c = 0; c < titles.Length; c++) Put(c, titles[c], Header);
        row++;
        foreach (var entry in entries)
        {
            var (before, after) = Texts(result, entry.Change);
            sheet.Cells.Add(new SheetCell(row, 0, 1, 1, new CellValue(CellKind.Number, "", entry.Number), Number));
            Put(1, entry.Kind, Plain);
            Put(2, Pages(entry, old: true), Number with { Literal = true });
            Put(3, Pages(entry, old: false), Number with { Literal = true });
            Put(4, before, Plain);
            Put(5, after, Plain);
            row++;
        }
        while (sheet.Heights.Count < row) sheet.Heights.Add(0);
        return sheet;

        void Line(string text, SheetStyle style, float height = 0)
        {
            sheet.Cells.Add(new SheetCell(row, 0, 1, Columns, new CellValue(CellKind.Text, text), style));
            while (sheet.Heights.Count <= row) sheet.Heights.Add(0);
            sheet.Heights[row] = height;
            row++;
        }
        void Put(int column, string text, SheetStyle style) => sheet.Cells.Add(new SheetCell(row, column, 1, 1, new CellValue(CellKind.Text, text), style));
    }

    private static string Pages(ChangeEntry entry, bool old)
    {
        var change = entry.Change;
        // Donde no está, no se da una página: sería la de otra cosa.
        IEnumerable<int> pages = change.Kind switch
        {
            ChangeKind.Running => (old ? change.OldRunning : change.NewRunning)?.Places.Select(p => p.Page) ?? change.Missing,
            _ when change.IsFigure => (old ? change.OldFigures : change.NewFigures) is { Count: > 0 } f && change.Missing.Count == 0 ? f.Select(x => x.Page) : change.Missing,
            ChangeKind.Added or ChangeKind.PageAdded when old => [],
            ChangeKind.Removed or ChangeKind.PageRemoved when !old => [],
            _ => [old ? entry.OldPage : entry.NewPage],
        };
        return Ranges([.. pages.Distinct().Order()]);
    }

    /// <summary>«1-4, 7»: las páginas seguidas, juntas.</summary>
    internal static string Ranges(IReadOnlyList<int> pages)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < pages.Count; i++)
        {
            int from = i;
            while (i + 1 < pages.Count && pages[i + 1] == pages[i] + 1) i++;
            if (sb.Length > 0) sb.Append(", ");
            sb.Append((pages[from] + 1).ToString(CultureInfo.InvariantCulture));
            if (i > from) sb.Append('-').Append((pages[i] + 1).ToString(CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    private static (string Before, string After) Texts(ComparisonResult result, DocumentChange change)
    {
        if (change.Kind == ChangeKind.Running)
        {
            string gone = change.Missing.Count > 0 ? L.T("(falta en estas páginas)") : "";
            return (change.OldRunning?.Text ?? gone, change.NewRunning?.Text ?? gone);
        }
        if (change.IsFigure)
        {
            string picture = L.T("(imagen)"), other = L.T("(otra imagen)");
            return (change.OldFigures.Count > 0 ? picture : "", change.NewFigures.Count == 0 ? "" : change.Kind == ChangeKind.FigureModified ? other : picture);
        }
        return (All(result.Old, change.Old), All(result.New, change.New));
    }

    private static string All(ComparedText text, WordSpan span)
    {
        var sb = new StringBuilder();
        for (int i = span.Start; i < span.End; i++)
        {
            if (sb.Length + text.Words[i].Text.Length > MostChars) return sb.Append(' ').Append(L.T("… (sigue en el documento)")).ToString();
            if (sb.Length > 0) sb.Append((text.Words[i].Flags & ComparedWordFlags.Paragraph) != 0 ? '\n' : ' ');
            sb.Append(text.Words[i].Text);
        }
        return sb.ToString();
    }
}
