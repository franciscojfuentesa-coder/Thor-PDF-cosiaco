using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Comparison;
using ThorPdf.Core.Ipc;
using ThorPdf.Engine.Tests;
using Xunit;
using Xunit.Abstractions;

namespace ThorPdf.App.Tests;

/// <summary>El comparador en su ventana, con dos motores aislados de verdad.</summary>
[Collection("Preferencias")]
public sealed partial class ComparisonWindowTests(ITestOutputHelper output) : IDisposable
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

    private static void With(string old, string @new, Action<ComparisonWindow> test, bool wait = true, double minutes = 3) => WpfThread.Run(() =>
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
    }, minutes);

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
        Assert.Equal(0, w.List.SelectedIndex); // del último vuelve al primero
        w.Step(-1);
        Assert.Equal(5, w.List.SelectedIndex); // y al revés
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

    /// <summary>El documento de siempre y, aparte, una foto de sus hojas con esos renglones.</summary>
    private (string Digital, string Scan) Scanned(int pages, string[] lines, string layer = "", string stamp = "")
    {
        byte[] picture = Task.Run(async () =>
        {
            await using var engine = await RenderClient.StartAsync(probeDirectory: null, CancellationToken.None);
            await engine.OpenAsync(ScanPdf.Document(null, ScanPdf.Text(lines) + stamp), null, CancellationToken.None);
            return ScanPdf.Scan(await engine.RenderAsync(new RenderPageRequest(0, ScanPdf.Width, ScanPdf.Height, 0), CancellationToken.None));
        }).GetAwaiter().GetResult();
        string digital = Path.Combine(_dir, "contrato.pdf"), scan = Path.Combine(_dir, "contrato firmado.pdf");
        File.WriteAllBytes(digital, ScanPdf.Document(null, [.. Enumerable.Repeat(ScanPdf.Text(ScanPdf.Lines), pages)]));
        File.WriteAllBytes(scan, ScanPdf.Document(picture, [.. Enumerable.Repeat(ScanPdf.Picture + layer, pages)]));
        return (digital, scan);
    }

    /// <summary>El contrato y su copia escaneada: solo si se pide se reconoce el texto, y lo que cambió se encuentra. Los archivos no cambian.</summary>
    [Fact]
    public void AScannedContract_IsReadOnRequest_AndItsChangesAreFound()
    {
        string[] lines = [.. ScanPdf.Lines];
        lines[2] = lines[2].Replace("450000", "480000", StringComparison.Ordinal);
        lines[3] = lines[3].Replace("casa", "bodega", StringComparison.Ordinal);
        var (digital, scan) = Scanned(1, lines);
        byte[] before = File.ReadAllBytes(scan);
        With(digital, scan, w =>
        {
            Assert.Contains("nuevo: páginas 1.", w.Told.Notes, StringComparison.Ordinal);
            Assert.False(((CheckBox)w.FindName("IgnoreDoubtful")).IsEnabled);
            Click(w, "RecognizeButton");
            foreach (var entry in w.Entries) output.WriteLine(entry.AccessibleName);
            var sure = w.Entries.Where(e => !e.Change.Doubtful).Select(e => e.Text).ToList();
            Assert.Contains("«450000» → «480000»", sure);
            Assert.Contains("«casa» → «bodega»", sure);
            Assert.InRange(sure.Count, 2, 3);
            Assert.StartsWith("El resultado es aproximado", w.Told.Notes, StringComparison.Ordinal);
            Assert.Contains(w.Sides.New.Document!.Pages[0].Marks, m => m.H > 0); // marcado sobre la foto
            Assert.False(((Button)w.FindName("RecognizeButton")).IsEnabled);
            SaveProblemDialogTests.Picture(w, "comparador-escaneado");
        });
        Assert.Equal(before, File.ReadAllBytes(scan));
    }

    [Fact]
    public void CancellingTheRecognition_KeepsTheList_AndItCanBeAskedAgain()
    {
        var (digital, scan) = Scanned(4, ScanPdf.Lines);
        With(digital, scan, w =>
        {
            var before = w.Result;
            ((Button)w.FindName("RecognizeButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            ((Button)w.FindName("CancelButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            WpfThread.Wait(w.Work, 60);
            Settle();
            Assert.Same(before, w.Result);
            Assert.StartsWith("Se canceló el reconocimiento.", w.Told.Notes, StringComparison.Ordinal);
            Click(w, "RecognizeButton");
            Assert.NotSame(before, w.Result);
            Assert.Equal(4, w.Result!.New.RecognizedPages);
            Assert.All(w.Entries, e => Assert.True(e.Change.Doubtful, e.AccessibleName));
        });
    }

    /// <summary>Un contrato y su foto, con lo que dejó un OCR malo: una cifra cambió de verdad y varias palabras solo se leyeron mal.</summary>
    private (string Digital, string Scan) BadlyRead(int pages, string stamp = "")
    {
        string[] shown = [.. ScanPdf.Lines], read = [.. ScanPdf.Lines];
        shown[2] = shown[2].Replace("450000", "480000", StringComparison.Ordinal);
        read[2] = read[2].Replace("450000", "4S0OOO", StringComparison.Ordinal);
        read[1] = read[1].Replace("arrendataria", "arrendatana", StringComparison.Ordinal);
        read[4] = read[4].Replace("dos", "clos", StringComparison.Ordinal);
        return Scanned(pages, shown, ScanPdf.Layer(read), stamp);
    }

    /// <summary>Lo que el OCR leyó mal y se ve igual no se cuenta, se dice cuánto fue, y la lista tal como se leyó sigue a un clic.</summary>
    [Fact]
    public void ABadReading_IsCheckedOnThePage_AndNothingIsHidden()
    {
        // Ninguno de los dos archivos tiene imágenes, salvo la foto; en ella hay un timbre que el original no tiene.
        var (digital, scan) = BadlyRead(1, "2 w 360 180 150 60 re S 366 186 138 48 re S 380 200 m 490 200 l 380 212 m 480 212 l 380 224 m 490 224 l S\n");
        With(digital, scan, w =>
        {
            foreach (var entry in w.Entries) output.WriteLine(entry.AccessibleName);
            var only = Assert.Single(w.Entries);
            Assert.Contains("450000", only.Text, StringComparison.Ordinal);
            Assert.False(only.Change.Doubtful);
            Assert.Contains("el OCR leyó otra cosa, pero las dos páginas se ven iguales", w.Told.Notes, StringComparison.Ordinal);
            Assert.StartsWith("El resultado es aproximado", w.Told.Notes, StringComparison.Ordinal);
            Assert.Contains(w.Sides.New.Document!.Pages[0].Marks, m => m.H > 0);
            SaveProblemDialogTests.Picture(w, "comparador-comprobado");

            Click(w, "CheckReading");
            Assert.True(w.Entries.Count >= 3, "La lista tal como se leyó tiene que mostrar todo.");
            Assert.DoesNotContain("se ven iguales", w.Told.Notes, StringComparison.Ordinal);
            Click(w, "PicturesButton"); // las imágenes sirven para las dos listas
            Assert.NotNull(w.Result!.Figures);
            Click(w, "CheckReading");
            Assert.Single(w.Entries, e => !e.Change.IsFigure);
            Assert.Contains(w.Entries, e => e.Change.Kind == ChangeKind.FigureAdded); // el timbre
            Assert.Contains("se buscaron en la foto", w.Told.Notes, StringComparison.Ordinal);
        });
    }

    /// <summary>Cancelar mientras se miran las páginas deja la lista de lo leído, y lo dice.</summary>
    [Fact]
    public void CancellingTheLook_KeepsWhatWasRead()
    {
        var (digital, scan) = BadlyRead(12);
        With(digital, scan, w =>
        {
            WpfThread.PumpUntil(() => ((TextBlock)w.FindName("WorkText")).Text.StartsWith("Mirando las dos páginas", StringComparison.Ordinal), "No empezó a mirar.");
            ((Button)w.FindName("CancelButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            WpfThread.Wait(w.Work, 60);
            Settle();
            Assert.StartsWith("Se canceló antes de mirar todas las páginas", w.Told.Notes, StringComparison.Ordinal);
            Assert.NotEmpty(w.Entries);
            Assert.Null(w.Result!.Checks);
            Assert.False(((CheckBox)w.FindName("CheckReading")).IsEnabled);
        }, wait: false);
    }

    private static void Click(ComparisonWindow w, string name)
    {
        var button = (System.Windows.Controls.Primitives.ButtonBase)w.FindName(name);
        Assert.True(button.IsEnabled, $"«{name}» está apagado: {button.ToolTip}");
        if (button is CheckBox box) box.IsChecked = box.IsChecked != true;
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        WpfThread.Wait(w.Work, 90);
        Settle();
    }

    private static bool Enabled(ComparisonWindow w, string name) => ((UIElement)w.FindName(name)).IsEnabled;

    /// <summary>Con otra fecha arriba y otro total abajo en todas las páginas, y una frase distinta.</summary>
    private (string Old, string New) Dated(int pages = 8)
    {
        string[] Page(int p, int year, bool changed) =>
            [$"Contrato {year}", .. Enumerable.Range(1, 26).Select(i => changed && p == 5 && i == 9 ? "=1+1 frase nueva en su lugar" : $"clausula {p * 100 + i} del texto {p * 613 + i * 17} que sigue igual")];
        return (Sample("antes.pdf", pages, p => Page(p, 2026, false)), Sample("despues.pdf", pages, p => Page(p, 2027, true)));
    }

    [Fact]
    public void IgnoringHeaders_LeavesTheRest_AndSaysHowMany()
    {
        var (old, @new) = Dated();
        With(old, @new, w =>
        {
            Assert.Equal(2, w.Entries.Count);
            w.Step(1);
            var chosen = w.Selected!.Change;
            Click(w, "IgnoreRunning");
            Assert.Same(chosen, Assert.Single(w.Entries).Change);
            Assert.Same(chosen, w.Selected!.Change); // sigue en el que se miraba
            Assert.Contains("Se ignoró 1 cambio en encabezados o pies.", w.Told.Summary, StringComparison.Ordinal);
            Assert.All(w.Sides.New.Document!.Pages, p => Assert.True(p.Index == 4 || p.Marks.Count == 0, $"Quedó una marca en la página {p.Number}."));
            Click(w, "IgnoreRunning");
            Assert.Equal(2, w.Entries.Count);
            Assert.DoesNotContain("ignor", w.Told.Summary, StringComparison.Ordinal);
            Assert.False(Enabled(w, "PicturesButton")); // no tienen
            Assert.Equal("Ninguno de los dos documentos tiene imágenes.", ((Button)w.FindName("PicturesButton")).ToolTip);
        });
    }

    [Fact]
    public void ComparingThePictures_AddsThemToTheList_AndMarksThem() => With(Pair("figuras-base"), Pair("figuras-cambiadas"), w =>
    {
        Assert.Empty(w.Entries);
        Assert.Equal("No hay diferencias en el texto que se pudo comparar.", w.Told.Summary);
        var clock = Stopwatch.StartNew();
        Click(w, "PicturesButton");
        DocumentNoticesTests.Report($"Comparar 16 imágenes: {clock.ElapsedMilliseconds} ms");
        Assert.Equal(7, w.Entries.Count);
        Assert.Equal("7 cambios: 7 imágenes cambiadas", w.Told.Summary);
        Assert.Contains("Una imagen se ve igual, pero no lo es punto por punto", w.Told.Notes, StringComparison.Ordinal);
        for (int i = 0; i < 7; i++)
        {
            // Solo tienen marcas las páginas a la vista: se recorre como lo haría una persona.
            var entry = w.Selected!;
            Assert.Equal(i + 1, entry.Number);
            Settle();
            Assert.Contains(w.Sides.Old.Document!.Pages[entry.OldPage].Marks, m => m.H > 0);
            Assert.Contains(w.Sides.New.Document!.Pages[entry.NewPage].Marks, m => m.H > 0);
            if (i == 1) SaveProblemDialogTests.Picture(w, "comparador-imagenes");
            w.Step(1);
        }
        Assert.False(Enabled(w, "PicturesButton"));
        Assert.False(Enabled(w, "IgnoreRunning"));
        Assert.True(Enabled(w, "ReportButton"));
    });

    [Fact]
    public void ACopy_HasTheSameTextAndPictures() => With(Pair("figuras-iguales-1"), Pair("figuras-iguales-1"), w =>
    {
        Click(w, "PicturesButton");
        Assert.Empty(w.Entries);
        // Tiene páginas sin texto: lo que se pudo comparar es igual, y no se dice más que eso.
        Assert.Equal("No se ven diferencias en el texto ni en las imágenes que se pudieron comparar.", w.Told.Summary);
    });

    [Fact]
    public void CancellingThePictures_KeepsTheRest() => With(Pair("figuras-base"), Pair("figuras-iguales-2"), w =>
    {
        ((Button)w.FindName("PicturesButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        WpfThread.PumpUntil(() => ((ProgressBar)w.FindName("Progress")).Value >= 1, "No empezó a mirar.");
        ((Button)w.FindName("CancelButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        WpfThread.Wait(w.Work, 60);
        Assert.StartsWith("Se canceló la comparación de imágenes.", w.Told.Notes, StringComparison.Ordinal);
        Assert.NotNull(w.Result);
        Click(w, "PicturesButton"); // y se puede pedir otra vez
        Assert.NotNull(w.Result!.Figures);
    });

    /// <summary>El informe lleva lo mismo que se ve, y un texto que empieza con «=» sigue siendo texto.</summary>
    [Fact]
    public void TheReport_HasTheSameChanges_AndRunsNothing()
    {
        var (old, @new) = Dated();
        string target = Path.Combine(_dir, "informe.xlsx"), said = "";
        With(old, @new, w =>
        {
            w.AskFile = name => { Assert.Equal("Cambios en despues.xlsx", name); return target; };
            w.Informed = what => said = what;
            Click(w, "ReportButton");
            Assert.StartsWith("Informe guardado: ", said, StringComparison.Ordinal);
            string sheet = Sheet(target);
            foreach (string text in new[] { "Documento anterior: antes.pdf", "Documento nuevo: despues.pdf", "2 cambios: ", "Contrato 2026", "Contrato 2027", "=1+1 frase nueva", ">1-8<" }) Assert.Contains(text, sheet, StringComparison.Ordinal);
            Assert.DoesNotContain("<f>", sheet, StringComparison.Ordinal);
            Assert.DoesNotContain(_dir, sheet, StringComparison.OrdinalIgnoreCase); // la carpeta no va

            Click(w, "IgnoreRunning");
            Click(w, "ReportButton");
            sheet = Sheet(target);
            Assert.Contains("Se ignoró 1 cambio en encabezados o pies.", sheet, StringComparison.Ordinal);
            Assert.DoesNotContain("Contrato 2027", sheet, StringComparison.Ordinal);

            // En PDF lleva lo mismo, y el texto se puede buscar.
            string excel = target;
            target = Path.Combine(_dir, "informe.pdf");
            Click(w, "ReportButton");
            string page = CommentPanelTests.TextOf(target);
            foreach (string text in new[] { "Documento anterior: antes.pdf", "Se ignoró 1 cambio en encabezados o pies.", "=1+1 frase nueva", "Comparación de documentos · 1 de 1" }) Assert.Contains(text, page, StringComparison.Ordinal);
            Assert.DoesNotContain("Contrato 2027", page, StringComparison.Ordinal);
            target = excel;

            using var busy = File.Open(target, FileMode.Open, FileAccess.Read, FileShare.None); // como si estuviera abierto en Excel
            Click(w, "ReportButton");
            Assert.StartsWith("No se guardó el informe: ", said, StringComparison.Ordinal);
        });

        static string Sheet(string path)
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(path);
            using var reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            return reader.ReadToEnd();
        }
    }

    /// <summary>Mirar qué cambió está permitido siempre; llevarse el texto en un archivo, solo si el autor de los dos lo permite.</summary>
    [Fact]
    public void ARestrictedDocument_CanBeCompared_ButNotTakenInAReport()
    {
        string locked = Path.Combine(_dir, "restringido.pdf");
        WpfThread.Run(() =>
        {
            var client = WpfThread.Wait(ThorPdf.App.Engine.RenderClient.StartAsync(probeDirectory: null, CancellationToken.None));
            WpfThread.Wait(client.OpenAsync(File.ReadAllBytes(Pair("figuras-base")), null, CancellationToken.None));
            File.WriteAllBytes(locked, WpfThread.Wait(client.ProtectAsync(new ThorPdf.Core.Ipc.ProtectRequest("", "permisos", true, false, true, true, true, true), CancellationToken.None)));
            WpfThread.Wait(client.DisposeAsync().AsTask());
        });
        With(locked, Pair("figuras-cambiadas"), w =>
        {
            Click(w, "PicturesButton");
            Assert.Equal(7, w.Entries.Count);
            Assert.False(Enabled(w, "ReportButton"));
            Assert.Contains("no permite copiar", (string)((Button)w.FindName("ReportButton")).ToolTip, StringComparison.Ordinal);
            w.AskFile = _ => throw new InvalidOperationException("No debía preguntar dónde guardar.");
            ((Button)w.FindName("ReportButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            WpfThread.Wait(w.Work);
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
