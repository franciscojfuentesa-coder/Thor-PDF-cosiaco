using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ThorPdf.App.Printing;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Printing;
using ThorPdf.Engine.Tests;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>Lo que mide en el papel lo que se imprime.</summary>
[Collection("Preferencias")]
public sealed class PrintSizeTests : ConversionWindow
{
    private const double Mm = 72 / 25.4;

    /// <summary>Una barra negra de 100 × 10 mm, en el centro de una hoja del tamaño pedido.</summary>
    private static byte[] Ruler(double width, double height)
    {
        string at = FormattableString.Invariant($"{width / 2 - 50 * Mm:0.####} {height / 2 - 5 * Mm:0.####} {100 * Mm:0.####} {10 * Mm:0.####}");
        return MiniPdf.Build(
        [
            MiniPdf.Obj("<</Type/Catalog/Pages 2 0 R>>"), MiniPdf.Obj("<</Type/Pages/Kids[3 0 R 3 0 R 3 0 R 3 0 R 3 0 R]/Count 5>>"),
            MiniPdf.Obj(FormattableString.Invariant($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 {width} {height}]/Contents 4 0 R>>")), MiniPdf.Stream("", $"0 g {at} re f"),
        ]);
    }

    private static readonly Size A4 = new(210 / 25.4 * 96, 297 / 25.4 * 96), Letter = new(816, 1056), A3 = new(297 / 25.4 * 96, 420 / 25.4 * 96);

    /// <summary>Lo negro de la hoja, en milímetros.</summary>
    private static Rect Black(PdfPaginator paginator, int sheet)
    {
        const double dpi = 300;
        var page = paginator.GetPage(sheet);
        var (w, h) = ((int)Math.Round(page.Size.Width / 96 * dpi), (int)Math.Round(page.Size.Height / 96 * dpi));
        var drawn = new RenderTargetBitmap(w, h, dpi, dpi, PixelFormats.Pbgra32);
        // Sobre papel blanco: en el borde de la página, un punto cubierto a medias quedaría a medio transparentar y se contaría como tinta.
        var white = new DrawingVisual();
        using (var dc = white.RenderOpen()) dc.DrawRectangle(Brushes.White, null, new Rect(page.Size));
        drawn.Render(white);
        drawn.Render(page.Visual);
        byte[] pixels = new byte[w * h * 4];
        drawn.CopyPixels(pixels, w * 4, 0);
        int left = w, top = h, right = -1, bottom = -1;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] > 100) continue;
            int x = i / 4 % w, y = i / 4 / w;
            (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
        }
        Assert.True(right >= 0, "No se dibujó la barra.");
        return new Rect(left / dpi * 25.4, top / dpi * 25.4, (right - left + 1) / dpi * 25.4, (bottom - top + 1) / dpi * 25.4);
    }

    [Fact]
    public void OneHundredMillimeters_MeasureOneHundred()
    {
        foreach (var (width, height) in new[] { (595.28, 841.89), (841.89, 595.28), (612.0, 792.0), (400.0, 200.0) })
        {
            With(Ruler(width, height), (_, doc) =>
            {
                foreach (var paper in new[] { A4, Letter, A3 })
                {
                    PdfPaginator Printed(double? scale, int perSheet = 1) => new(doc.Client!, doc.Pages, [0, 1, 2, 3, 4], paper, null, layout: new PrintLayout(scale, perSheet));
                    void Measure(double scale)
                    {
                        var bar = Black(Printed(scale), 0);
                        // Dos décimas de milímetro: un punto de la impresora y uno del dibujo.
                        double length = Math.Max(bar.Width, bar.Height), thick = Math.Min(bar.Width, bar.Height);
                        string what = $"Página de {width}×{height}, papel de {paper}, al {scale:P0}: mide {length:0.00} × {thick:0.00} mm.";
                        Assert.True(Math.Abs(length - 100 * scale) <= 0.2 && Math.Abs(thick - 10 * scale) <= 0.2, what);
                        Assert.True(Math.Abs(bar.X + bar.Width / 2 - paper.Width / 96 * 25.4 / 2) <= 0.2 && Math.Abs(bar.Y + bar.Height / 2 - paper.Height / 96 * 25.4 / 2) <= 0.2, what + " No quedó centrada.");
                    }
                    Measure(1);
                    Measure(0.5);
                    // Varias por hoja: cinco páginas en dos hojas de cuatro.
                    var several = Printed(null, 4);
                    Assert.Equal(2, several.PageCount);
                    Assert.True(Black(several, 0).Width > Black(several, 1).Width);
                }
            });
        }
    }

    [Fact]
    public void TheWindow_ChoosesTheSize_AndWarnsWhatWillBeCut() => With(Ruler(595.28, 841.89), (w, doc) =>
    {
        var window = MainWindow.CreatePrintWindow(doc, doc.Client!, Letter, false, []);
        (window.Owner, window.ShowActivated) = (w, false);
        window.Show();
        WpfThread.Wait(window.Shown);
        Assert.Equal(new PrintLayout(), window.Choice!.Layout);
        Assert.Equal("", window.Warning);

        window.Size(100); // una A4 en papel carta
        Assert.Equal(1, window.Choice!.Layout.Scale);
        Assert.Contains("5", window.Warning, StringComparison.Ordinal);
        window.Size(90);
        Assert.Equal(0.9, window.Choice!.Layout.Scale!.Value, 6);
        Assert.Equal("", window.Warning);
        foreach (int bad in new[] { 5, 401 })
        {
            window.Size(bad);
            Assert.Null(window.Choice);
            Assert.Contains("entre 10 y 400", window.Problem, StringComparison.Ordinal);
        }
        window.Size(90, 2);
        Assert.Equal(new PrintLayout(null, 2), window.Choice!.Layout); // se ajustan a su mitad
        WpfThread.Wait(window.Shown);
        Assert.Equal("Hoja 1 de 3", window.Where);
        window.Turn(2);
        WpfThread.Wait(window.Shown);
        Assert.Equal("Hoja 3 de 3", window.Where);
        Assert.NotNull(window.Sheet);
        window.Turn(0);
        WpfThread.Wait(window.Shown);
        SaveProblemDialogTests.Picture(window, "imprimir-tamano");
        window.Close();
    });
}
