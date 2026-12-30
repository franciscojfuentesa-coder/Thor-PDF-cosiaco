using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ThorPdf.App.Engine;
using ThorPdf.Core.Comparison;
using ThorPdf.Core.Ipc;
using ThorPdf.Engine.Tests;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>Moverse por los dos documentos: juntos, por número de página, hasta un cambio y de cerca.</summary>
public sealed partial class ComparisonWindowTests
{
    private static readonly string[] Filters = ["CheckReading", "IgnoreRunning", "IgnoreDoubtful"];

    /// <summary>Lo que ve la persona a la altura en que lee, desde 0 y con decimales: 4,5 es la mitad de la página 5.</summary>
    private static double Eye(ComparisonSide side) =>
        side.Area.Viewer.PointAt(side.Area.Viewer.Scroller!.ViewportHeight / 3) is { } at ? at.Page + at.Part : double.NaN;

    /// <summary>Mueve uno de los dos como si la persona hubiera usado ahí el ratón.</summary>
    private static void MoveTo(ComparisonSide side, int page, double part)
    {
        side.Area.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        side.Area.Viewer.PutAt(page, part, side.Area.Viewer.Scroller!.ViewportHeight / 3, settle: true);
    }

    private static void Set(ComparisonWindow w, string box, bool on)
    {
        var check = (CheckBox)w.FindName(box);
        if (check.IsEnabled && check.IsChecked != on) Click(w, box);
    }

    private static void Choose(ComparisonWindow w, TogetherMode mode)
    {
        ((ComboBox)w.FindName("ModeBox")).SelectedIndex = mode == TogetherMode.ByContent ? 1 : 0;
        Settle();
        Assert.Equal(mode, w.Mode);
    }

    /// <summary>Lleva uno a varias páginas, hacia adelante y hacia atrás, y espera que el otro muestre lo mismo.</summary>
    private static void FollowsBothWays(ComparisonWindow w, string how, int[] pages, double tolerance = 0.04)
    {
        foreach (var (leader, follower) in new[] { (w.Sides.Old, w.Sides.New), (w.Sides.New, w.Sides.Old) })
        {
            foreach (int page in pages)
            {
                MoveTo(leader, page, 0.45);
                Settle();
                string where = $"{how}; página {page + 1}, desde el {(leader == w.Sides.Old ? "anterior" : "nuevo")}";
                Assert.InRange(Eye(leader), page + 0.4, page + 0.5);
                try { WpfThread.PumpUntil(() => Math.Abs(Eye(follower) - Eye(leader)) <= tolerance, "", 5); }
                catch (TimeoutException) { Assert.Fail($"{where}: uno está en {Eye(leader) + 1:0.00} y el otro en {Eye(follower) + 1:0.00}."); }
            }
        }
    }

    private const int LongScan = 60;

    /// <summary>Un documento largo y su escaneado con el OCR lleno de errores y de basura. Lo único que cambió de verdad es una cifra, en la mitad.</summary>
    private (string Digital, string Scan) ReadBadly()
    {
        static string[] Lines(int page, bool now) => [now ? "Informe ficticio del 2027" : "Informe ficticio del 2026",
            .. Enumerable.Range(1, 14).Select(i => $"parrafo{page * 100 + i} trata del asunto{page * 613 + i * 7} y vale {(now && page == 30 && i == 7 ? 185000 : 125000)} pesos")];
        byte[] digital = ScanPdf.Document(null, [.. Enumerable.Range(1, LongScan).Select(p => ScanPdf.Text(Lines(p, false)))]);
        byte[][] photos = Task.Run(async () =>
        {
            await using var engine = await RenderClient.StartAsync(probeDirectory: null, CancellationToken.None);
            await engine.OpenAsync(ScanPdf.Document(null, [.. Enumerable.Range(1, LongScan).Select(p => ScanPdf.Text(Lines(p, true)))]), null, CancellationToken.None);
            var all = new byte[LongScan][];
            for (int i = 0; i < LongScan; i++) all[i] = ScanPdf.Scan(await engine.RenderAsync(new RenderPageRequest(i, ScanPdf.Width, ScanPdf.Height, 0), CancellationToken.None));
            return all;
        }).GetAwaiter().GetResult();
        // En cada hoja, dos palabras mal leídas y dos renglones con basura donde no hay nada: así el texto que se leyó tiene muchas más palabras que el que queda después de mirar la foto.
        string Layer(int i)
        {
            string[] lines = Lines(i + 1, true);
            lines[3] = lines[3].Replace("asunto", "asunlo", StringComparison.Ordinal);
            lines[9] = lines[9].Replace("trata", "trala", StringComparison.Ordinal);
            return ScanPdf.Layer(lines) + "BT 3 Tr /F1 10 Tf 72 160 Td (~~ ;. vv ,, ii ~~ .:. xx) Tj ET\nBT 3 Tr /F1 10 Tf 72 120 Td (;; rn ~ .. ll ,;) Tj ET\n";
        }
        string old = Path.Combine(_dir, "informe.pdf"), scan = Path.Combine(_dir, "informe escaneado.pdf");
        File.WriteAllBytes(old, digital);
        File.WriteAllBytes(scan, ScanPdf.Scans(photos, Layer));
        return (old, scan);
    }

    /// <summary>
    /// Con un escaneado largo, el segundo documento quedaba decenas de páginas atrás, y según qué opciones estuvieran marcadas. Se prueban todas las combinaciones, las dos maneras de moverse,
    /// los dos sentidos y otro zoom.
    /// </summary>
    [Fact]
    public void ALongScan_StaysTogether_WithEveryOption()
    {
        var (digital, scan) = ReadBadly();
        With(digital, scan, w =>
        {
            Assert.Equal(TogetherMode.ByPage, w.Mode); // las hojas son las mismas
            // Es el caso de la falla: el texto del resultado ya no tiene las palabras que se leyeron primero.
            Assert.True(w.Sides.New.Text!.Words.Count > w.Result!.New.Words.Count + LongScan, $"{w.Sides.New.Text.Words.Count} leídas, {w.Result.New.Words.Count} en el resultado");
            Assert.Contains(w.Entries, e => e.Text.Contains("185000", StringComparison.Ordinal));
            SaveProblemDialogTests.Picture(w, "comparador-largo");
            int tried = 0;
            foreach (bool pictures in new[] { false, true })
            {
                if (pictures && Enabled(w, "PicturesButton")) Click(w, "PicturesButton");
                for (int options = 0; options < 1 << Filters.Length; options++)
                {
                    for (int i = 0; i < Filters.Length; i++) Set(w, Filters[i], (options >> i & 1) != 0);
                    foreach (var mode in Enum.GetValues<TogetherMode>())
                    {
                        Choose(w, mode);
                        FollowsBothWays(w, $"imágenes {pictures}, opciones {Convert.ToString(options, 2)}, {mode}", options % 2 == 0 ? [49, 11, 58, 0] : [30, 52, 5]);
                        tried++;
                    }
                }
            }
            Assert.Equal(32, tried);
            foreach (double by in new[] { 1.8, 0.4 })
            {
                w.Sides.New.Area.Viewer.SetZoom(d => d.Zoom * by);
                Settle();
                FollowsBothWays(w, $"zoom × {by}", [40, 7]);
            }
        }, minutes: 6);
    }

    /// <summary>Al cambiar una opción la vista se queda donde estaba; antes volvía al primer cambio de la lista.</summary>
    [Fact]
    public void ChangingAnOption_DoesNotMoveThePages()
    {
        var (old, @new) = Dated(20);
        With(old, @new, w =>
        {
            MoveTo(w.Sides.Old, 14, 0.5);
            Settle();
            double here = Eye(w.Sides.Old);
            foreach (string option in new[] { "IgnoreRunning", "IgnoreRunning", "PicturesButton" })
            {
                if (!Enabled(w, option)) continue;
                Click(w, option);
                Assert.Equal(here, Eye(w.Sides.Old), 1);
                Assert.Equal(here, Eye(w.Sides.New), 1);
            }
        });
    }

    /// <summary>Hojas de otros tamaños: la misma página, a la misma altura, en los dos sentidos y con cualquier zoom.</summary>
    [Fact]
    public void PagesOfOtherSizes_StayTogether()
    {
        static string[] Lines(int page) => [.. Enumerable.Range(1, 15).Select(i => $"linea{page * 100 + i} del anexo ficticio{page * 613 + i * 7}")];
        string old = Path.Combine(_dir, "mezclado.pdf"), @new = Sample("parejo.pdf", 120, Lines);
        SamplePdf.Write(old, 120, Lines, mixedSizes: true);
        With(old, @new, w =>
        {
            Choose(w, TogetherMode.ByPage);
            foreach (double by in new[] { 1, 2, 0.35 })
            {
                w.Sides.Old.Area.Viewer.SetZoom(d => d.Zoom * by);
                Settle();
                FollowsBothWays(w, $"tamaños distintos, zoom × {by}", [100, 43, 80, 3]);
            }
            Choose(w, TogetherMode.ByContent);
            MoveTo(w.Sides.Old, 70, 0.4);
            WpfThread.PumpUntil(() => (int)Eye(w.Sides.New) == 70, "Por contenido no quedó en la misma hoja.");
        });
    }

    /// <summary>La página que se ve, ir a otra escribiéndola y los botones; con «Mover juntos» van las dos, y sin él cada una.</summary>
    [Fact]
    public void ThePageBox_ShowsAndGoes()
    {
        static string[] Lines(int page) => [.. Enumerable.Range(1, 24).Select(i => $"linea{page * 100 + i} del texto ficticio{page * 613 + i * 7}")];
        With(Sample("a.pdf", 90, Lines), Sample("b.pdf", 90, Lines), w =>
        {
            var (a, b) = w.Sides;
            Assert.Equal(("1", "de 90"), (a.Pages.Number.Text, a.Pages.Total));
            Assert.False(a.Pages.Previous.IsEnabled);
            Go(a, "57");
            Shows(57, 57);
            Press(b.Pages.Next);
            Shows(58, 58);
            Press(b.Pages.Previous);
            Press(b.Pages.Previous);
            Shows(56, 56);

            ((CheckBox)w.FindName("Together")).IsChecked = false;
            Go(b, "12");
            Shows(56, 12);
            Press(a.Pages.Next);
            Shows(57, 12);
            MoveTo(b, 30, 0.4); // al desplazarse, el número va solo
            Shows(57, 31);

            Go(a, "9999"); // lo más cerca que se puede
            Shows(90, 31);
            Assert.False(a.Pages.Next.IsEnabled);
            Go(a, "hola");
            Shows(90, 31);

            void Shows(int old, int @new) => WpfThread.PumpUntil(() => (a.Pages.Number.Text, b.Pages.Number.Text) == ($"{old}", $"{@new}") && a.Document!.CurrentPage == old && b.Document!.CurrentPage == @new,
                $"Se esperaban {old} y {@new}; se ven {a.Pages.Number.Text} y {b.Pages.Number.Text}.", 10);
        });

        static void Press(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Settle();
        }

        static void Go(ComparisonSide side, string page)
        {
            side.Pages.Number.Text = page;
            side.Pages.Number.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(side.Pages.Number)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            Settle();
        }
    }

    /// <summary>Dónde quedó el cambio en el visor, de 0 a 1 en cada sentido: 0,5 es el centro.</summary>
    private static (double Across, double Down) Where(ComparisonSide side, ChangeEntry entry)
    {
        var place = side.Marks!.Place(entry)!.Value;
        var viewer = side.Area.Viewer;
        var page = side.Document!.Pages[place.Page];
        var middle = viewer.PointAt(viewer.Scroller!.ViewportHeight / 2)!.Value;
        Assert.Equal(place.Page, middle.Page);
        return (0.5 + (place.X + place.W / 2 - viewer.AcrossAt(place.Page)!.Value) * page.DisplayWidth / viewer.Scroller.ViewportWidth,
            0.5 + (place.Y + place.H / 2 - middle.Part) * page.DisplayHeight / viewer.Scroller.ViewportHeight);
    }

    /// <summary>Con el ratón de verdad: doble clic en un cambio que ya estaba elegido, después de haberse ido a otra parte.</summary>
    [Fact]
    public void DoubleClick_GoesBackToTheChange_AndKeepsTheZoom()
    {
        static string[] Lines(int page, bool now) => [.. Enumerable.Range(1, 24).Select(i => $"linea{page * 100 + i} del texto ficticio{page * 613 + i * 7}{(now && page % 20 == 0 && i == 14 ? " corregido" : "")}")];
        With(Sample("a.pdf", 90, p => Lines(p, false)), Sample("b.pdf", 90, p => Lines(p, true)), w =>
        {
            Assert.Equal(4, w.Entries.Count);
            // La pantalla de GitHub es más angosta que la ventana, y la lista está a la derecha: sin correrla, el cursor no llega.
            w.Left = Math.Min(0, SystemParameters.PrimaryScreenWidth - w.Width);
            w.Step(1);
            w.Sides.Old.Area.Viewer.SetZoom(d => d.Zoom * 1.3);
            Settle();
            var entry = w.Selected!;
            double zoom = w.Sides.Old.Document!.Zoom;
            var seen = new List<string>();
            w.List.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, e) => seen.Add($"clic {e.ClickCount}")), true);
            w.List.MouseDoubleClick += (_, e) => seen.Add($"doble clic sobre {e.OriginalSource.GetType().Name}");
            foreach (bool together in new[] { true, false })
            {
                seen.Clear();
                ((CheckBox)w.FindName("Together")).IsChecked = together;
                MoveTo(w.Sides.Old, 80, 0.4);
                MoveTo(w.Sides.New, 5, 0.4);
                Settle();
                RealInput.BringToFront(w);
                var row = (ListBoxItem)w.List.ItemContainerGenerator.ContainerFromItem(entry);
                var at = row.PointToScreen(new Point(row.ActualWidth / 2, row.ActualHeight / 2));
                RealInput.PutCursor(at);
                WpfThread.PumpUntil(() => row.IsMouseOver, $"El cursor no llegó a la lista: está en {at}, y la pantalla mide {SystemParameters.PrimaryScreenWidth} × {SystemParameters.PrimaryScreenHeight}.");
                // Desde fuera del hilo de la ventana, como una persona: la ventana atiende cada clic cuando llega. Y con una pausa entre un doble clic y otro: Windows contaba los segundos como tercero y cuarto.
                var click = Task.Run(() =>
                {
                    Thread.Sleep(1000);
                    RealInput.Click(at, times: 2);
                });
                WpfThread.Wait(click);
                Arrives($"El doble clic, juntos {together}");
                Assert.Contains(seen, s => s.StartsWith("doble clic", StringComparison.Ordinal));
                Settle();
                Assert.Same(entry, w.Selected);
                Assert.Equal(zoom, w.Sides.Old.Document.Zoom, 3);
                foreach (var side in new[] { w.Sides.Old, w.Sides.New }) Assert.InRange(Where(side, entry).Down, 0.45, 0.55);
            }
            SaveProblemDialogTests.Picture(w, "comparador-cambio");

            // Lo mismo con el teclado.
            MoveTo(w.Sides.Old, 80, 0.4);
            Settle();
            w.List.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w.List)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            Arrives("Enter");

            void Arrives(string how)
            {
                try { WpfThread.PumpUntil(() => w.Sides.Old.Document.CurrentPage == entry.OldPage + 1 && w.Sides.New.Document!.CurrentPage == entry.NewPage + 1, "", 10); }
                catch (TimeoutException)
                {
                    SaveProblemDialogTests.Picture(w, "comparador-falla");
                    Assert.Fail($"{how} no llevó al cambio de las páginas {entry.OldPage + 1} y {entry.NewPage + 1}: están en {Eye(w.Sides.Old) + 1:0.00} y {Eye(w.Sides.New) + 1:0.00}, "
                        + $"y dicen {w.Sides.Old.Document.CurrentPage} y {w.Sides.New.Document!.CurrentPage}. La lista recibió: {string.Join(", ", seen)}.");
                }
            }
        });
    }

    /// <summary>Dos documentos iguales, salvo una cifra cada diez hojas y que en el nuevo todo está más abajo, como lo deja un escáner o un OCR que no ubica bien las palabras.</summary>
    private (string Old, string New) Lower(int pages, double by)
    {
        string Page(int p, bool now) => ScanPdf.Text([.. Enumerable.Range(1, 18).Select(i => $"linea{p * 100 + i} del texto ficticio{p * 613 + i * 7} vale {(now && p % 10 == 5 && i == 9 ? 8 : 3)}")]);
        string old = Path.Combine(_dir, "arriba.pdf"), @new = Path.Combine(_dir, "abajo.pdf");
        File.WriteAllBytes(old, ScanPdf.Document(null, [.. Enumerable.Range(1, pages).Select(p => Page(p, false))]));
        File.WriteAllBytes(@new, ScanPdf.Document(null, [.. Enumerable.Range(1, pages).Select(p => FormattableString.Invariant($"q 1 0 0 1 0 {-by} cm\n{Page(p, true)}Q\n"))]));
        return (old, @new);
    }

    /// <summary>
    /// Al ir a un cambio se centraba cada documento en su propio recuadro. Si la palabra no está a la misma altura en los dos, como en un escaneado, quedaban corridos hasta que se movía uno.
    /// Ahora el salto los deja donde los dejaría ese movimiento: al mover un poco cualquiera de los dos, el otro no se acomoda.
    /// </summary>
    [Fact]
    public void GoingToAChange_LeavesBothAligned_WithoutTouchingThem()
    {
        var (old, @new) = Lower(40, 28);
        With(old, @new, w =>
        {
            var (a, b) = w.Sides;
            Assert.Equal(4, w.Entries.Count);
            foreach (var mode in Enum.GetValues<TogetherMode>())
            {
                Choose(w, mode);
                foreach (double by in new[] { 1, 1.7, 0.4 })
                {
                    a.Area.Viewer.SetZoom(d => d.Zoom * by);
                    Settle();
                    double zoom = a.Document!.Zoom;
                    for (int i = 0; i < w.Entries.Count; i++)
                    {
                        w.Step(1);
                        Settle();
                        Check($"{mode}, zoom {zoom:0.00}, cambio {w.List.SelectedIndex + 1}");
                        Assert.Equal(zoom, a.Document.Zoom, 3);
                    }
                }
                w.Sides.Old.Area.Viewer.SetZoom(_ => 0.6);
                Settle();
                w.LookClosely(true);
                Settle();
                Check($"{mode}, de cerca");
                w.LookClosely(false);
                Settle();
                Check($"{mode}, al volver de cerca", focus: false);
            }

            void Check(string how, bool focus = true)
            {
                Aligned(how);
                if (focus)
                {
                    foreach (var side in new[] { a, b })
                    {
                        Assert.InRange(Where(side, w.Selected!).Down, 0.15, 0.85);
                        Assert.Contains(side.Document!.Pages[w.Selected!.OldPage].Marks, m => m.Edge == ChangePaints.Focus);
                    }
                }
                // Un toque a cualquiera de los dos no corrige nada, porque no hay nada que corregir.
                foreach (var side in new[] { a, b })
                {
                    double before = Eye(a) - Eye(b);
                    side.Area.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
                    side.Area.Viewer.Scroller!.ScrollToVerticalOffset(side.Area.Viewer.Scroller.VerticalOffset + 4);
                    Settle();
                    Aligned(how + ", después de un toque");
                    Assert.True(Math.Abs(Eye(a) - Eye(b) - before) < 0.006, $"{how}: con un toque el otro se corrió {(Eye(a) - Eye(b) - before) * 100:0.0} % de una hoja.");
                }
            }

            void Aligned(string how)
            {
                double at = Eye(b);
                var (page, part) = w.Partner(b, (int)at, at - (int)at);
                Assert.True(Math.Abs(page + part - Eye(a)) < 0.006, $"{how}: el anterior está en {Eye(a) + 1:0.000} y le toca {page + part + 1:0.000}.");
            }
        }, minutes: 5);
    }

    /// <summary>«Por página» y con una hoja de más, el cambio está en páginas distintas: primero que se vea en los dos.</summary>
    [Fact]
    public void AChangeOnAnotherPage_IsStillShownOnBothSides()
    {
        static string[] Lines(int page, bool now) => [.. Enumerable.Range(1, 24).Select(i => $"linea{page * 100 + i} del texto ficticio{page * 613 + i * 7} vale {(now && page == 9 && i == 12 ? 8 : 3)}")];
        With(Sample("a.pdf", 20, p => Lines(p, false)), Sample("b.pdf", 21, p => p == 1 ? ["hoja agregada al comienzo con otra cosa"] : Lines(p - 1, true)), w =>
        {
            foreach (var mode in Enum.GetValues<TogetherMode>())
            {
                Choose(w, mode);
                w.List.SelectedItem = null;
                w.List.SelectedItem = Assert.Single(w.Entries, e => e.Change.Kind == ChangeKind.Modified);
                Settle();
                Assert.Equal((8, 9), (w.Selected!.OldPage, w.Selected.NewPage));
                foreach (var side in new[] { w.Sides.Old, w.Sides.New }) Assert.InRange(Where(side, w.Selected).Down, 0.4, 0.6);
            }
        });
    }

    /// <summary>Los cambios dan la vuelta en los dos sentidos: con F8, con los botones, de cerca y con una opción marcada. El zoom no cambia.</summary>
    [Fact]
    public void TheChanges_GoAround_InBothDirections()
    {
        var (old, @new) = Dated(12);
        With(old, @new, w =>
        {
            int count = w.Entries.Count;
            Assert.Equal(2, count);
            double zoom = w.Sides.Old.Document!.Zoom;
            foreach (bool close in new[] { false, true })
            {
                w.List.SelectedIndex = count - 1;
                Settle();
                w.LookClosely(close);
                Settle();
                Press("NextButton");
                At(0);
                Press("PreviousButton");
                At(count - 1);
                w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, Key.F8) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                At(0);
                w.Step(-1); // Mayús+F8
                At(count - 1);
                Assert.Equal(close, w.IsClose);
                if (close) Assert.True(w.Sides.Old.Document.Zoom > zoom);
            }
            w.LookClosely(false);
            Settle();
            Assert.Equal(zoom, w.Sides.Old.Document.Zoom, 3);

            // Queda uno solo: dar la vuelta es volver a él, aunque uno se haya ido a otra parte.
            Click(w, "IgnoreRunning");
            var only = Assert.Single(w.Entries);
            MoveTo(w.Sides.Old, 11, 0.4);
            Settle();
            foreach (int direction in new[] { 1, -1 })
            {
                w.Step(direction);
                At(0);
                Assert.Same(only, w.Selected);
                Assert.Equal(only.OldPage + 1, w.Sides.Old.Document.CurrentPage);
            }

            void Press(string name) => ((Button)w.FindName(name)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

            void At(int index)
            {
                Settle();
                Assert.Equal(index, w.List.SelectedIndex);
                Assert.Contains(w.Sides.New.Document!.Pages[w.Selected!.NewPage].Marks, m => m.Edge == ChangePaints.Focus);
            }
        });
    }

    /// <summary>Con el ratón y el teclado de verdad: un clic elige el número entero, no aparece la «×» encima, caben cinco cifras, Enter va y Esc lo deja como estaba.</summary>
    [Fact]
    public void ThePageNumber_IsWrittenWithoutErasing()
    {
        static string[] Lines(int page) => [.. Enumerable.Range(1, 10).Select(i => $"linea{page * 100 + i} del texto ficticio{page * 613 + i * 7}")];
        With(Sample("a.pdf", 70, Lines), Sample("b.pdf", 70, Lines), w =>
        {
            var (a, b) = w.Sides;
            RealInput.BringToFront(w);
            foreach (var side in new[] { a, b })
            {
                var box = side.Pages.Number;
                PutOn(a, 33);
                Click(box);
                Assert.Equal(("33", "33"), (box.Text, box.SelectedText));
                Type("47");
                Wait(() => box.Text == "47", "Lo escrito tenía que reemplazar al número");
                Whole(box);
                Assert.Equal(33, side.Document!.CurrentPage); // todavía no se confirma
                RealInput.Press(0x1B);
                Wait(() => box.Text == "33", "Esc tenía que dejarlo como estaba");
                Assert.Equal(33, side.Document.CurrentPage);
                Assert.True(w.IsVisible);

                Type("48");
                RealInput.Press(0x0D);
                Wait(() => a.Document!.CurrentPage == 48 && b.Document!.CurrentPage == 48, "Enter tenía que ir a la página");
                Assert.Equal("48", box.SelectedText); // listo para escribir otra
                box.Text = "88888";
                Settle();
                Whole(box);
                w.List.Focus();
                Wait(() => box.Text == "48", "Al salir sin confirmar vuelve la página que se ve");
            }

            void PutOn(ComparisonSide side, int page)
            {
                MoveTo(side, page - 1, 0.45);
                Wait(() => a.Document!.CurrentPage == page && b.Document!.CurrentPage == page, $"No se llegó a la página {page}");
            }

            void Click(TextBox box)
            {
                var at = box.PointToScreen(new Point(box.ActualWidth / 2, box.ActualHeight / 2));
                WpfThread.Wait(Task.Run(() => RealInput.Click(at)));
                Wait(() => box.IsKeyboardFocused && box.SelectionLength == box.Text.Length, "Un clic tenía que elegir el número");
            }

            static void Type(string text) => WpfThread.Wait(Task.Run(() => RealInput.Write(text)));

            static void Whole(TextBox box)
            {
                Assert.True(box.LineCount == 1 && box.ExtentWidth <= box.ViewportWidth + 0.5, $"«{box.Text}» pide {box.ExtentWidth:0} y hay {box.ViewportWidth:0}.");
                var clear = Assert.IsType<Button>(box.Template.FindName("DeleteButton", box));
                Assert.NotEqual(Visibility.Visible, clear.Visibility);
            }

            void Wait(Func<bool> until, string what) => WpfThread.PumpUntil(until, $"{what}: se ven «{a.Pages.Number.Text}» y «{b.Pages.Number.Text}».", 10);
        });
    }

    [Fact]
    public void LookingClosely_GoesBackToTheSameZoomAndPlace()
    {
        static string[] Lines(int page, bool now) => [.. Enumerable.Range(1, 24).Select(i => $"linea{page * 100 + i} del texto ficticio{page * 613 + i * 7} vale {(now && page % 10 == 5 && i == 12 ? 8 : 3)}")];
        With(Sample("a.pdf", 40, p => Lines(p, false)), Sample("b.pdf", 40, p => Lines(p, true)), w =>
        {
            Assert.Equal(4, w.Entries.Count);
            var (a, b) = w.Sides;
            w.Step(1);
            Settle();
            double zoom = a.Document!.Zoom, other = b.Document!.Zoom, eye = Eye(a), there = Eye(b);
            w.LookClosely(true);
            Settle();
            Assert.True(w.IsClose && ((ToggleButton)w.FindName("CloseButton")).IsChecked == true);
            Assert.InRange(a.Document.Zoom / zoom, 1.5, 4.01);
            Centered();
            SaveProblemDialogTests.Picture(w, "comparador-de-cerca");
            w.LookClosely(false);
            Settle();
            Assert.Equal((zoom, other), (a.Document.Zoom, b.Document.Zoom));
            Assert.Equal(eye, Eye(a), 1);
            Assert.Equal(there, Eye(b), 1);

            // Al pasar a otro cambio se sigue de cerca, y al volver se queda en ese.
            w.LookClosely(true);
            w.Step(1);
            Settle();
            Assert.True(w.IsClose);
            Centered();
            w.LookClosely(false);
            Settle();
            Assert.Equal(zoom, a.Document.Zoom, 3);
            Assert.Equal(w.Selected!.OldPage, (int)Eye(a));

            // Quien elige otro zoom se queda con ese.
            w.LookClosely(true);
            Settle();
            a.Area.Viewer.SetZoom(_ => 1.1);
            Settle();
            Assert.False(w.IsClose);
            Assert.Equal(1.1, a.Document.Zoom, 3);

            void Centered()
            {
                foreach (var side in new[] { a, b })
                {
                    var (across, down) = Where(side, w.Selected!);
                    Assert.InRange(across, 0.05, 0.95); // el borde de la hoja puede impedir que quede justo al medio
                    Assert.InRange(down, 0.4, 0.6);
                }
            }
        });
    }

    /// <summary>En la foto, la marca cae sobre la palabra y no donde el OCR creyó que estaba; y aunque sea corta se distingue.</summary>
    [Fact]
    public void OnAScan_TheMarkIsOnTheWord_AndCanBeSeen()
    {
        var (digital, scan) = BadlyRead(1);
        With(digital, scan, w =>
        {
            Assert.Contains("450000", w.Selected!.Text, StringComparison.Ordinal);
            // La foto es del mismo texto en el mismo lugar: en el original se sabe exactamente dónde está.
            var (real, shown) = (w.Sides.Old.Marks!.Place(w.Selected)!.Value, w.Sides.New.Marks!.Place(w.Selected)!.Value);
            output.WriteLine($"En el original {real}; en la foto {shown}");
            Assert.InRange(shown.X + shown.W / 2, real.X, real.X + real.W);
            Assert.InRange(shown.Y + shown.H / 2, real.Y, real.Y + real.H);
            foreach (var side in new[] { w.Sides.Old, w.Sides.New })
            {
                var marks = side.Document!.Pages[0].Marks;
                var box = Assert.Single(marks, m => m.Edge == ChangePaints.Focus);
                Assert.True(box.W >= 36 && box.H >= 17, $"Recuadro de {box.W:0} × {box.H:0}");
                Assert.Contains(marks, m => m.X < 5 && m.W >= 14 && m.Y <= box.Y + box.H && m.Y + m.H >= box.Y); // y la barra del borde, a su altura
            }
        });
    }

    /// <summary>Lo que no está en uno de los dos se señala entre las palabras vecinas, y no al comienzo de la hoja siguiente.</summary>
    [Fact]
    public void WhatIsMissing_IsShownWhereItWouldGo()
    {
        static string[] Lines(int page, bool now) => [.. Enumerable.Range(1, 20).Select(i => $"linea{page * 100 + i} del texto ficticio{page * 613 + i * 7}"), .. now && page == 6 ? ["ultima frase agregada al final de la hoja"] : Array.Empty<string>()];
        With(Sample("a.pdf", 12, p => Lines(p, false)), Sample("b.pdf", 12, p => Lines(p, true)), w =>
        {
            Assert.Equal(ChangeKind.Added, Assert.Single(w.Entries).Change.Kind);
            var place = w.Sides.Old.Marks!.Place(w.Selected!)!.Value;
            Assert.Equal(5, place.Page);
            Assert.InRange(place.Y, 0.5, 0.75); // después del último renglón
            Assert.NotEmpty(w.Sides.Old.Document!.Pages[5].Marks);
            Assert.Empty(w.Sides.Old.Document.Pages[6].Marks);
        });
    }
}
