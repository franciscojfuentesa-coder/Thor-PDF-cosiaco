using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Printing;

namespace ThorPdf.App.Printing;

/// <summary>
/// Imprime páginas rasterizadas por el motor aislado: la cola de impresión de Windows nunca recibe
/// el PDF original, solo imágenes. Dónde y de qué tamaño va cada página lo decide <see cref="PrintLayout"/>.
/// </summary>
public sealed class PdfPaginator : DocumentPaginator
{
    /// <summary>Resolución de impresión. 300 ppp es suficiente para texto nítido sin exceder los límites del motor.</summary>
    public const double PrintDpi = 300;

    private readonly RenderClient _client;
    private readonly IReadOnlyList<PageViewModel> _pages;
    private readonly IReadOnlyList<int> _indices;
    private readonly Action<int, int>? _progress;
    private readonly CommentView _comments;
    private readonly IReadOnlyList<Drawing> _extra;
    private readonly double _dpi;
    private readonly PrintLayout _layout;
    private Size _pageSize;

    /// <param name="comments">Imprimir los comentarios o no. No depende de si en pantalla están ocultos.</param>
    /// <param name="extra">Hojas ya dibujadas que van después de las páginas (el resumen de comentarios).</param>
    /// <param name="dpi">Menos, si el autor solo permite imprimir en baja calidad.</param>
    /// <param name="layout">Si no se indica, una página por hoja, ajustada.</param>
    public PdfPaginator(RenderClient client, IReadOnlyList<PageViewModel> pages, IReadOnlyList<int> indices, Size paperSize, Action<int, int>? progress, bool comments = true,
        IReadOnlyList<Drawing>? extra = null, double dpi = PrintDpi, PrintLayout? layout = null)
    {
        _layout = layout ?? new PrintLayout();
        _extra = extra ?? [];
        _dpi = dpi;
        _comments = comments ? CommentView.AsInFile : CommentView.Hidden;
        _client = client;
        _pages = pages;
        _indices = indices;
        _pageSize = paperSize;
        _progress = progress;
    }

    public override bool IsPageCountValid => true;
    public override int PageCount => PageSheets + _extra.Count;

    /// <summary>Las hojas con páginas, sin contar las del resumen.</summary>
    private int PageSheets => _layout.SheetsFor(_indices.Count);
    public override Size PageSize { get => _pageSize; set => _pageSize = value; }
    public override IDocumentPaginatorSource? Source => null;

    public override DocumentPage GetPage(int pageNumber)
    {
        _progress?.Invoke(pageNumber + 1, PageCount);
        var visual = new DrawingVisual();
        if (pageNumber >= PageSheets)
        {
            using (var dc = visual.RenderOpen()) dc.DrawDrawing(_extra[pageNumber - PageSheets]);
            return new DocumentPage(visual, _pageSize, new Rect(_pageSize), new Rect(_pageSize));
        }
        // GetPage es síncrono por diseño de WPF. Nada de lo que se espera vuelve al hilo de la ventana, así que esperar aquí no bloquea al motor.
        var drawn = DrawAsync(pageNumber, _dpi).GetAwaiter().GetResult();
        using (var dc = visual.RenderOpen()) Put(dc, drawn, _dpi);
        var content = drawn.Aggregate(Rect.Empty, (all, one) => Rect.Union(all, one.Target));
        content.Intersect(new Rect(_pageSize));
        return new DocumentPage(visual, _pageSize, new Rect(_pageSize), content);
    }

    /// <summary>La hoja como saldrá, con menos resolución: la dibuja lo mismo que imprime. Se llama desde el hilo de la ventana.</summary>
    public async Task<ImageSource> PreviewAsync(int pageNumber, double dpi)
    {
        var sheet = new DrawingGroup();
        if (pageNumber >= PageSheets)
        {
            using var dc = sheet.Open();
            dc.DrawRectangle(Brushes.White, null, new Rect(_pageSize));
            dc.DrawDrawing(_extra[pageNumber - PageSheets]);
        }
        else
        {
            var drawn = await DrawAsync(pageNumber, dpi);
            using var dc = sheet.Open();
            dc.DrawRectangle(Brushes.White, null, new Rect(_pageSize));
            Put(dc, drawn, dpi);
        }
        sheet.Freeze();
        var image = new DrawingImage(sheet);
        image.Freeze();
        return image;
    }

    /// <summary>Lo que se sale del papel se corta aquí: la vista previa muestra lo mismo que la impresora.</summary>
    private void Put(DrawingContext dc, IEnumerable<(PageBitmap Bitmap, Rect Target)> pages, double dpi)
    {
        dc.PushClip(new RectangleGeometry(new Rect(_pageSize)));
        foreach (var (bitmap, target) in pages) dc.DrawImage(BitmapFactory.Create(bitmap, dpi, dpi), target);
        dc.Pop();
    }

    private async Task<List<(PageBitmap Bitmap, Rect Target)>> DrawAsync(int sheet, double dpi)
    {
        const double dip = 96 / 72.0; // la hoja se mide en 1/96 de pulgada; el PDF, en 1/72
        var pages = _indices.Skip(sheet * _layout.PerSheet).Take(_layout.PerSheet).Select(i => _pages[i]).ToList();
        var places = _layout.Place(_pageSize.Width / dip, _pageSize.Height / dip, [.. pages.Select(p => (p.WidthPt, p.HeightPt))]);
        var drawn = new List<(PageBitmap, Rect)>();
        for (int i = 0; i < pages.Count; i++)
        {
            var place = places[i];
            bool turned = place.Rotation % 2 == 1;

            // Píxeles para el tamaño impreso, dentro de los límites del motor (se piden sin rotar).
            double pxW = (turned ? place.Height : place.Width) / 72 * dpi;
            double pxH = (turned ? place.Width : place.Height) / 72 * dpi;
            double limit = Math.Min(1.0, Math.Min(Limits.MaxBitmapDimension / Math.Max(pxW, pxH), Math.Sqrt(Limits.MaxBitmapPixels / (pxW * pxH))));
            int w = Math.Max(1, (int)(pxW * limit));
            int h = Math.Max(1, (int)(pxH * limit));
            var bitmap = await _client.RenderAsync(new RenderPageRequest(pages[i].Index, w, h, place.Rotation, Comments: _comments), CancellationToken.None).ConfigureAwait(false);
            drawn.Add((bitmap, new Rect(place.X * dip, place.Y * dip, place.Width * dip, place.Height * dip)));
        }
        return drawn;
    }
}
