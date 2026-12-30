using System.Windows.Media.Imaging;
using ThorPdf.App;
using ThorPdf.App.ViewModels;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>Las páginas ya vistas se guardan comprimidas: vuelven idénticas, sin pedirlas al motor y sin mostrar nunca una versión anterior.</summary>
[Collection("Preferencias")]
public sealed class PageCacheTests : ConversionWindow
{
    private static void ShowPage(MainWindow w, DocumentViewModel doc, int page)
    {
        w.GoToPage(page + 1);
        WpfThread.PumpUntil(() => doc.Pages[page].IsRealized && AllDrawn(doc), $"No se dibujó la página {page + 1}.");
    }

    private static bool AllDrawn(DocumentViewModel doc) => doc.Pages.Where(p => p.IsRealized).All(p => p is { Image: not null, IsRendering: false } && Math.Abs(p.RenderedZoom - doc.Zoom) < 0.001);

    private static byte[] Pixels(PageViewModel page)
    {
        var image = (BitmapSource)page.Image!;
        var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0);
        return pixels;
    }

    /// <summary>WPF no repasa mientras haya menos del triple de las que necesita: la que se ve y las de alrededor.</summary>
    private const int MostInView = 24;

    /// <summary>Recorre el documento hasta que la primera página solo quede comprimida.</summary>
    private static byte[] LeaveFirstPacked(MainWindow w, DocumentViewModel doc)
    {
        ShowPage(w, doc, 0);
        byte[] seen = Pixels(doc.Pages[0]);
        for (int page = 2; page < doc.PageCount; page += 2)
        {
            ShowPage(w, doc, page);
            // Como quien lee. WPF suelta lo que salió de la vista en un repaso que, si la ventana está ocupada, deja para medio segundo después: en un equipo rápido, este recorrido
            // terminaba antes y ninguna página había salido. Que las suelte también es parte de lo que se comprueba: si no, todas quedarían en memoria.
            WpfThread.PumpUntil(() => doc.Pages.Count(p => p.IsRealized) <= MostInView, "Las páginas que salieron de la vista no se sueltan.");
            WpfThread.PumpUntil(() => !RenderCache.IsPacking, "Comprimir no termina."); // comprimir usa solo el procesador que sobra
        }
        Assert.True(RenderCache.PageCounts.Packed > 0, $"No se comprimió ninguna página. Guardadas: {RenderCache.PageCounts.All}, {RenderCache.PageBytes / 1048576.0:0.0} de {RenderCache.PageBudget / 1048576.0:0.0} MB. Memoria del equipo en uso: " +
            $"{RenderCache.MemoryLoadPercent()} %. Zoom {doc.Zoom:0.00}, página de {seen.Length / 1048576.0:0.0} MB, a la vista {doc.Pages.Count(p => p.IsRealized)}, dibujadas {doc.RenderCount}, en reposo: {doc.IsHibernated}.");
        return seen;
    }

    [Fact]
    public void APageAlreadySeen_ComesBackIdentical_WithoutTheEngine() => With(Document(60), (w, doc) =>
    {
        byte[] seen = LeaveFirstPacked(w, doc);
        var (all, packed) = RenderCache.PageCounts;
        Assert.True(all >= 50 && packed > all / 2, $"{all} páginas guardadas, {packed} comprimidas.");
        Assert.True(RenderCache.PageBytes <= RenderCache.PageBudget);
        long asIs = (long)seen.Length * all;
        DocumentNoticesTests.Report($"Páginas ya vistas: {all} en {RenderCache.PageBytes / 1048576.0:0.0} MB; sin comprimir serían {asIs / 1048576.0:0.0} MB");
        int drawn = doc.RenderCount;
        ShowPage(w, doc, 0);
        Assert.Equal(drawn, doc.RenderCount);
        Assert.True(Pixels(doc.Pages[0]).AsSpan().SequenceEqual(seen), "La página volvió distinta.");
    });

    /// <summary>Al volver a una página guardada y cambiar algo antes de que termine de descomprimirse, se ve la nueva y no la de antes.</summary>
    [Fact]
    public void WhatChangesMeanwhile_IsDrawnAgain() => With(Document(60), (w, doc) =>
    {
        byte[] seen = LeaveFirstPacked(w, doc);
        w.GoToPage(1);
        doc.SetZoom(doc.Zoom * 1.25);
        w.GoToPage(1);
        WpfThread.PumpUntil(() => doc.Pages[0].IsRealized && AllDrawn(doc));
        Assert.True(Pixels(doc.Pages[0]).Length > seen.Length);
        Assert.Equal(doc.Zoom, doc.Pages[0].RenderedZoom, 0.001);

        LeaveFirstPacked(w, doc);
        w.GoToPage(1);
        doc.Rotate(1);
        w.GoToPage(1);
        WpfThread.PumpUntil(() => doc.Pages[0].IsRealized && AllDrawn(doc) && doc.Pages[0].RenderedRotation == 1);
        var turned = (BitmapSource)doc.Pages[0].Image!;
        Assert.True(turned.PixelWidth > turned.PixelHeight, "La página se ve sin girar.");
    });
}
