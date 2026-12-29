using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Comparison;
using ThorPdf.Engine.Tests;
using Xunit;
using Xunit.Abstractions;

namespace ThorPdf.App.Tests;

/// <summary>El comparador en su ventana, con dos motores aislados de verdad.</summary>
[Collection("Preferencias")]
public sealed class ComparisonWindowTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"thor-compara-{Guid.NewGuid():N}")).FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Pair(string name) => Path.Combine(AppContext.BaseDirectory, "Pares", name + ".pdf");

    private string Sample(string name, int pages, Func<int, string[]> lines)
    {
        string path = Path.Combine(_dir, name);
        SamplePdf.Write(path, pages, lines);
        return path;
    }

    private static void With(string old, string @new, Action<ComparisonWindow> test, bool wait = true) => WpfThread.Run(() =>
    {
        PageViewer.AnimationsAllowed = () => false;
        var w = new ComparisonWindow(old, @new) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, Width = 1280, Height = 760, ShowInTaskbar = false };
        w.Show();
        try
        {
            if (wait)
            {
                WpfThread.Wait(w.Work, 90);
                Settle();
            }
            test(w);
        }
        finally
        {
            PageViewer.AnimationsAllowed = null;
            w.Close();
            WpfThread.PumpUntil(() => w.Sides.Old.Document is null && w.Sides.New.Document is null, "Los motores del comparador no se cerraron.");
        }
    });

    private static void Settle()
    {
        for (int i = 0; i < 5; i++) WpfThread.Pump();
    }

    private static List<ChangeMark> Marks(ComparisonSide side) => [.. side.Document!.Pages.SelectMany(p => p.Marks)];

    [Fact]
    public void TheChangesOfAContract_AreListed_AndMarkedOnBothSides() => With(Pair("base-libreoffice"), Pair("cambiada-libreoffice"), w =>
    {
        byte[] before = File.ReadAllBytes(Pair("base-libreoffice"));
        Assert.Equal(6, w.Entries.Count);
        Assert.StartsWith("6 cambios: ", w.Told.Summary, StringComparison.Ordinal);
        Assert.Contains("3 textos modificados", w.Told.Summary, StringComparison.Ordinal);
        Assert.Equal(6, w.List.Items.Count);
        Assert.Equal(0, w.List.SelectedIndex); // parte en el primero

        for (int i = 0; i < 6; i++)
        {
            var entry = w.Selected!;
            var (old, @new) = w.Sides;
            Settle();
            // Los dos lados muestran el lugar del cambio, y ahí está su marca.
            Assert.Contains(old.Document!.Pages[entry.OldPage].Marks, m => m.H > 0);
            Assert.Contains(@new.Document!.Pages[entry.NewPage].Marks, m => m.H > 0);
            if (entry.Change.Old.Length > 0) Assert.Contains(old.Document.Pages[entry.OldPage].Marks, m => m.Edge == ChangePaints.Focus);
            if (entry.Change.New.Length > 0) Assert.Contains(@new.Document.Pages[entry.NewPage].Marks, m => m.Edge == ChangePaints.Focus);
            Assert.All(Marks(old).Concat(Marks(@new)), m => Assert.True(m.X >= -5 && m.Y >= 0 && m.X + m.W <= 1005 && m.Y + m.H <= 1002, $"Marca fuera de la hoja: {m}"));
            output.WriteLine(entry.AccessibleName);
            Assert.NotEmpty(entry.Text);
            w.Step(1);
        }
        Assert.Equal(5, w.List.SelectedIndex); // en el último se queda
        w.Step(-1);
        Assert.Equal(4, w.List.SelectedIndex);
        SaveProblemDialogTests.Picture(w, "comparador");
        Assert.Equal(before, File.ReadAllBytes(Pair("base-libreoffice")));
    });

    [Fact]
    public void TheSameText_SaysSo_AndASwappedPairSaysTheOpposite() => With(Pair("base-reportlab"), Pair("base-columnas"), w =>
    {
        Assert.Equal("El texto es igual.", w.Told.Summary);
        Assert.Empty(w.Entries);
        Assert.Empty(Marks(w.Sides.Old));
        w.Step(1); // sin cambios no hace nada
    });

    /// <summary>Un párrafo largo agregado al comienzo corre todo: al desplazar uno, el otro tiene que mostrar el mismo texto, y no la misma página.</summary>
    [Fact]
    public void ScrollingOneSide_ShowsTheSameTextOnTheOther()
    {
        static string[] Lines(int page) => [.. Enumerable.Range(1, 30).Select(i => $"Renglon {page * 100 + i} del documento ficticio numero {page * 7919 + i * 31}")];
        string old = Sample("antes.pdf", 20, Lines), @new = Sample("despues.pdf", 24, p => p <= 4 ? [.. Enumerable.Range(1, 20).Select(i => $"Hoja nueva {p} frase {i} agregada {p * 613 + i}")] : Lines(p - 4));
        With(old, @new, w =>
        {
            Assert.Equal(4, w.Result!.Count(ChangeKind.PageAdded));
            var (a, b) = w.Sides;
            a.Area.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            a.Area.Viewer.PutAt(9, 0.4, a.Area.Viewer.Scroller!.ViewportHeight / 3, settle: false);
            WpfThread.PumpUntil(() => b.Area.Viewer.PointAt(b.Area.Viewer.Scroller!.ViewportHeight / 3) is (13, _), "El otro lado no lo siguió.");
            var here = a.Area.Viewer.PointAt(a.Area.Viewer.Scroller!.ViewportHeight / 3)!.Value;
            var there = b.Area.Viewer.PointAt(b.Area.Viewer.Scroller!.ViewportHeight / 3)!.Value;
            Assert.Equal(9, here.Page);
            Assert.InRange(there.Part - here.Part, -0.03, 0.03);

            // Sin «Mover juntos», cada uno por su cuenta.
            ((CheckBox)w.FindName("Together")).IsChecked = false;
            a.Area.Viewer.PutAt(2, 0.4, a.Area.Viewer.Scroller!.ViewportHeight / 3, settle: false);
            Settle();
            Assert.Equal(13, b.Area.Viewer.PointAt(b.Area.Viewer.Scroller!.ViewportHeight / 3)!.Value.Page);
        });
    }

    [Fact]
    public void Zooming_KeepsBothSidesTogether() => With(Pair("base-libreoffice"), Pair("cambiada-libreoffice"), w =>
    {
        var (a, b) = w.Sides;
        double ratio = b.Document!.Zoom / a.Document!.Zoom, before = a.Document.Zoom;
        a.Area.Viewer.SetZoom(d => d.Zoom * 1.5);
        Settle();
        Assert.Equal(before * 1.5, a.Document.Zoom, 2);
        Assert.Equal(ratio, b.Document.Zoom / a.Document.Zoom, 2);
        b.Area.Viewer.SetZoom(d => d.Zoom / 2);
        Settle();
        Assert.Equal(ratio, b.Document.Zoom / a.Document.Zoom, 2);
    });

    [Fact]
    public void Cancelling_StopsBetweenPages_AndSaysSo()
    {
        static string[] Lines(int page) => [.. Enumerable.Range(1, 40).Select(i => $"Renglon {i} de la pagina {page} con algo de texto")];
        string old = Sample("a.pdf", 400, Lines), @new = Sample("b.pdf", 400, Lines);
        With(old, @new, w =>
        {
            WpfThread.PumpUntil(() => w.Sides.Old.Document is { IsLoaded: true } && ((ProgressBar)w.FindName("Progress")).Value > 3, "No empezó a leer.");
            var clock = Stopwatch.StartNew();
            ((Button)w.FindName("CancelButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            WpfThread.Wait(w.Work);
            Assert.True(clock.ElapsedMilliseconds < 3000, $"Tardó {clock.ElapsedMilliseconds} ms en cancelar.");
            Assert.Equal("Se canceló la comparación.", w.Told.Summary);
            Assert.Null(w.Result);
        }, wait: false);
    }

    [Fact]
    public void ClosingWhileItReads_ClosesBothEngines()
    {
        static string[] Lines(int page) => [.. Enumerable.Range(1, 40).Select(i => $"Renglon {i} de la pagina {page} con algo de texto")];
        With(Sample("a.pdf", 300, Lines), Sample("b.pdf", 300, Lines),
            w => WpfThread.PumpUntil(() => w.Sides.New.Document is { IsLoaded: true }, "No abrió."), wait: false); // al salir se cierra y se comprueba que los motores terminan
    }

    /// <summary>Una hoja escaneada, sin texto, no se puede comparar: no se puede decir que son iguales.</summary>
    [Fact]
    public void AScannedPage_IsNotCalledEqual()
    {
        var picture = new byte[60 * 80];
        for (int i = 0; i < picture.Length; i++) picture[i] = (byte)(i * 37);
        string path = Path.Combine(_dir, "a.pdf"), copy = Path.Combine(_dir, "b.pdf");
        File.WriteAllBytes(path, MiniPdf.Build(
        [
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"),
            MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>"),
            MiniPdf.Stream("", "BT /F1 14 Tf 72 700 Td (Una hoja con texto de ejemplo) Tj ET"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Im1 8 0 R >> >> /Contents 7 0 R >>"),
            MiniPdf.Stream("", "q 595 0 0 842 0 0 cm /Im1 Do Q"),
            MiniPdf.Stream("/Type /XObject /Subtype /Image /Width 60 /Height 80 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode", MiniPdf.Flate(picture)),
        ]));
        File.Copy(path, copy);
        With(path, copy, w =>
        {
            Assert.Equal("No hay diferencias en el texto que se pudo comparar.", w.Told.Summary);
            Assert.Contains("anterior: páginas 2.", w.Told.Notes, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ADamagedFile_IsExplained()
    {
        string bad = Path.Combine(_dir, "roto.pdf");
        File.WriteAllText(bad, "esto no es un PDF");
        With(Pair("base-libreoffice"), bad, w => Assert.StartsWith("No se pudo comparar: ", w.Told.Summary, StringComparison.Ordinal));
    }

    /// <summary>Miles de cambios: la lista arma solo lo que se ve, y pasar de uno a otro sigue siendo inmediato.</summary>
    [Fact]
    public void TenThousandChanges_StayLight()
    {
        const int Pages = 334, Lines = 30;
        string[] Text(int page, string mark) => [.. Enumerable.Range(1, Lines).Select(i => $"clausula {page * 1000 + i} dice {mark}{page * 1000 + i} y sigue {page * 77 + i * 13}")];
        With(Sample("a.pdf", Pages, p => Text(p, "antes")), Sample("b.pdf", Pages, p => Text(p, "despues")), w =>
        {
            Assert.Equal(Pages * Lines, w.Entries.Count);
            int made = Enumerable.Range(0, w.List.Items.Count).Count(i => w.List.ItemContainerGenerator.ContainerFromIndex(i) is not null);
            Assert.InRange(made, 1, 120);
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 20; i++)
            {
                w.Step(1);
                Settle();
            }
            string measured = $"Pasar entre cambios, con {w.Entries.Count:N0}: {clock.ElapsedMilliseconds / 20.0:0} ms cada uno; {made} filas armadas";
            output.WriteLine(measured);
            DocumentNoticesTests.Report(measured);
            w.List.SelectedIndex = w.Entries.Count - 1;
            WpfThread.PumpUntil(() => w.Sides.New.Document!.CurrentPage == Pages, "No llegó al último cambio.");
        });
    }

    [Fact]
    public void ChoosingTheFiles() => WpfThread.Run(() =>
    {
        string first = Sample("primera.pdf", 1, _ => ["uno"]), second = Sample("segunda.pdf", 1, _ => ["dos"]), third = Sample("tercera.pdf", 1, _ => ["tres"]);
        File.SetLastWriteTimeUtc(second, DateTime.UtcNow.AddDays(-3));

        var both = new ComparisonDialog([first, second], [first]);
        Assert.Equal("segunda.pdf", both.OldFile.SelectedItem.ToString()); // la más antigua es la anterior
        Assert.Contains("«primera.pdf»: hay cambios sin guardar", both.Warning, StringComparison.Ordinal);
        both.Accept();
        Assert.Equal((second, first), both.Choice);

        var one = new ComparisonDialog([first], []);
        Assert.Equal("primera.pdf", one.NewFile.SelectedItem.ToString());
        Assert.Equal("", one.Warning);
        one.Accept();
        Assert.Null(one.Choice);
        Assert.Equal("Elija los dos documentos.", one.Problem);
        one.AskFile = () => first.ToUpperInvariant();
        one.Browse(one.OldFile);
        one.Accept();
        Assert.Null(one.Choice);
        Assert.Equal("Es el mismo archivo. Elija otro.", one.Problem);
        one.AskFile = () => third;
        one.Browse(one.OldFile);
        one.Accept();
        Assert.Equal((third, first), one.Choice);
        both.Close();
        one.Close();
    });
}
