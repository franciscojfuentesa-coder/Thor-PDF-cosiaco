using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ThorPdf.App.ViewModels;
using ThorPdf.Core;
using ThorPdf.Core.Reading;

namespace ThorPdf.App;

/// <summary>El porcentaje de la barra de página: se escribe o se elige de una lista. Lo que se está leyendo queda en el centro.</summary>
public partial class MainWindow
{
    private ContextMenu? _zoomMenu;

    private bool ZoomInUse => ZoomBox.IsKeyboardFocused || _zoomMenu is { IsOpen: true };

    private void UpdateZoomBox()
    {
        if (!ZoomBox.IsKeyboardFocused) ZoomBox.Text = Current?.ZoomText ?? "";
    }

    private void ZoomBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape) || Current is not { IsLoaded: true }) return;
        e.Handled = true;
        if (e.Key == Key.Enter)
        {
            if (ZoomInput.Parse(ZoomBox.Text) is not { } zoom)
            {
                StatusText.Text = L.F($"Escriba un zoom de {ZoomInput.Lowest} a {ZoomInput.Highest} %.");
                ZoomBox.SelectAll();
                return;
            }
            SetZoom(_ => zoom);
        }
        FocusViewer(); // después, las flechas mueven el documento
        UpdateZoomBox();
        UpdateContextStatus();
        ShowPageBar();
    }

    private void ZoomBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => ZoomBox.SelectAll();

    /// <summary>Se fue a otra parte sin pulsar Enter: vuelve a mostrar el zoom que hay.</summary>
    private void ZoomBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => UpdateZoomBox();

    private void ZoomList_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { IsLoaded: true } doc) return;
        _zoomMenu = new ContextMenu { PlacementTarget = ZoomBox, Placement = PlacementMode.Top };
        foreach (int percent in ZoomInput.Usual)
        {
            var item = new MenuItem { Header = $"{percent} %", IsCheckable = true, IsChecked = Math.Abs(doc.Zoom * 100 - percent) < 0.05 };
            item.Click += (_, _) => SetZoom(_ => percent / 100.0);
            _zoomMenu.Items.Add(item);
        }
        _zoomMenu.Items.Add(new Separator());
        _zoomMenu.Items.Add(new MenuItem { Header = L.T("Ajustar al ancho"), Command = AppCommands.FitWidth, CommandTarget = this });
        _zoomMenu.Items.Add(new MenuItem { Header = L.T("Ajustar a la página"), Command = AppCommands.FitPage, CommandTarget = this });
        _zoomMenu.Closed += (_, _) => ShowPageBar();
        _zoomMenu.IsOpen = true;
    }

}
