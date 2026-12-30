using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Ipc;
using ThorPdf.Engine.Tests;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>El menú del botón derecho sobre la página: el que corresponde a lo que hay debajo, corto, y con lo que no se puede apagado y explicado.</summary>
[Collection("Preferencias")]
public sealed class PageMenuTests : ConversionWindow
{
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;

    private byte[] Sample(int pages = 3, int linkTo = 0)
    {
        string path = Path.Combine(_dir, "muestra.pdf");
        SamplePdf.Write(path, pages, linkTo: linkTo);
        return File.ReadAllBytes(path);
    }

    private static Border PageOf(MainWindow w, DocumentViewModel doc)
    {
        WpfThread.PumpUntil(() => doc.Pages[0] is { Image: not null } && doc.PageAnnotations(doc.Pages[0]) is not null, "La página no se dibujó.");
        return (Border)((Dictionary<PageViewModel, FrameworkElement>)typeof(MainWindow).GetField("_pageElements", Any)!.GetValue(w)!)[doc.Pages[0]];
    }

    private static MenuItem[] Menu(MainWindow w, DocumentViewModel doc, double u, double v, object? under = null)
    {
        var border = PageOf(w, doc);
        Assert.True(WpfThread.Wait(w.OpenPageMenuAsync(border, new Point(u * border.ActualWidth, v * border.ActualHeight), under, keyboard: false)), "No se abrió ningún menú.");
        var menu = w.PageMenu!;
        var items = menu.Items.OfType<MenuItem>().ToArray();
        Assert.InRange(items.Length, 1, 8);
        Assert.All(items, i => Assert.Equal(((TextBlock)i.Header).Text, AutomationProperties.GetName(i))); // el lector de pantalla dice lo que se ve
        Assert.All(items.Where(i => !i.IsEnabled), i => Assert.NotEmpty((string)i.ToolTip));
        menu.IsOpen = false;
        WpfThread.Pump();
        return items;
    }

    private static string[] Names(MenuItem[] items) => [.. items.Select(AutomationProperties.GetName)];

    private static MenuItem Item(MenuItem[] items, string name) => Assert.Single(items, i => AutomationProperties.GetName(i) == name);

    private static void Choose(MenuItem item)
    {
        Assert.True(item.IsEnabled);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        WpfThread.Pump();
    }

    private static void Select(DocumentViewModel doc)
    {
        doc.UpdateSelection(doc.Pages[0], 0.02, 0.02, 0.98, 0.98);
        WpfThread.PumpUntil(() => doc is { HasSelection: true, IsSelecting: false }, "No se seleccionó nada.");
    }

    [Fact]
    public void AnEmptyPlace_OffersTheThingsOfThePage() => With(Sample(), (w, doc) =>
    {
        var items = Menu(w, doc, 0.5, 0.8);
        Assert.Equal(["Poner una nota aquí…", "Escribir texto aquí…", "Copiar el texto de la página 1", "Buscar…", "Girar la página 1", "Propiedades del documento…"], Names(items));
        Assert.All(items, i => Assert.True(i.IsEnabled));

        var (width, height) = (doc.Pages[0].WidthPt, doc.Pages[0].HeightPt);
        Choose(Item(items, "Girar la página 1"));
        WpfThread.PumpUntil(() => doc is { HasUnsavedChanges: true, IsChanging: false }, "No giró.");
        Assert.Equal((height, width), (doc.Pages[0].WidthPt, doc.Pages[0].HeightPt));
    }, leavesChanges: true);

    [Fact]
    public void SelectedText_OffersCopyingMarkingAndFinding() => With(Sample(), (w, doc) =>
    {
        PageOf(w, doc);
        Select(doc);
        var items = Menu(w, doc, 0.2, 0.1);
        Assert.Equal(["Copiar", "Resaltar", "Subrayar", "Tachar"], Names(items)[..4]);
        Assert.StartsWith("Buscar «Página 1", Names(items)[4], StringComparison.Ordinal);
        Assert.Equal("Traducir la selección", Names(items)[5]);

        Choose(items[4]);
        WpfThread.PumpUntil(() => doc.IsSearchOpen && All<TextBox>(w).Any(b => b.Name == "SearchBox" && b.Text.StartsWith("Página 1", StringComparison.Ordinal)), "No buscó.");
        WpfThread.PumpUntil(() => doc.CurrentMatchLocation() is not null, "No encontró lo que estaba seleccionado.");

        Select(doc);
        Choose(Item(Menu(w, doc, 0.2, 0.1), "Resaltar"));
        WpfThread.PumpUntil(() => doc is { HasUnsavedChanges: true, IsChanging: false }, "No resaltó.");
        w.GetType().GetMethod("UndoAnnotation_Executed", Any)!.Invoke(w, [w, null]);
        WpfThread.PumpUntil(() => doc is { HasUnsavedChanges: false, IsChanging: false }, "No se deshizo.");
    });

    [Fact]
    public void AComment_OffersItsOwnThings() => With(Sample(), (w, doc) =>
    {
        PageOf(w, doc);
        WpfThread.Wait(doc.AddNoteAsync(doc.Pages[0], 0.5, 0.5, "Nota ficticia", 0xFFE600));
        WpfThread.PumpUntil(() => doc is { IsChanging: false } && doc.PageAnnotations(doc.Pages[0]) is { Length: 1 }, "No apareció la nota.");
        var note = doc.PageAnnotations(doc.Pages[0])![0].Bounds;
        double u = note.X + note.Width / 2, v = note.Y + note.Height / 2;
        var items = Menu(w, doc, u, v);
        Assert.Equal(["Abrir comentario", "Estado", "Ver en el panel", "Eliminar"], Names(items));
        Assert.True(Item(items, "Estado").Items.Count >= 4);

        Choose(Item(items, "Eliminar"));
        WpfThread.PumpUntil(() => doc is { IsChanging: false } && doc.PageAnnotations(doc.Pages[0]) is { Length: 0 }, "No se eliminó.");
        for (int i = 0; i < 2; i++)
        {
            WpfThread.PumpUntil(() => doc is { CanUndo: true, IsChanging: false }, "No se puede deshacer.");
            w.GetType().GetMethod("UndoAnnotation_Executed", Any)!.Invoke(w, [w, null]);
            WpfThread.Pump();
        }
        WpfThread.PumpUntil(() => doc is { HasUnsavedChanges: false, IsChanging: false }, "No se deshizo.");
    });

    [Fact]
    public void ALinkAndAField_AreRecognized()
    {
        With(Sample(linkTo: 3), (w, doc) =>
        {
            PageOf(w, doc);
            var inner = new LinkOverlay(0, 0, 100, 100, new PageLink(LinkKind.Internal, new HitRect(0, 0, 0, 0.1f, 0.1f), 2, ""));
            Choose(Item(Menu(w, doc, 0.2, 0.2, inner), "Ir a la página 3"));
            WpfThread.PumpUntil(() => doc.CurrentPage == 3, "No fue a la página.");
            var web = new LinkOverlay(0, 0, 100, 100, new PageLink(LinkKind.Uri, new HitRect(0, 0, 0, 0.1f, 0.1f), 0, "https://ejemplo.invalid/"));
            Assert.Equal(["Abrir enlace…", "Copiar la dirección"], Names(Menu(w, doc, 0.2, 0.2, web)));
        });
        With(MiniPdf.FormDocument(), (w, doc) =>
        {
            // Sin esperar a que se lean: eso le toca al menú. La prueba dependía de dónde estuviera el cursor, que al pasar sobre la página los hacía leer.
            Assert.Equal("Escribir en el campo", Names(Menu(w, doc, 186 / 595.0, 1 - 710 / 842.0))[0]);
        });
    }

    /// <summary>Con restricciones, el menú no ofrece lo que después se negaría: lo muestra apagado y dice por qué. Leer y buscar siguen.</summary>
    [Fact]
    public void Restrictions_AreRespected_AndExplained()
    {
        byte[] pdf = [];
        With(Sample(), (_, doc) => pdf = WpfThread.Wait(doc.Client!.ProtectAsync(new ProtectRequest("", "permisos", true, false, false, false, false, false), CancellationToken.None)));
        With(pdf, (w, doc) =>
        {
            var page = Menu(w, doc, 0.5, 0.8);
            foreach (string name in new[] { "Poner una nota aquí…", "Escribir texto aquí…", "Copiar el texto de la página 1", "Girar la página 1" }) Assert.False(Item(page, name).IsEnabled, name);
            Assert.True(Item(page, "Buscar…").IsEnabled);
            Select(doc);
            var text = Menu(w, doc, 0.2, 0.1);
            foreach (string name in new[] { "Copiar", "Resaltar", "Subrayar", "Tachar" }) Assert.False(Item(text, name).IsEnabled, name);
            Assert.True(Item(text, "Traducir la selección").IsEnabled); // traducir en pantalla es leer
        });
    }

    /// <summary>Con el botón derecho y con la tecla de menú de verdad, como los recibe Windows. Esc lo cierra sin hacer nada.</summary>
    [Fact]
    public void TheRealButtonAndTheRealKey_OpenIt()
    {
        using var page = new LivePage(_dir, Sample());
        // A media hoja: más abajo queda fuera de una pantalla de 768 puntos, y el clic iría a la barra de tareas.
        RealInput.RightClick(page.At(0.5, 0.45));
        page.WaitFor(() => page.Window.PageMenu is { IsOpen: true }, "El botón derecho no abrió el menú.");
        Assert.Equal(PlacementMode.MousePoint, page.Ui(() => page.Window.PageMenu!.Placement));
        Thread.Sleep(300); // que termine de aparecer
        page.Ui(() => { SaveProblemDialogTests.Seen(page.Window, "menu-pagina"); return true; });
        RealInput.Press(RealInput.Escape);
        page.WaitFor(() => page.Window.PageMenu is { IsOpen: false }, "Esc no lo cerró.");

        page.Call("FocusTheDocument");
        RealInput.PressMenuKey();
        page.WaitFor(() => page.Window.PageMenu is { IsOpen: true, Placement: PlacementMode.Relative }, "La tecla de menú no lo abrió.");
        RealInput.Press(RealInput.Escape);
        page.WaitFor(() => page.Window.PageMenu is { IsOpen: false }, "Esc no lo cerró.");
        Assert.False(page.Ui(() => page.Doc.HasUnsavedChanges));

        // Con una herramienta elegida, el botón derecho no abre nada.
        var last = page.Window.PageMenu;
        page.ChooseTool("Rectangle");
        RealInput.RightClick(page.At(0.5, 0.45));
        Thread.Sleep(300);
        Assert.Same(last, page.Ui(() => page.Window.PageMenu));
        page.ChooseTool("None");
    }
}
