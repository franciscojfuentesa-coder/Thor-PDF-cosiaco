using System.IO.Compression;
using ThorPdf.Core.Imaging;
using ThorPdf.Core.Ipc;

namespace ThorPdf.Core.Conversion;

public sealed record SlideResult(byte[] Pptx, ConversionReport Report);

/// <summary>
/// Convierte un documento a PowerPoint: cada página es una diapositiva con su imagen exacta, y lo que se lee en ella va en las notas. Ni la imagen ni las notas llevan lo que el PDF tiene
/// tapado o invisible.
/// </summary>
public static class SlideConversion
{
    private const int Dpi = 150;

    public static async Task<SlideResult> ConvertAsync(IPageSource source, IReadOnlyList<int>? pages = null, IProgress<ConversionProgress>? progress = null, CancellationToken ct = default)
    {
        using var output = new MemoryStream();
        var report = await WriteAsync(source, output, pages, progress, ct).ConfigureAwait(false);
        return new SlideResult(output.ToArray(), report);
    }

    /// <summary>Escribe la presentación a medida que dibuja las páginas. Si algo falla, lo que quede en <paramref name="output"/> no sirve.</summary>
    public static async Task<ConversionReport> WriteAsync(IPageSource source, Stream output, IReadOnlyList<int>? pages = null, IProgress<ConversionProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        pages ??= [.. Enumerable.Range(0, source.PageCount)];
        var document = await TextConversion.ReadAsync(source, pages, progress, ct).ConfigureAwait(false);
        var report = new ConversionReport { Pages = pages.Count };
        if (pages.Count == 0) throw new ArgumentException("Se necesita al menos una página.", nameof(pages));
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var deck = new OoxmlWriter.SlideDeck(zip);
        long used = 0;
        foreach (var page in document.Pages)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ConversionProgress(ConversionStage.Pictures, page.Index + 1, pages.Count));
            report.HiddenWords += page.Covered;
            if (page.Kind == PageKind.Blank) report.BlankPages.Add(page.Index + 1);
            if (page.Kind == PageKind.Recognized) report.RecognizedPages.Add(page.Index + 1);
            var (w, h, _) = ImageSize.Of(page.Width, page.Height, Dpi);
            var image = await source.DrawAsync(new RenderPartRequest(pages[page.Index], 0, 0, 1, 1, w, h, WithText: true), ct).ConfigureAwait(false);
            string notes = TextConversion.PageText(page);
            SlideData slide;
            try
            {
                slide = await Task.Run(() => Encode(source, image, page, notes, tight: used > WordConversion.MaxPictures / 2), ct).ConfigureAwait(false);
            }
            finally
            {
                source.Release(image);
            }
            used += slide.Picture.Length;
            if (used > 2 * WordConversion.MaxPictures) throw new OutOfMemoryException(L.T("La presentación sería demasiado grande. Convierta el documento por partes."));
            report.Pictures++;
            await Task.Run(() => deck.Add(slide), ct).ConfigureAwait(false);
        }
        progress?.Report(new ConversionProgress(ConversionStage.Writing, pages.Count, pages.Count));
        await Task.Run(deck.Finish, ct).ConfigureAwait(false);
        return report;
    }

    /// <summary>Sin pérdida mientras pese poco, que es lo normal en una página de texto. Una página con fotos grandes, en JPEG de calidad alta.</summary>
    private static SlideData Encode(IPageSource source, PartImage image, PageModel page, string notes, bool tight)
    {
        var flat = WordConversion.Flatten(image);
        byte[] png = PngWriter.Encode(flat.Pixels, flat.Width, flat.Height, Dpi);
        if (png.Length > (tight ? 200_000 : 1_000_000) && source.Jpeg(flat, 93) is { } jpeg && jpeg.Length < 0.6 * png.Length) return new SlideData(jpeg, page.Width, page.Height, notes, IsJpeg: true);
        return new SlideData(png, page.Width, page.Height, notes);
    }
}
