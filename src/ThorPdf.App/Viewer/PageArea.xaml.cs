using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ThorPdf.App.ViewModels;

namespace ThorPdf.App;

/// <summary>
/// Las páginas de un documento en cualquier ventana, solo para mirarlas. Lo mismo que el visor de las pestañas (<see cref="PageViewer"/>), sin sus herramientas. Puede haber varias
/// a la vez: las imágenes que salen de pantalla van a la caché común, con el mismo tope para todas.
/// </summary>
public sealed partial class PageArea : UserControl
{
    private DocumentViewModel? _doc;

    internal PageArea()
    {
        InitializeComponent();
        Viewer = new PageViewer(Dispatcher, () => Sheets, () => _doc);
        Unloaded += (_, _) => Viewer.StopGlide();
    }

    internal PageViewer Viewer { get; }

    /// <summary>Se movió o cambió lo que se ve.</summary>
    internal event Action? Scrolled;

    internal DocumentViewModel? Document => _doc;

    /// <summary>Muestra otro documento, o ninguno. Quien lo abrió lo cierra.</summary>
    internal void Show(DocumentViewModel? doc)
    {
        if (_doc is { } previous)
        {
            RenderCache.HideBeside(previous);
            previous.OnScreen = false;
            Viewer.StopGlide();
            Viewer.Forget(previous);
        }
        _doc = doc;
        if (doc is not null)
        {
            doc.DpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            doc.Nearness = Viewer.Nearness;
            doc.VisiblePart = Viewer.VisiblePart;
            doc.OnScreen = true;
            RenderCache.ShowBeside(doc);
            AutomationProperties.SetName(Sheets, L.F($"Páginas de {doc.Title}"));
        }
        DataContext = doc;
    }

    /// <summary>El monitor tiene otra escala: se dibuja con sus píxeles.</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_doc is null) return;
        _doc.DpiScale = newDpi.DpiScaleX;
        foreach (var page in _doc.Pages)
        {
            page.RenderedZoom = 0;
            if (page.IsRealized) _doc.RequestRender(page);
        }
    }

    /// <summary>Las marcas de una página; se piden cuando entra en pantalla y se sueltan cuando sale.</summary>
    internal Func<PageViewModel, IEnumerable<ChangeMark>>? MarksOf { get; set; }

    internal void RefreshMarks()
    {
        foreach (var page in Viewer.Elements.Keys) ShowMarks(page);
    }

    private void ShowMarks(PageViewModel page)
    {
        page.Marks.Clear();
        if (MarksOf is not null) foreach (var mark in MarksOf(page)) page.Marks.Add(mark);
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (Viewer.Realize(element)) ShowMarks((PageViewModel)element.DataContext);
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        var page = Viewer.Shown.GetValueOrDefault(element);
        Viewer.Release(element);
        if (page is { IsRealized: false }) page.Marks.Clear();
    }

    private void Sheets_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource != Viewer.Scroller) return;
        Viewer.Scrolled();
        Scrolled?.Invoke();
    }

    private void Sheets_PreviewMouseWheel(object sender, MouseWheelEventArgs e) => e.Handled = Viewer.Wheel(e);

    private void Sheets_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_doc is not { IsLoaded: true } doc || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Up: Viewer.ScrollLine(-1); break;
            case Key.Down: Viewer.ScrollLine(1); break;
            case Key.Left: Viewer.StepSideways(-1); break;
            case Key.Right: Viewer.StepSideways(1); break;
            case Key.PageUp: Viewer.ScrollScreen(-1); break;
            case Key.PageDown: Viewer.ScrollScreen(1); break;
            case Key.Space: Viewer.ScrollScreen(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); break;
            case Key.Home: Viewer.GoToPage(1); break;
            case Key.End: Viewer.GoToPage(doc.PageCount); break;
            default: e.Handled = false; break;
        }
    }
}
