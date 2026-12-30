using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ThorPdf.App.ViewModels;
using ThorPdf.Core;
using ThorPdf.Engine.Tests;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>Una pestaña que pasa a otra ventana: es el mismo documento, con su motor, sus cambios y su lugar, y nunca queda en las dos.</summary>
[Collection("Preferencias")]
public sealed class TabWindowsTests : IDisposable
{
    private readonly string _previousPreferences = Preferences.FilePath, _previousRecent = RecentFiles.FilePath;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"thor-ventanas-{Guid.NewGuid():N}");

    public TabWindowsTests()
    {
        Directory.CreateDirectory(_dir);
        Preferences.FilePath = Path.Combine(_dir, "preferencias.json");
        RecentFiles.FilePath = Path.Combine(_dir, "recientes.json");
        Preferences.Reset();
        RecentFiles.Reset();
        RecentFiles.SetEnabled(true);
        Preferences.Language = AppLanguage.Spanish;
        Preferences.Theme = AppTheme.Light;
    }

    public void Dispose()
    {
        WpfThread.Run(() =>
        {
            Preferences.FilePath = _previousPreferences;
            RecentFiles.FilePath = _previousRecent;
            Preferences.Reset();
            RecentFiles.Reset();
            ThorTheme.Refresh(Application.Current);
            L.Use(null);
            LiveText.Instance.Refresh();
        });
        Directory.Delete(_dir, recursive: true);
    }

    private static T Named<T>(MainWindow w, string name) where T : class => (T)w.FindName(name);

    private static ObservableCollection<DocumentViewModel> Documents(MainWindow w) =>
        (ObservableCollection<DocumentViewModel>)typeof(MainWindow).GetField("_documents", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;

    private static string[] Titles(MainWindow w) => [.. Documents(w).Select(d => Path.GetFileNameWithoutExtension(d.FilePath))];

    private static MainWindow[] Windows() => [.. Application.Current.Windows.OfType<MainWindow>().Where(w => w.IsLoaded)];

    private static void Session(Action<MainWindow> test) => WpfThread.Run(() =>
    {
        Localization.Install();
        ThorTheme.Refresh(Application.Current);
        var w = new MainWindow { ShowActivated = false, Width = 760, Height = 560, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, AskBeforeClosing = _ => MessageBoxResult.No };
        try
        {
            w.Show();
            WpfThread.Pump();
            test(w);
        }
        finally
        {
            foreach (var window in Windows().Append(w).Distinct().ToList())
            {
                foreach (var doc in Documents(window).ToList()) WpfThread.Wait(doc.DisposeAsync().AsTask());
                Documents(window).Clear();
                window.Close();
            }
            WpfThread.Pump();
        }
    }, 4);

    private DocumentViewModel Open(MainWindow w, string name, int pages = 12)
    {
        string path = Path.Combine(_dir, name + ".pdf");
        if (!File.Exists(path)) SamplePdf.Write(path, pages);
        WpfThread.Wait(w.OpenFileAsync(path));
        var doc = Documents(w).Single(d => d.FilePath == path);
        Assert.True(doc.IsLoaded, doc.Error);
        WpfThread.Pump();
        return doc;
    }

    private static MainWindow Move(MainWindow from, DocumentViewModel doc, MainWindow? to = null)
    {
        var there = WpfThread.Wait(from.MoveToWindowAsync(doc, to));
        Assert.NotNull(there);
        there.AskBeforeClosing = _ => MessageBoxResult.No;
        WpfThread.Pump();
        return there;
    }

    private static void Drawn(DocumentViewModel doc) =>
        WpfThread.PumpUntil(() => doc.Pages.Any(p => p.IsRealized) && doc.Pages.Where(p => p.IsRealized).All(p => p.Image is not null), $"{doc.Title} no se dibujó.");

    [Fact]
    public void TheDocument_Moves_WithItsEngine_ItsChanges_AndItsPlace() => Session(w =>
    {
        var one = Open(w, "Uno");
        var two = Open(w, "Dos", 20);
        two.SetZoom(1.4);
        w.GoToPage(9);
        WpfThread.Pump();
        WpfThread.Wait(two.AddNoteAsync(two.Pages[8], 0.5, 0.5, "Sin guardar", 0xFFE600));
        var place = w.CapturePlace(two)!;
        int engine = two.EngineProcessId!.Value;

        var other = Move(w, two);
        Assert.NotSame(w, other);
        Assert.Equal(["Uno"], Titles(w));
        Assert.Equal(["Dos"], Titles(other));
        Assert.Same(two, Documents(other).Single());
        Assert.Equal(engine, two.EngineProcessId);
        Assert.True(two.HasUnsavedChanges);
        WpfThread.PumpUntil(() => place.DistanceTo(other.CapturePlace(two)!) < 0.02, $"{place} → {other.CapturePlace(two)}");
        Drawn(two);
        Drawn(one);
        Assert.Equal(1.4, two.Zoom, 3);
        SaveProblemDialogTests.Seen(other, "dos-ventanas");

        // El historial siguió con él.
        ApplicationCommands.Undo.Execute(null, Named<Grid>(other, "RootGrid"));
        WpfThread.PumpUntil(() => two is { HasUnsavedChanges: false, IsChanging: false }, "No se deshizo en la otra ventana.");
        ApplicationCommands.Redo.Execute(null, Named<Grid>(other, "RootGrid"));
        WpfThread.PumpUntil(() => two is { HasUnsavedChanges: true, IsChanging: false }, "No se rehízo en la otra ventana.");

        // Y vuelve igual. La ventana que se queda sin pestañas se cierra, sin preguntar por cambios que ya no tiene.
        other.AskBeforeExit = _ => throw new InvalidOperationException("Preguntó por un documento que ya no está ahí.");
        Assert.Same(w, Move(other, two, w));
        Assert.Equal(["Uno", "Dos"], Titles(w));
        Assert.Same(two, Named<TabControl>(w, "Tabs").SelectedItem);
        Assert.Equal([w], Windows());
        Assert.Equal(engine, two.EngineProcessId);
        Assert.True(two.HasUnsavedChanges);
        Drawn(two);
    });

    [Fact]
    public void AFileAlreadyOpen_IsShownWhereItIs_AndNeverTwice() => Session(w =>
    {
        Open(w, "Uno");
        var two = Open(w, "Dos");
        var other = Move(w, two);
        WpfThread.Wait(w.OpenFileAsync(two.FilePath!));
        Assert.Equal(["Uno"], Titles(w));
        Assert.Equal(["Dos"], Titles(other));

        // Cerrar una ventana deja la otra como estaba. La última que se usó recibe lo que se abra desde Windows.
        Application.Current.MainWindow = other;
        other.Close();
        WpfThread.Pump();
        Assert.Equal([w], Windows());
        Assert.Same(w, Application.Current.MainWindow);
        Assert.Equal(["Uno"], Titles(w));
        Assert.True(Documents(w)[0].IsLoaded);

        // Y cerrada, el archivo se puede volver a abrir.
        Open(w, "Dos");
        Assert.Equal(["Uno", "Dos"], Titles(w));
    });

    [Fact]
    public void ClosingItsLastTab_ClosesTheExtraWindow_ButNotTheFirst() => Session(w =>
    {
        Open(w, "Uno");
        var other = Move(w, Open(w, "Dos"));
        WpfThread.Wait(w.CloseDocumentAsync(Documents(w)[0]));
        Assert.Equal(2, Windows().Length); // la primera queda en Inicio
        WpfThread.Wait(other.CloseDocumentAsync(Documents(other)[0]));
        WpfThread.Pump();
        Assert.Equal([w], Windows());
    });

    [Fact]
    public void TheMenu_OffersTheOtherWindows_ByName() => Session(w =>
    {
        Open(w, "Uno");
        void Fill(MainWindow window, DocumentViewModel doc)
        {
            typeof(MainWindow).GetField("_menuDocument", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, doc);
            typeof(MainWindow).GetMethod("FillWindowMenu", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
        }
        Fill(w, Documents(w)[0]);
        Assert.False(Named<MenuItem>(w, "TabMenuNewWindow").IsEnabled); // es la única: ya tiene su ventana
        Assert.Equal(Visibility.Collapsed, Named<MenuItem>(w, "TabMenuOtherWindow").Visibility);

        var two = Open(w, "Dos");
        Fill(w, two);
        Assert.True(Named<MenuItem>(w, "TabMenuNewWindow").IsEnabled);
        var other = Move(w, two);
        Fill(other, two);
        Assert.False(Named<MenuItem>(other, "TabMenuNewWindow").IsEnabled);
        var item = Assert.IsType<MenuItem>(Assert.Single(Named<MenuItem>(other, "TabMenuOtherWindow").Items));
        Assert.Equal("Uno.pdf", ((TextBlock)item.Header).Text);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        WpfThread.PumpUntil(() => Documents(w).Count == 2 && Windows().Length == 1, "No volvió.");
    });

    /// <summary>Con el mouse de verdad: fuera de la barra se abre otra ventana; sobre la barra de otra, pasa a esa; con Esc no pasa nada.</summary>
    [Fact]
    public void DraggingTheTabOut_OpensAWindow_AndDraggingItBack_ReturnsIt() => Session(w =>
    {
        Open(w, "Uno");
        var two = Open(w, "Dos");
        void Grab(MainWindow window)
        {
            window.Topmost = true; // que nada tape la barra
            RealInput.BringToFront(window);
            var tab = (ListBoxItem)Named<ListBox>(window, "DocTabStrip").ItemContainerGenerator.ContainerFromItem(two);
            RealInput.PutCursor(tab.PointToScreen(new Point(tab.ActualWidth / 3, tab.ActualHeight / 2)));
            WpfThread.Pump();
            Thread.Sleep(700); // que no se tome por un doble clic
            RealInput.Hold(tab.PointToScreen(new Point(tab.ActualWidth / 3, tab.ActualHeight / 2)));
            WpfThread.PumpUntil(() => Mouse.Captured == tab, "La pestaña no recibió el clic.");
        }
        void To(Point at, string says, MainWindow window)
        {
            RealInput.PutCursor(at);
            WpfThread.PumpUntil(() => Named<TextBlock>(window, "StatusText").Text.Contains(says, StringComparison.Ordinal), $"No dijo «{says}».");
        }
        void Drop()
        {
            RealInput.Release();
            WpfThread.PumpUntil(() => Mouse.LeftButton == MouseButtonState.Released && Mouse.Captured is null, "La pestaña no se soltó.");
        }

        var below = w.PointToScreen(new Point(300, 300));
        Grab(w);
        To(below, "otra ventana", w);
        w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Drop();
        WpfThread.Pump();
        Assert.Equal([w], Windows());
        Assert.Null(Mouse.OverrideCursor);
        Assert.DoesNotContain("Suelte", Named<TextBlock>(w, "StatusText").Text, StringComparison.Ordinal);

        Grab(w);
        To(below, "otra ventana", w);
        Drop();
        WpfThread.PumpUntil(() => Windows().Length == 2 && Documents(w).Count == 1, "No se abrió la otra ventana.");
        var other = Windows().Single(x => x != w);
        other.AskBeforeClosing = _ => MessageBoxResult.No;
        Assert.Null(Mouse.OverrideCursor);
        Assert.Equal(["Dos"], Titles(other));

        w.Topmost = false;
        Grab(other);
        To(w.PointToScreen(new Point(400, 14)), "esa ventana", other);
        Drop();
        WpfThread.PumpUntil(() => Windows().Length == 1 && Documents(w).Count == 2, "No volvió a la primera.");
        Assert.Equal(["Uno", "Dos"], Titles(w));
        Drawn(two);
    });

    [Fact]
    public void WhileItChanges_ItStays() => Session(w =>
    {
        Open(w, "Uno");
        var two = Open(w, "Dos");
        typeof(MainWindow).GetField("_working", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(w, true);
        Assert.Null(WpfThread.Wait(w.MoveToWindowAsync(two)));
        Assert.Contains("Todavía no se puede mover", Named<TextBlock>(w, "StatusText").Text, StringComparison.Ordinal);
        typeof(MainWindow).GetField("_working", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(w, false);
        Assert.Equal(["Uno", "Dos"], Titles(w));
        Assert.Equal([w], Windows());
    });
}
