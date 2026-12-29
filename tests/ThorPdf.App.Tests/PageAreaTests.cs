using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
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
        output.WriteLine($"[MEDICION] Dos documentos de 60 páginas a la vez: caché de {most >> 20} MB como máximo, tope de {RenderCache.PageBudget >> 20} MB");
    });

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
