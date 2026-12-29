using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Ipc;
using Xunit;
using Xunit.Abstractions;

namespace ThorPdf.App.Tests;

/// <summary>Dos documentos a la vista al mismo tiempo, cada uno con su visor y su motor aislado, y una sola caché de imágenes.</summary>
[Collection("Preferencias")]
public sealed class PageAreaTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"thor-dos-{Guid.NewGuid():N}")).FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private DocumentViewModel Open(string name, int pages)
    {
        string path = Path.Combine(_dir, name);
        SamplePdf.Write(path, pages);
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.None);
        var client = WpfThread.Wait(RenderClient.StartAsync(probeDirectory: null, CancellationToken.None));
        var info = WpfThread.Wait(client.OpenFileAsync(file.SafeFileHandle, file.Length, null, CancellationToken.None));
        var doc = new DocumentViewModel(path, file.Length);
        doc.Load(client, info);
        doc.KeepSource(file);
        return doc;
    }

    private void WithTwo(int leftPages, int rightPages, Action<Window, PageArea, PageArea> test) => WpfThread.Run(() =>
    {
        PageViewer.AnimationsAllowed = () => false;
        var (first, second) = (Open("uno.pdf", leftPages), Open("dos.pdf", rightPages));
        PageArea left = new(), right = new();
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() }, Children = { left, right } };
        Grid.SetColumn(right, 1);
        var window = new Window { Width = 1200, Height = 700, Content = grid, ShowInTaskbar = false };
        window.Show();
        try
        {
            left.Show(first);
            right.Show(second);
            WpfThread.PumpUntil(() => Drawn(left) && Drawn(right));
            Assert.True(Drawn(left) && Drawn(right), "No se dibujaron las dos primeras páginas.");
            test(window, left, right);
        }
        finally
        {
            PageViewer.AnimationsAllowed = null;
            left.Show(null);
            right.Show(null);
            window.Close();
            WpfThread.Wait(first.DisposeAsync().AsTask());
            WpfThread.Wait(second.DisposeAsync().AsTask());
        }
    });

    /// <summary>En el registro de la compilación, además de en el detalle de la prueba.</summary>
    private void Report(string line)
    {
        output.WriteLine(line);
        DocumentNoticesTests.Report(line);
    }

    private static bool Drawn(PageArea area) => area.Document!.CurrentPageItem is { Image: not null };

    private static void Settle()
    {
        for (int i = 0; i < 4; i++) WpfThread.Pump();
    }

    [Fact]
    public void EachAreaKeepsItsOwnPlaceAndZoom() => WithTwo(30, 12, (_, left, right) =>
    {
        left.Viewer.GoToPage(17);
        WpfThread.PumpUntil(() => left.Document!.CurrentPage == 17 && Drawn(left));
        Settle();
        Assert.Equal(17, left.Document!.CurrentPage);
        Assert.Equal(1, right.Document!.CurrentPage); // el otro no se movió

        right.Viewer.SetZoom(_ => 0.5);
        Settle();
        Assert.Equal(0.5, right.Document!.Zoom, 3);
        Assert.Equal(1, left.Document!.Zoom, 3);

        // Y el lugar se conserva al ampliar, igual que en las pestañas.
        left.Viewer.SetZoom(_ => 1.5);
        WpfThread.PumpUntil(() => Drawn(left));
        Settle();
        Assert.Equal(17, left.Document!.CurrentPage);
        Assert.Equal(17, left.Viewer.CapturePlace(left.Document!)!.Page);
    });

    [Fact]
    public void TheKeyboardMovesOnlyTheAreaThatHasTheFocus() => WithTwo(20, 20, (window, left, right) =>
    {
        void Press(PageArea area, Key key)
        {
            var sheets = (ItemsControl)area.Content;
            sheets.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Settle();
        }
        Press(right, Key.PageDown);
        Assert.True(right.Viewer.Scroller!.VerticalOffset > 100);
        Assert.Equal(0, left.Viewer.Scroller!.VerticalOffset);
        Press(left, Key.End);
        WpfThread.PumpUntil(() => left.Document!.CurrentPage == 20);
        Assert.Equal(20, left.Document!.CurrentPage);
        Assert.True(right.Document!.CurrentPage < 5);
    });

    /// <summary>Recorrer los dos no puede gastar dos veces: lo que sale de pantalla va a la misma caché, con el mismo tope.</summary>
    [Fact]
    public void BothShareOneCacheWithOneLimit() => WithTwo(60, 60, (_, left, right) =>
    {
        long most = 0;
        for (int page = 1; page <= 60; page += 3)
        {
            left.Viewer.GoToPage(page);
            right.Viewer.GoToPage(61 - page);
            WpfThread.PumpUntil(() => Drawn(left) && Drawn(right));
            most = Math.Max(most, RenderCache.PageBytes);
            Assert.True(RenderCache.PageBytes <= RenderCache.PageBudget, $"La caché pasó de su tope: {RenderCache.PageBytes >> 20} de {RenderCache.PageBudget >> 20} MB.");
            // Una página que salió de pantalla suelta su imagen, en los dos.
            foreach (var area in new[] { left, right })
            {
                Assert.All(area.Document!.Pages.Where(p => !p.IsRealized), p => Assert.Null(p.Image));
                Assert.InRange(area.Document.Pages.Count(p => p.IsRealized), 1, 12);
            }
        }
        Report($"Dos documentos de 60 páginas a la vez: caché de {most >> 20} MB como máximo, tope de {RenderCache.PageBudget >> 20} MB");
    });

    // ---------------------------------------------------------------- Mucho zoom

    private static long Bytes(BitmapSource image) => (long)image.PixelWidth * image.PixelHeight * 4;

    /// <summary>Lo que ocupan las imágenes de un documento en pantalla.</summary>
    private static long OnScreen(DocumentViewModel doc) => doc.Pages.Sum(p => (p.Image is BitmapSource i ? Bytes(i) : 0) + (p.Detail is { } d ? Bytes(d.Image) : 0));

    /// <summary>La página actual está nítida: si es grande, con la zona que se ve encima.</summary>
    private static bool Sharp(PageArea area)
    {
        var doc = area.Document!;
        var page = doc.CurrentPageItem!;
        if (page.Image is null || page.IsRendering || page.IsDetailRendering) return false;
        if (!doc.IsZoomedIn(page)) return page.Detail is null && Math.Abs(page.RenderedZoom - doc.Zoom) < 0.001;
        return page.Detail is { } d && Math.Abs(d.Zoom - doc.Zoom) < 0.001 && area.Viewer.VisiblePart(page) is { } seen && Rect.Inflate(d.Place, 0.001, 0.001).Contains(seen);
    }

    private static void WaitSharp(PageArea area)
    {
        Settle();
        WpfThread.PumpUntil(() => Sharp(area));
        Assert.True(Sharp(area), $"No quedó nítida al {area.Document!.Zoom:P0}.");
    }

    /// <summary>Con mucho zoom se dibuja solo lo que se ve: la memoria deja de crecer, y a cada píxel de la pantalla le toca uno del motor.</summary>
    [Fact]
    public void DeepZoom_DrawsOnlyWhatIsSeen() => WithTwo(6, 2, (_, left, _) =>
    {
        var doc = left.Document!;
        var page = doc.Pages[0];
        long most = 0;
        foreach (double zoom in new[] { 1, 2, 4, 6, 8 })
        {
            left.Viewer.SetZoom(_ => zoom);
            WaitSharp(left);
            long whole = (long)(page.DisplayWidth * doc.DpiScale) * (long)(page.DisplayHeight * doc.DpiScale) * 4;
            Report($"Zoom {zoom:P0}: {OnScreen(doc) >> 20} MB en imágenes; la página entera serían {whole >> 20} MB");
            if (!doc.IsZoomedIn(page))
            {
                Assert.InRange(zoom, 1, 2); // el zoom normal sigue como siempre
                continue;
            }
            most = Math.Max(most, OnScreen(doc));
            Assert.InRange(Bytes((BitmapSource)page.Image!), 1, 17L << 20);
            // La zona tiene los píxeles justos para su lugar: ni se agranda ni se achica.
            var detail = page.Detail!;
            Assert.InRange(detail.Image.PixelWidth - detail.Place.Width * (page.DisplayWidth - 2) * doc.DpiScale, -1, 1);
            Assert.InRange(detail.Image.PixelHeight - detail.Place.Height * (page.DisplayHeight - 2) * doc.DpiScale, -1, 1);
        }
        Assert.True(doc.IsZoomedIn(page));
        Assert.True(most < 100L << 20, $"Con mucho zoom las imágenes ocupan {most >> 20} MB.");

        // Al desplazarse, la zona sigue a lo que se ve; la página entera no se pide otra vez.
        var background = page.Image;
        int drawn = doc.RenderCount;
        var before = page.Detail!.Place;
        left.Viewer.Scroller!.ScrollToVerticalOffset(left.Viewer.Scroller.VerticalOffset + 2500);
        left.Viewer.Scroller.ScrollToHorizontalOffset(left.Viewer.Scroller.HorizontalOffset + 900);
        WaitSharp(left);
        Assert.NotEqual(before, page.Detail!.Place);
        Assert.Same(background, page.Image);
        Assert.Equal(drawn, doc.RenderCount);

        // De un zoom grande a otro, tampoco. Y de vuelta al normal, todo como siempre.
        left.Viewer.SetZoom(_ => 5);
        WaitSharp(left);
        Assert.Same(background, page.Image);
        left.Viewer.SetZoom(_ => 1);
        WaitSharp(left);
        Assert.Null(page.Detail);
        Assert.InRange(((BitmapSource)page.Image!).PixelWidth, page.DisplayWidth * doc.DpiScale - 2, page.DisplayWidth * doc.DpiScale + 2);
    });

    /// <summary>Girar, cambiar el modo de lectura o irse a otra página no deja encima una zona que ya no corresponde.</summary>
    [Fact]
    public void DeepZoom_TheSharpPartFollowsTheView() => WithTwo(6, 2, (_, left, _) =>
    {
        var doc = left.Document!;
        left.Viewer.SetZoom(_ => 6);
        WaitSharp(left);
        doc.Rotate(1);
        Assert.All(doc.Pages, p => Assert.Null(p.Detail));
        WaitSharp(left);
        Assert.Equal(1, doc.CurrentPageItem!.Detail!.Rotation);

        DocumentViewModel.Reading = ReadingMode.Dark;
        try
        {
            doc.RefreshReading();
            WaitSharp(left);
            WpfThread.PumpUntil(() => doc.CurrentPageItem!.Detail is { Mode: ReadingMode.Dark });
            Assert.Equal(ReadingMode.Dark, doc.CurrentPageItem!.Detail!.Mode);
        }
        finally
        {
            DocumentViewModel.Reading = ReadingMode.Original;
        }

        var first = doc.Pages[0];
        left.Viewer.GoToPage(5);
        WpfThread.PumpUntil(() => doc.CurrentPage == 5);
        WaitSharp(left);
        Assert.Null(first.Detail);
        Assert.True(doc.Pages.Count(p => p.Detail is not null) <= 2, "Quedaron zonas de páginas que no se ven.");
    });

    /// <summary>Pantallas al 150 y al 200 %, páginas enormes y ventanas de 8K: la zona siempre cabe en lo que el motor acepta e incluye lo que se ve.</summary>
    [Theory]
    [InlineData(6349, 8979, 1500, 900)]
    [InlineData(12_700, 17_960, 3840, 2160)]
    [InlineData(72_000, 101_000, 7680, 4320)]
    [InlineData(300_000, 4000, 1900, 1000)]
    [InlineData(20_000, 60, 1900, 60)]
    public void DeepZoom_ThePlannedPartIsAlwaysAccepted(double width, double height, double seenWidth, double seenHeight)
    {
        foreach (double at in new[] { 0, 0.37, 1 })
        {
            double w = Math.Min(1, seenWidth / width), h = Math.Min(1, seenHeight / height);
            var seen = new Rect(at * (1 - w), at * (1 - h), w, h);
            var plan = DocumentViewModel.PlanDetail(width, height, seen);
            var request = new RenderPageRequest(0, plan.Width, plan.Height, 0, Part: plan.Part);
            Assert.Equal(request, MessageCodec.DecodeRenderPage(MessageCodec.Encode(request)));
            var place = new Rect(plan.Part.Left / (double)plan.Width, plan.Part.Top / (double)plan.Height, plan.Part.Width / (double)plan.Width, plan.Part.Height / (double)plan.Height);
            Assert.True(Rect.Inflate(place, 1e-4, 1e-4).Contains(seen), $"{place} no incluye {seen}");
        }
    }

    [Fact]
    public void WhatIsShownBesideIsTheLastToBeDropped() => WpfThread.Run(() =>
    {
        object beside = new(), other = new();
        var image = new WriteableBitmap(600, 600, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
        image.Freeze();
        try
        {
            RenderCache.ShowBeside(beside);
            for (int i = 0; i < 4; i++)
            {
                RenderCache.Put(beside, false, i, 1, 0, image);
                RenderCache.Put(other, false, i, 1, 0, image);
            }
            RenderCache.TrimInactive(0);
            Assert.NotNull(RenderCache.Take(beside, false, 0, 1, 0));
            Assert.Null(RenderCache.Take(other, false, 0, 1, 0));

            RenderCache.HideBeside(beside);
            RenderCache.TrimInactive(0);
            Assert.Null(RenderCache.Take(beside, false, 1, 1, 0));
        }
        finally
        {
            RenderCache.HideBeside(beside);
            RenderCache.Invalidate(beside);
            RenderCache.Invalidate(other);
        }
    });
}
