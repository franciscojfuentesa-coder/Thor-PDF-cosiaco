using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using ThorPdf.App.ViewModels;

namespace ThorPdf.App;

/// <summary>
/// Una pestaña en su propia ventana, para usar dos pantallas. No se abre otra vez: es el mismo documento, con su motor, sus cambios sin guardar y su historial, que cambia de ventana. Por
/// eso nunca hay dos ventanas editando el mismo.
/// </summary>
public partial class MainWindow
{
    /// <summary>Las otras ventanas de THOR que siguen abiertas. Las de comparar no cuentan.</summary>
    private IEnumerable<MainWindow> Others => Application.Current.Windows.OfType<MainWindow>().Where(w => w != this && w.IsLoaded && !w._leftOpen);

    /// <summary>Los documentos de todas las ventanas, primero los de esta.</summary>
    private IEnumerable<DocumentViewModel> EveryDocument => _documents.Concat(Others.SelectMany(w => w._documents));

    /// <summary>Ya aceptó cerrarse.</summary>
    private bool _leftOpen;

    /// <summary>Nació al separar una pestaña: sin pestañas no hace falta.</summary>
    private bool _isBeside;

    private bool _movingTab;

    /// <summary>El documento a la vista, para que la caché no suelte sus páginas aunque se esté usando otra ventana.</summary>
    private DocumentViewModel? _lastDrawn;

    private void InitWindows()
    {
        // La principal es la última que se usó: ahí llegan los archivos que se abren desde Windows.
        Activated += (_, _) => { if (!_leftOpen) Application.Current.MainWindow = this; };
        Closed += (_, _) =>
        {
            if (_lastDrawn is { } last) RenderCache.HideBeside(last);
            _lastDrawn = null;
        };
    }

    /// <summary>THOR termina con la ventana principal: si queda otra, la principal pasa a ser esa.</summary>
    private void HandOverMain()
    {
        _leftOpen = true;
        if (Application.Current.MainWindow == this && Others.FirstOrDefault() is { } other) Application.Current.MainWindow = other;
    }

    /// <summary>El archivo ya está abierto en otra ventana: se muestra ahí.</summary>
    private bool ShowInItsWindow(string path)
    {
        foreach (var window in Others)
        {
            if (window._documents.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase)) is not { } doc) continue;
            window.GoToTab(doc);
            window.BringToFront();
            return true;
        }
        return false;
    }

    /// <summary>Nada lo está usando desde esta ventana. Lo que se escribe a medias se resuelve al moverlo.</summary>
    private bool CanLeave(DocumentViewModel? doc) =>
        doc is { IsLoaded: true, IsChanging: false, IsTranslating: false } && _documents.Contains(doc) && !_working && !_organizing && !_printing && !_memoryTestRunning && !_closingSeveral && !_exiting && !_reopening && !_leftOpen;

    /// <summary>
    /// Pasa la pestaña a otra ventana, o a una nueva si no se indica. Un párrafo, una nota o una respuesta a medio escribir se aplican antes, como al cerrar.
    /// </summary>
    /// <param name="at">Dónde se soltó, en píxeles de la pantalla.</param>
    /// <returns>La ventana donde quedó, o null si se quedó donde estaba.</returns>
    internal async Task<MainWindow?> MoveToWindowAsync(DocumentViewModel doc, MainWindow? target = null, Point? at = null)
    {
        if (_movingTab || target == this || (target is null && _documents.Count < 2)) return null;
        if (!CanLeave(doc))
        {
            StatusText.Text = L.T("Todavía no se puede mover esta pestaña: espere a que termine lo que está en curso.");
            return null;
        }
        _movingTab = true;
        try
        {
            if (_textDoc == doc && !await FinishParagraphAsync(discard: false)) return null;
            if (_noteDoc == doc && !await FinishNoteAsync()) return null;
            if (!await SendPanelReplyAsync(doc)) return null;
            if (!CanLeave(doc) || target is { _leftOpen: true }) return null; // cambió mientras se aplicaba
            if (_reviewDoc == doc) ExitFormReview();
            if (_textDoc == doc) EndTextEdit(askToApply: false);
            if (_imageDoc == doc) EndImageEdit();
            target ??= OpenBeside(at);
            LetGo(doc);
            target.Receive(doc, this);
            if (_documents.Count == 0) Close(); // se fue la última: esta ventana ya no muestra nada
            else StatusText.Text = L.F($"{doc.Title} pasó a otra ventana.");
            return target;
        }
        finally
        {
            _movingTab = false;
        }
    }

    private void LetGo(DocumentViewModel doc)
    {
        CancelGestures();
        // Se quita antes de soltar sus páginas: WPF avisa que dejaron la pantalla después, cuando ya están en la otra ventana, y les quitaría la imagen.
        _documents.Remove(doc);
        foreach (var element in _elementPage.Where(kv => kv.Value.Owner == doc).Select(kv => kv.Key).ToList()) _viewer.Release(element);
        foreach (var element in _thumbPage.Where(kv => kv.Value.Owner == doc).Select(kv => kv.Key).ToList())
        {
            if (_thumbPage.Remove(element, out var page)) ReleaseThumb(page);
        }
        _viewer.Forget(doc);
        if (_lastCurrent == doc) _lastCurrent = null;
        if (_menuDocument == doc) _menuDocument = null;
        doc.PlaceShown = false;
    }

    private void Receive(DocumentViewModel doc, MainWindow from)
    {
        (doc.Nearness, doc.VisiblePart) = (Nearness, _viewer.VisiblePart);
        doc.SetScale(DpiScale);
        (IsolationText.Text, IsolationText.Foreground) = (from.IsolationText.Text, from.IsolationText.Foreground);
        _documents.Add(doc);
        GoToTab(doc);
        BringToFront();
        StatusText.Text = L.F($"{doc.Title}: {doc.PageCount} páginas");
    }

    /// <summary>Otra ventana de THOR, del mismo tamaño: un poco más abajo que esta, o donde se soltó la pestaña.</summary>
    private MainWindow OpenBeside(Point? at)
    {
        var normal = WindowState == WindowState.Normal || RestoreBounds.IsEmpty ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        var window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Width = Math.Max(MinWidth, normal.Width), Height = Math.Max(MinHeight, normal.Height), _isBeside = true, SessionPaused = SessionPaused };
        var handle = new WindowInteropHelper(window).EnsureHandle();
        // En píxeles y antes de mostrarla: en un monitor con otra escala, las medidas de WPF todavía serían las del primero.
        if (GetWindowRect(new WindowInteropHelper(this).Handle, out var mine) && GetWindowRect(handle, out var its))
        {
            var (x, y) = at is { } drop ? ((int)drop.X - 160, (int)drop.Y - 24) : (mine.Left + 48, mine.Top + 48);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(MonitorFromPoint(new PixelPoint { X = at is null ? x : (int)at.Value.X, Y = at is null ? y : (int)at.Value.Y }, 2 /* el más cercano */), ref info))
            {
                // La barra de título, con las pestañas, siempre a la vista.
                x = Math.Max(info.Work.Left, Math.Min(x, info.Work.Right - (its.Right - its.Left)));
                y = Math.Max(info.Work.Top, Math.Min(y, info.Work.Bottom - (its.Bottom - its.Top)));
            }
            SetWindowPos(handle, 0, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010 /* mismo tamaño, mismo orden, sin activarla */);
        }
        window.Show();
        return window;
    }

    // ---------------------------------------------------------------- Menú de la pestaña

    private void FillWindowMenu()
    {
        bool can = CanLeave(_menuDocument);
        TabMenuNewWindow.IsEnabled = can && _documents.Count > 1;
        TabMenuOtherWindow.Items.Clear();
        foreach (var other in Others)
        {
            string name = other.Current?.Title ?? L.T("Inicio");
            if (other._documents.Count > 1) name += $" (+{other._documents.Count - 1})";
            var item = new MenuItem { Header = new TextBlock { Text = name } };
            System.Windows.Automation.AutomationProperties.SetName(item, name);
            item.Click += (_, _) => { if (_menuDocument is { } doc) _ = MoveToWindowAsync(doc, other); };
            TabMenuOtherWindow.Items.Add(item);
        }
        TabMenuOtherWindow.IsEnabled = can;
        TabMenuOtherWindow.Visibility = TabMenuOtherWindow.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TabMenuNewWindow_Click(object sender, RoutedEventArgs e)
    {
        if (_menuDocument is { } doc) _ = MoveToWindowAsync(doc);
    }

    // ---------------------------------------------------------------- Arrastrar la pestaña fuera de la barra

    /// <summary>Cuánto hay que alejarse de la barra de pestañas para sacarla: menos es una mano que no arrastra derecho.</summary>
    private const double PullOut = 36;

    /// <summary>Con la pestaña fuera de la barra: a qué ventana iría, y se avisa.</summary>
    /// <returns>Si está fuera.</returns>
    private bool PullTab(TabDrag drag, Point at)
    {
        bool outside = at.Y < -PullOut || at.Y > DocTabStrip.ActualHeight + PullOut;
        // Sobre las pestañas de otra ventana, aunque estén a la misma altura que las de esta.
        var screen = DocTabStrip.PointToScreen(at);
        var target = Others.FirstOrDefault(w => w.TabsAreAt(screen));
        if (!TabsAreAt(screen) && target is not null) outside = true;
        if (drag.Into is { } before && before != target) before.TabStrip.Opacity = 1;
        if (!outside)
        {
            if (drag.Outside) (Mouse.OverrideCursor, StatusText.Text) = (null, drag.Before);
            (drag.Outside, drag.Into) = (false, null);
            return false;
        }
        if (!drag.Outside) drag.Before = StatusText.Text;
        (drag.Outside, drag.Into, drag.At) = (true, target, screen);
        drag.Shift.X = 0;
        TabDropMark.Visibility = Visibility.Collapsed;
        bool goes = target is not null || _documents.Count > 1;
        if (target is not null) target.TabStrip.Opacity = 0.6;
        Mouse.OverrideCursor = goes ? Cursors.Hand : Cursors.No;
        StatusText.Text = target is not null ? L.T("Suelte para pasarla a esa ventana. Esc la deja donde estaba.")
            : goes ? L.T("Suelte para abrirla en otra ventana. Esc la deja donde estaba.")
            : L.T("Es la única pestaña de esta ventana.");
        return true;
    }

    private ListBox TabStrip => DocTabStrip;

    /// <summary>La barra de título, donde van las pestañas, está en ese punto de la pantalla.</summary>
    private bool TabsAreAt(Point screen)
    {
        if (!IsVisible || WindowState == WindowState.Minimized || PresentationSource.FromVisual(TitleBar) is null) return false;
        var at = TitleBar.PointFromScreen(screen);
        return at.X >= 0 && at.Y >= 0 && at.X < TitleBar.ActualWidth && at.Y < TitleBar.ActualHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelPoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public PixelRect Monitor, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out PixelRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(PixelPoint point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
