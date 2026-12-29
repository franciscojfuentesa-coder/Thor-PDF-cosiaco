using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ThorPdf.App;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>
/// Llevar la ventana a otro monitor con otra escala. En GitHub hay uno solo, así que a la ventana se le entrega el mismo aviso que manda Windows al cruzar de uno a otro, con la medida que le
/// sugiere; lo que sigue (cambiar de tamaño, volver a distribuir y dibujar) es lo de verdad.
/// </summary>
[Collection("Preferencias")]
public sealed class MonitorScaleTests : IDisposable
{
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Instance;

    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"thor-monitores-{Guid.NewGuid():N}")).FullName;
    private readonly string _previousPreferences = Preferences.FilePath, _previousRecent = RecentFiles.FilePath;

    public MonitorScaleTests()
    {
        Preferences.FilePath = Path.Combine(_dir, "preferencias.json");
        RecentFiles.FilePath = Path.Combine(_dir, "recientes.json");
        Preferences.Reset();
        RecentFiles.Reset();
        Preferences.Language = AppLanguage.Spanish;
        Preferences.Theme = AppTheme.Light;
        PageViewer.AnimationsAllowed = () => false;
    }

    public void Dispose()
    {
        WpfThread.Run(() =>
        {
            PageViewer.AnimationsAllowed = null;
            Preferences.FilePath = _previousPreferences;
            RecentFiles.FilePath = _previousRecent;
            Preferences.Reset();
            RecentFiles.Reset();
            L.Use(null);
            LiveText.Instance.Refresh();
        });
        Directory.Delete(_dir, recursive: true);
    }

    private static void Prepare()
    {
        Localization.Install();
        ThorTheme.Refresh(Application.Current);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Corners
    {
        public int Left, Top, Right, Bottom;
    }

    private static void MoveToMonitor(Window w, double scale)
    {
        var target = HwndSource.FromHwnd(new WindowInteropHelper(w).Handle)!.CompositionTarget!;
        var handler = target.GetType().GetMethod("HandleDpiChangedMessage", Any);
        Assert.NotNull(handler);
        int dpi = (int)Math.Round(96 * scale);
        nint suggested = Marshal.AllocHGlobal(Marshal.SizeOf<Corners>());
        try
        {
            Marshal.StructureToPtr(new Corners { Right = (int)(w.ActualWidth * scale), Bottom = (int)(w.ActualHeight * scale) }, suggested, false);
            Assert.True((bool)handler.Invoke(target, [(nint)(dpi | dpi << 16), suggested])!, "La ventana no atendió el cambio de escala.");
        }
        finally
        {
            Marshal.FreeHGlobal(suggested);
        }
        WpfThread.Pump();
        Assert.Equal(scale, VisualTreeHelper.GetDpi(w).DpiScaleX, 3);
    }

    /// <summary>
    /// Espera a que todo lo que está a la vista haya quedado bien. No basta con esperar a que esté dibujado y mirarlo después: entre una cosa y otra la ventana puede mostrar una página más, recién pedida.
    /// Lo que quede mal, borroso o vacío no se arregla solo, así que la espera se agota y se dice qué era.
    /// </summary>
    private static void Settled(Func<string?> wrong)
    {
        try
        {
            WpfThread.PumpUntil(() => wrong() is null);
        }
        catch (TimeoutException)
        {
            Assert.Fail(wrong() ?? "Recién quedó bien al agotarse la espera.");
        }
    }

    /// <summary>Cada página a la vista tiene los puntos de este monitor: ni borrosa por venir de uno con menos, ni más pesada por venir de uno con más.</summary>
    private static void AllSharp(DocumentViewModel doc, double scale)
    {
        Settled(() =>
        {
            var shown = doc.Pages.Where(p => p.IsRealized).ToList();
            if (shown.Count == 0) return "No hay ninguna página a la vista.";
            foreach (var page in shown)
            {
                double needed = page.WidthPt * 96 / 72 * doc.Zoom * scale;
                if (page.Image is not BitmapSource image) return $"La página {page.Number} no se dibujó.";
                if (page.IsRendering || Math.Abs(image.PixelWidth - needed) > 2) return $"La página {page.Number} tiene {image.PixelWidth} puntos de ancho, y al {scale * 100:0} % necesita {needed:0}.";
            }
            return null;
        });
    }

    private static void ThumbsSharp(DocumentViewModel doc, double scale) => Settled(() =>
        doc.Pages.Where(p => p.IsThumbRealized && !(p.Thumb is BitmapSource t && !p.IsThumbRendering && Math.Abs(Math.Max(t.PixelWidth, t.PixelHeight) - PageViewModel.ThumbBox * scale) <= 2))
            .Select(p => $"La miniatura {p.Number} no es de este monitor: mide {(p.Thumb as BitmapSource)?.PixelWidth}×{(p.Thumb as BitmapSource)?.PixelHeight}, hecha al {p.ThumbLook.Scale * 100:0} %{(p.IsThumbRendering ? " y dibujándose" : "")}; " +
                $"el documento está al {doc.DpiScale * 100:0} % y debía estar al {scale * 100:0} %.").FirstOrDefault());

    [Fact]
    public void ThePagesAreRedrawn_AndTheReadingPlaceStays() => WpfThread.Run(() =>
    {
        Prepare();
        string path = Path.Combine(_dir, "Dos monitores.pdf");
        SamplePdf.Write(path, 40);
        var w = new MainWindow { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, Width = 1000, Height = 640, AskBeforeClosing = _ => MessageBoxResult.No };
        var documents = (ObservableCollection<DocumentViewModel>)typeof(MainWindow).GetField("_documents", Any)!.GetValue(w)!;
        try
        {
            w.Show();
            WpfThread.Pump();
            WpfThread.Wait(w.OpenFileAsync(path));
            var doc = Assert.Single(documents);
            w.GoToPage(12);
            WpfThread.Pump();
            AllSharp(doc, 1);
            w.GoToPage(20); // la 12 queda guardada en memoria, dibujada para el primer monitor
            WpfThread.Pump();
            AllSharp(doc, 1);
            ThumbsSharp(doc, 1);
            int page = doc.CurrentPage;
            var place = w.CapturePlace(doc)!;

            foreach (double scale in new[] { 1.5, 1.25, 2, 1 })
            {
                MoveToMonitor(w, scale);
                AllSharp(doc, scale);
                ThumbsSharp(doc, scale);
                Assert.Equal(page, doc.CurrentPage);
                Assert.True(place.DistanceTo(w.CapturePlace(doc)!) * 800 <= 4, $"Al {scale * 100:0} % la lectura se corrió: estaba en {place} y quedó en {w.CapturePlace(doc)}.");
                w.GoToPage(12);
                WpfThread.Pump();
                AllSharp(doc, scale); // tampoco vuelve la que se había guardado
                w.GoToPage(20);
                WpfThread.Pump();
                AllSharp(doc, scale);
            }
        }
        finally
        {
            w.Close();
            WpfThread.Pump();
            foreach (var d in documents.ToList()) WpfThread.Wait(d.DisposeAsync().AsTask());
            documents.Clear();
        }
    });

    /// <summary>Las imágenes usan el mismo aviso que la ventana, y sube hasta ella: una con la escala anterior no puede cambiar la del documento.</summary>
    [Fact]
    public void AnImageWithTheOldScale_DoesNotChangeTheDocument() => WpfThread.Run(() =>
    {
        Prepare();
        string path = Path.Combine(_dir, "Una imagen.pdf");
        SamplePdf.Write(path, 2);
        var w = new MainWindow { ShowActivated = false, AskBeforeClosing = _ => MessageBoxResult.No };
        var documents = (ObservableCollection<DocumentViewModel>)typeof(MainWindow).GetField("_documents", Any)!.GetValue(w)!;
        try
        {
            w.Show();
            WpfThread.Pump();
            WpfThread.Wait(w.OpenFileAsync(path));
            var doc = Assert.Single(documents);
            MoveToMonitor(w, 1.5);
            Assert.Equal(1.5, doc.DpiScale);
            var image = new System.Windows.Controls.Image();
            var raised = (DpiChangedEventArgs)Activator.CreateInstance(typeof(DpiChangedEventArgs), Any, null, [new DpiScale(1, 1), new DpiScale(1, 1), System.Windows.Controls.Image.DpiChangedEvent, image], null)!;
            ((System.Windows.Controls.Panel)w.Content).Children.Add(image);
            image.RaiseEvent(raised);
            Assert.Equal(1.5, doc.DpiScale);
        }
        finally
        {
            w.Close();
            WpfThread.Pump();
            foreach (var d in documents.ToList()) WpfThread.Wait(d.DisposeAsync().AsTask());
            documents.Clear();
        }
    });

    [Fact]
    public void TheComparison_IsRedrawnOnBothSides() => WpfThread.Run(() =>
    {
        Prepare();
        string old = Path.Combine(_dir, "antes.pdf"), @new = Path.Combine(_dir, "despues.pdf");
        SamplePdf.Write(old, 4);
        SamplePdf.Write(@new, 4, p => [$"Página {p} de ejemplo", p == 2 ? "Esta si cambio." : "Esta pagina va sin tilde.", "El año nuevo y la canción."]);
        var w = new ComparisonWindow(old, @new) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, Width = 1000, Height = 640, ShowInTaskbar = false };
        w.Show();
        try
        {
            WpfThread.Wait(w.Work, 90);
            WpfThread.Pump();
            foreach (double scale in new[] { 1.5, 1 })
            {
                MoveToMonitor(w, scale);
                AllSharp(w.Sides.Old.Document!, scale);
                AllSharp(w.Sides.New.Document!, scale);
            }
        }
        finally
        {
            w.Close();
            WpfThread.PumpUntil(() => w.Sides.Old.Document is null && w.Sides.New.Document is null, "Los motores del comparador no se cerraron.");
        }
    });
}
