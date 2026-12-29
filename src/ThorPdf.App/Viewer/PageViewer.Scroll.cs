using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Reading;

namespace ThorPdf.App;

/// <summary>Desplazarse con la rueda y el teclado, con el movimiento suave opcional.</summary>
internal sealed partial class PageViewer
{
    private const double LineStep = 60;

    private readonly ScrollGlide _glide = new();

    private ScrollViewer? _glideScroller;

    private TimeSpan? _glideTime;

    /// <summary>Se está moviendo ahora. En reposo no hay ningún trabajo por cuadro.</summary>
    internal bool IsGliding => _glideScroller is not null;

    /// <summary>Lo pidió en Preferencias y Windows no tiene apagadas las animaciones.</summary>
    internal static bool GlideEnabled => Preferences.SmoothScrolling && (AnimationsAllowed?.Invoke() ?? SystemParameters.ClientAreaAnimation);

    /// <summary>Las pruebas simulan aquí «Mostrar animaciones en Windows».</summary>
    internal static Func<bool>? AnimationsAllowed { get; set; }

    private void ScrollBy(ScrollViewer scroller, double distance)
    {
        _move++;
        if (!GlideEnabled)
        {
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + distance);
            return;
        }
        if (AtEdge(scroller, Math.Sign(distance)))
        {
            StopGlide();
            return;
        }
        _glide.Add(distance);
        if (_glideScroller is not null) return;
        _glideScroller = scroller;
        _glideTime = null;
        CompositionTarget.Rendering += GlideFrame;
    }

    private void GlideFrame(object? sender, EventArgs e)
    {
        if (_glideScroller is not { } scroller || e is not RenderingEventArgs frame) return;
        if (frame.RenderingTime == _glideTime) return; // WPF puede avisar dos veces del mismo cuadro
        double seconds = _glideTime is { } before ? (frame.RenderingTime - before).TotalSeconds : 1.0 / 60;
        _glideTime = frame.RenderingTime;
        if (!scroller.IsVisible)
        {
            StopGlide();
            return;
        }
        double step = _glide.Step(seconds, 1 / VisualTreeHelper.GetDpi(scroller).DpiScaleX);
        if (step != 0) scroller.ScrollToVerticalOffset(scroller.VerticalOffset + step);
        if (!_glide.IsMoving || AtEdge(scroller, Math.Sign(step))) StopGlide();
    }

    internal void StopGlide()
    {
        _glide.Stop();
        if (_glideScroller is null) return;
        _glideScroller = null;
        CompositionTarget.Rendering -= GlideFrame;
    }

    /// <summary>
    /// Lo mismo que recorre WPF con una muesca de la rueda, según lo elegido en Windows; un panel táctil manda fracciones de muesca, y
    /// avanza en proporción.
    /// </summary>
    internal static double WheelDistance(int delta, int lines, double viewport) =>
        -delta / 120.0 * (lines < 0 ? viewport : Math.Min(viewport, lines * 16.0));

    /// <returns>Si la rueda se atendió aquí.</returns>
    private bool GlideByWheel(ScrollViewer scroller, MouseWheelEventArgs e)
    {
        if (!GlideEnabled || e.Delta == 0 || Keyboard.Modifiers != ModifierKeys.None || IsInsideScrollable(e.OriginalSource)) return false;
        ScrollBy(scroller, WheelDistance(e.Delta, SystemParameters.WheelScrollLines, scroller.ViewportHeight));
        return true;
    }

    /// <summary>Un cuadro de texto o una lista dentro de la página usa la rueda para lo suyo.</summary>
    private bool IsInsideScrollable(object source)
    {
        var host = Host;
        for (var d = source as DependencyObject; d is not null && d != host; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is TextBoxBase or Selector) return true;
        }
        return false;
    }

    internal void ScrollLine(int direction)
    {
        if (Current is not { } doc || Scroller is not { } scroller) return;
        if (doc.Mode == ViewMode.SinglePage && (doc.AutoFitView || AtEdge(scroller, direction))) StepPage(direction);
        else ScrollBy(scroller, direction * LineStep);
    }

    /// <summary>Una pantalla, dejando a la vista un poco de lo anterior. Con la página (o el par) encajada, la página siguiente.</summary>
    internal void ScrollScreen(int direction)
    {
        if (Current is not { } doc || Scroller is not { } scroller) return;
        if (doc.Mode != ViewMode.Continuous && doc.AutoFitView) StepPage(direction); // ya se ve entera
        else if (AtEdge(scroller, direction) && doc.Mode == ViewMode.SinglePage) StepPage(direction);
        else ScrollBy(scroller, direction * scroller.ViewportHeight * 0.9);
    }

    /// <summary>← y →: página anterior y siguiente. Si la página ampliada no cabe a lo ancho, primero se recorre hasta el borde.</summary>
    internal void StepSideways(int direction)
    {
        if (Scroller is not { } scroller) return;
        bool room = direction > 0 ? scroller.HorizontalOffset < scroller.ScrollableWidth - 1 : scroller.HorizontalOffset > 1;
        if (room) scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset + direction * LineStep);
        else GoToNeighbor(direction);
    }

    /// <summary>Página vecina al llegar al borde: hacia atrás se entra por el final de la página, para seguir leyendo.</summary>
    private void StepPage(int direction)
    {
        if (!GoToNeighbor(direction) || direction > 0 || Current is not { Mode: ViewMode.SinglePage, AutoFitView: false }) return;
        Dispatcher.InvokeAsync(() => Scroller?.ScrollToEnd(), DispatcherPriority.Loaded);
    }

    private bool GoToNeighbor(int direction)
    {
        if (Current is not { } doc) return false;
        int target = StepTarget(direction);
        if (target < 1 || target > doc.PageCount || target == doc.CurrentPage) return false;
        GoToPage(target);
        return true;
    }

    private static bool AtEdge(ScrollViewer scroller, int direction) =>
        direction > 0 ? scroller.VerticalOffset >= scroller.ScrollableHeight - 1 : scroller.VerticalOffset <= 1;
}
