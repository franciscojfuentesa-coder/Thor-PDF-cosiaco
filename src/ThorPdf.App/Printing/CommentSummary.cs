using System.Windows;
using System.Windows.Media;
using ThorPdf.App.ViewModels;
using ThorPdf.Core;

namespace ThorPdf.App.Printing;

/// <summary>
/// El texto de los comentarios en hojas aparte: lo que en la página se ve como un ícono, en papel no se puede abrir.
/// </summary>
internal static class CommentSummary
{
    private const double Indent = 22;

    /// <summary>Las hojas del resumen, del tamaño del papel. Ninguna si esas páginas no tienen comentarios.</summary>
    public static List<Drawing> Draw(string title, IEnumerable<CommentThread> threads, Size paper, CancellationToken ct = default)
    {
        var sheets = new TextSheets(paper, (i, total) => L.F($"Resumen de comentarios · {i} de {total}"));
        int page = -1;
        foreach (var thread in threads)
        {
            ct.ThrowIfCancellationRequested();
            if (page < 0) sheets.Write(L.F($"Comentarios de «{title}»"), 18, strong: true);
            if (thread.Root.Info.PageIndex != page)
            {
                page = thread.Root.Info.PageIndex;
                sheets.Space(12);
                sheets.Write(L.F($"Página {page + 1}"), 14, strong: true, keepBelow: 40);
            }
            Entry(thread.Root, 0);
            foreach (var reply in thread.Replies) Entry(reply, Indent);
        }
        return sheets.Finish();

        void Entry(CommentEntry entry, double indent)
        {
            sheets.Space(6);
            string head = string.Join(" · ", new[] { entry.Kind, entry.Byline, entry.StatusText }.Where(t => t.Length > 0));
            sheets.Write(head, 12.5, strong: true, indent, keepBelow: 30); // el encabezado no queda solo al pie
            string body = entry.Info.Contents.Trim();
            if (body.Length > 0) sheets.Write(body, 12, indent: indent);
            else if (!entry.IsReply) sheets.Write(L.T("(sin texto)"), 12, indent: indent);
        }
    }
}
