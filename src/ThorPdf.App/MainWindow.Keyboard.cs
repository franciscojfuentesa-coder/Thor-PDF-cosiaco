using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using ThorPdf.App.ViewModels;

namespace ThorPdf.App;

/// <summary>
/// Leer con el teclado (THOR PDF 1.3.1): flechas, RePág/AvPág, Inicio/Fin y Espacio mueven el documento sin tener que hacer
/// clic antes en la página. Donde esas teclas ya tienen uso (escribir, listas, menús, botones recorridos con Tab), lo conservan.
/// </summary>
public partial class MainWindow
{
    private const double LineStep = 60;

    /// <summary>
    /// El foco llegó con el mouse: un botón de la barra que se acaba de pulsar no debe quedarse con las flechas ni con Espacio.
    /// Con Tab, en cambio, el usuario está recorriendo los controles y las teclas son del control.
    /// </summary>
    private bool _focusFromMouse;

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _focusFromMouse = true;
        if (e.ChangedButton == MouseButton.Left) WatchEsc();
        StopGlide(); // un clic detiene el desplazamiento: si no, la página seguiría moviéndose bajo el mouse
        if (HandleSideButton(e.ChangedButton)) e.Handled = true;
    }

    /// <returns>Si la tecla se atendió.</returns>
    internal bool HandleNavigationKey(Key key, ModifierKeys modifiers, IInputElement? focus)
    {
        if (key == Key.Tab)
        {
            if ((modifiers & ~ModifierKeys.Shift) == ModifierKeys.Control) return SwitchTab(modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
            _focusFromMouse = false;
            return false;
        }
        bool space = key == Key.Space && modifiers is (ModifierKeys.None or ModifierKeys.Shift);
        if ((modifiers != ModifierKeys.None && !space) || Current is not { IsLoaded: true } || !KeysAreForTheDocument(focus)) return false;
        switch (key)
        {
            case Key.Up: _viewer.ScrollLine(-1); return true;
            case Key.Down: _viewer.ScrollLine(1); return true;
            case Key.Left: _viewer.StepSideways(-1); return true;
            case Key.Right: _viewer.StepSideways(1); return true;
            case Key.PageUp: _viewer.ScrollScreen(-1); return true;
            case Key.PageDown: _viewer.ScrollScreen(1); return true;
            case Key.Space: _viewer.ScrollScreen(modifiers == ModifierKeys.Shift ? -1 : 1); return true;
            case Key.Home: JumpTo(1); return true;
            case Key.End: JumpTo(Current.PageCount); return true;
            default: return false;
        }
    }

    private bool KeysAreForTheDocument(IInputElement? focus) => focus switch
    {
        null or Window => true,
        TextBoxBase or PasswordBox or ComboBox or MenuBase or MenuItem or CheckBox or RangeBase => false,
        ListBoxItem item => _focusFromMouse && ItemsControl.ItemsControlFromItemContainer(item) is { } list && (list == ViewModeBox || list == DocTabStrip),
        ButtonBase or TabItem => _focusFromMouse,
        DependencyObject other => GetPagesHost() is { } host && (other == host || other == GetScroller()),
        _ => false,
    };

    /// <summary>Ctrl+Tab y Ctrl+Mayús+Tab: la pestaña siguiente o la anterior, en círculo. Desde Inicio, la primera o la última.</summary>
    private bool SwitchTab(int direction)
    {
        if (_documents.Count == 0) return false;
        if (_editingBlock is not null)
        {
            // Cambiar de pestaña descartaría lo que se está escribiendo.
            StatusText.Text = L.T("Termine primero de editar el párrafo: Ctrl+Enter para aplicar o Esc para cancelar.");
            return true;
        }
        int index = Current is { } doc ? _documents.IndexOf(doc) + direction : direction > 0 ? 0 : _documents.Count - 1;
        Tabs.SelectedItem = _documents[(index + _documents.Count) % _documents.Count];
        return true;
    }

    /// <summary>Lleva el teclado al documento sin dibujar el recuadro de foco alrededor de todo el visor.</summary>
    private void FocusViewer()
    {
        if (GetPagesHost() is not { } host || host.IsKeyboardFocusWithin) return;
        host.FocusVisualStyle = null;
        host.LostKeyboardFocus += Restore;
        host.Focus();

        static void Restore(object sender, KeyboardFocusChangedEventArgs e)
        {
            var element = (FrameworkElement)sender;
            element.LostKeyboardFocus -= Restore;
            element.ClearValue(FocusVisualStyleProperty);
        }
    }

    /// <summary>Al abrir o cambiar de documento, las teclas quedan listas para leer (salvo si se recorren las pestañas con el teclado).</summary>
    private void FocusViewerAfterSwitch()
    {
        if (Current is null || (DocTabStrip.IsKeyboardFocusWithin && !_focusFromMouse)) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (Current is not null && Keyboard.FocusedElement is not (TextBoxBase or PasswordBox or MenuItem)) FocusViewer();
        }, DispatcherPriority.Loaded);
    }

    // ---------------------------------------------------------------- Panel lateral

    private void ToggleSidePanel_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        if (Current is { } doc) SetSidePanel(!doc.IsSidePanelOpen);
    }

    /// <summary>Abre o contrae el panel en todas las pestañas, y así queda para la próxima vez.</summary>
    private void SetSidePanel(bool open)
    {
        if (Preferences.SidePanelOpen != open) Preferences.SidePanelOpen = open;
        foreach (var doc in _documents) doc.IsSidePanelOpen = open;
        ShowCommentsPanel();
    }

    public static readonly DependencyProperty SidePanelWidthProperty =
        DependencyProperty.Register(nameof(SidePanelWidth), typeof(double), typeof(MainWindow), new PropertyMetadata((double)Preferences.SidePanelWidth));

    public double SidePanelWidth { get => (double)GetValue(SidePanelWidthProperty); private set => SetValue(SidePanelWidthProperty, value); }

    /// <summary>Cambia el ancho del panel dejando siempre lugar para leer.</summary>
    internal void ResizeSidePanel(double width, bool remember)
    {
        double most = Math.Max(Preferences.MinPanelWidth, Math.Min(Preferences.MaxPanelWidth, ViewerArea.ActualWidth - 400));
        SidePanelWidth = Math.Round(Math.Clamp(width, Preferences.MinPanelWidth, most));
        if (remember && Preferences.SidePanelWidth != (int)SidePanelWidth) Preferences.SidePanelWidth = (int)SidePanelWidth;
    }

    private void PanelEdge_DragDelta(object sender, DragDeltaEventArgs e) => ResizeSidePanel(SidePanelWidth + e.HorizontalChange, remember: false);

    private void PanelEdge_DragCompleted(object sender, DragCompletedEventArgs e) => ResizeSidePanel(SidePanelWidth, remember: true);

    private void PanelEdge_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        ((Thumb)sender).CancelDrag();
        ResizeSidePanel(Preferences.NormalPanelWidth, remember: true);
        e.Handled = true;
    }

    private void PanelEdge_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right)) return;
        ResizeSidePanel(SidePanelWidth + (e.Key == Key.Right ? 16 : -16), remember: true);
        e.Handled = true;
    }

    /// <summary>Con el panel contraído quedan sus íconos: pulsar uno lo despliega en esa sección.</summary>
    private void Rail_PreviewMouseDown(object sender, MouseButtonEventArgs e) => ExpandFromRail(e.OriginalSource);

    private void Rail_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && ExpandFromRail(e.OriginalSource)) e.Handled = true;
    }

    private bool ExpandFromRail(object source)
    {
        if (Current is not { IsSidePanelOpen: false }) return false;
        for (var d = source as DependencyObject; d is not null and not TabControl; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
        {
            if (d is not TabItem) continue;
            SetSidePanel(true);
            return true;
        }
        return false;
    }
}
