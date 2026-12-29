using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using ThorPdf.App.Printing;
using ThorPdf.App.ViewModels;
using ThorPdf.Core;
using ThorPdf.Core.Conversion;
using ThorPdf.Core.Pdf;

namespace ThorPdf.App;

/// <summary>En qué se guarda la lista de comentarios.</summary>
internal enum CommentFormat { Excel, Csv, Pdf }

/// <summary>
/// Todos los comentarios del documento, con sus respuestas y su estado, en el orden de las páginas. En las planillas todo es texto: un comentario que empiece con «=» no se ejecuta.
/// </summary>
internal static class CommentExport
{
    /// <summary>Lo que cabe en una celda de Excel es algo más. Lo que sobra sigue en la fila de abajo, con el mismo número.</summary>
    internal const int MostChars = 32_000;

    private static readonly SheetStyle Plain = new("Calibri", 11, Wrap: true, Literal: true), Header = new("Calibri", 11, Bold: true, Back: 0xE8ECF4, Bottom: true, Wrap: true),
        Number = new("Calibri", 11, Align: TextAlign.Center), When = new("Calibri", 11, Align: TextAlign.Center, Format: "yyyy\\-mm\\-dd\\ hh:mm");

    /// <summary>Un comentario o una respuesta, ya numerado.</summary>
    /// <param name="Date">En la hora de este equipo; null si el PDF no la dice.</param>
    /// <param name="ReplyTo">El número del comentario al que responde; 0 si no es una respuesta.</param>
    internal sealed record Row(int Number, int Page, string Kind, string Author, DateTime? Date, string Text, string State, string StateBy, int ReplyTo);

    public static CommentFormat FormatOf(string path) => Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".CSV" => CommentFormat.Csv,
        ".PDF" => CommentFormat.Pdf,
        _ => CommentFormat.Excel,
    };

    public static byte[] Write(CommentFormat format, IReadOnlyList<CommentThread> threads, string title, Size paper, CancellationToken ct = default) => format switch
    {
        CommentFormat.Csv => Csv(Rows(threads), CultureInfo.CurrentCulture.TextInfo.ListSeparator),
        CommentFormat.Pdf => PdfSheets.Write(CommentSummary.Draw(title, threads, paper, ct), paper, L.F($"Comentarios de «{title}»"), ct),
        _ => SheetWriter.Write([Table(Rows(threads))]),
    };

    internal static List<Row> Rows(IReadOnlyList<CommentThread> threads)
    {
        var rows = new List<Row>();
        foreach (var thread in threads)
        {
            // Una respuesta puede responder a otra: se dice a cuál.
            var numbers = new Dictionary<int, int>();
            foreach (var entry in thread.Replies.Prepend(thread.Root))
            {
                var info = entry.Info;
                int number = numbers[info.Index] = rows.Count + 1;
                rows.Add(new Row(number, info.PageIndex + 1, entry.Kind, info.Author.Trim(), Local(info.Modified.Length > 0 ? info.Modified : info.Created), info.Contents.ReplaceLineEndings("\n").Trim(), entry.StatusText,
                    entry.HasStatus ? CommentEntry.Describe(entry.Status!) : "", entry.IsReply ? numbers.GetValueOrDefault(info.ReplyTo, numbers[thread.Root.Info.Index]) : 0));
            }
        }
        return rows;
    }

    private static DateTime? Local(string date) => PdfDate.Parse(date) is { } when ? TimeZoneInfo.ConvertTime(when, TimeZoneInfo.Local).DateTime : null;

    private static string[] Titles => [L.T("N.º"), L.T("Página"), L.T("Tipo"), L.T("Autor"), L.T("Fecha"), L.T("Comentario"), L.T("Estado"), L.T("Quién puso el estado"), L.T("Responde al N.º")];

    internal static Sheet Table(IReadOnlyList<Row> rows)
    {
        var sheet = new Sheet { Name = L.T("Comentarios"), Landscape = true, Frozen = 1 };
        sheet.Widths.AddRange([36, 48, 90, 110, 100, 360, 80, 150, 72]);
        int at = 0;
        for (int c = 0; c < Titles.Length; c++) Text(c, Titles[c], Header);
        at++;
        foreach (var row in rows)
        {
            for (int start = 0; start == 0 || start < row.Text.Length;)
            {
                int length = Math.Min(MostChars, row.Text.Length - start);
                if (length > 0 && start + length < row.Text.Length && char.IsHighSurrogate(row.Text[start + length - 1])) length--;
                Count(0, row.Number);
                Count(1, row.Page);
                Text(5, row.Text.Substring(start, length), Plain);
                if (start == 0)
                {
                    Text(2, row.Kind, Plain);
                    Text(3, row.Author, Plain);
                    // Excel no tiene fechas anteriores a 1900, y cuenta mal los primeros meses.
                    if (row.Date is { Year: > 1900 } date) sheet.Cells.Add(new SheetCell(at, 4, 1, 1, new CellValue(CellKind.Date, "", (decimal)Math.Round(date.ToOADate(), 8)), When));
                    else Text(4, Date(row), Plain);
                    Text(6, row.State, Plain);
                    Text(7, row.StateBy, Plain);
                    if (row.ReplyTo > 0) Count(8, row.ReplyTo);
                }
                at++;
                start += Math.Max(1, length);
            }
        }
        while (sheet.Heights.Count < at) sheet.Heights.Add(0);
        return sheet;

        void Text(int column, string text, SheetStyle style) => sheet.Cells.Add(new SheetCell(at, column, 1, 1, new CellValue(CellKind.Text, text), style));
        void Count(int column, int number) => sheet.Cells.Add(new SheetCell(at, column, 1, 1, new CellValue(CellKind.Number, "", number), Number));
    }

    /// <summary>
    /// Con la marca que Excel necesita para leer bien las tildes, y el separador que espera en este equipo: en Chile, el punto y coma. Lo que empiece como una fórmula lleva un apóstrofo delante.
    /// </summary>
    internal static byte[] Csv(IReadOnlyList<Row> rows, string separator)
    {
        if (separator is not ("," or ";")) separator = ",";
        var text = new StringBuilder();
        Line(Titles);
        foreach (var r in rows)
        {
            Line([N(r.Number), N(r.Page), Safe(r.Kind), Safe(r.Author), Date(r), Safe(r.Text), Safe(r.State), Safe(r.StateBy), r.ReplyTo > 0 ? N(r.ReplyTo) : ""]);
        }
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];

        void Line(string[] cells) => text.Append(string.Join(separator, cells.Select(c => c.Length > 0 && c.AsSpan().IndexOfAny("\",;\n\r\t") < 0 ? c : c.Length == 0 ? "" : '"' + c.Replace("\"", "\"\"", StringComparison.Ordinal) + '"'))).Append("\r\n");
        static string N(int value) => value.ToString(CultureInfo.InvariantCulture);
    }

    private static string Safe(string text) => text.AsSpan().TrimStart() is ['=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠', ..] ? "'" + text : text;

    private static string Date(Row row) => row.Date?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "";
}
