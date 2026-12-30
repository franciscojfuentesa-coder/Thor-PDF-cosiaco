using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Reading;

namespace ThorPdf.App;

/// <summary>
/// Muestra las páginas de un documento: qué se ve, saltos, encaje, zoom y desplazamiento. No sabe de herramientas, barras ni pestañas: avisa, y quien lo usa decide. Puede haber
/// varios a la vez, cada uno con su lista de páginas; antes todo esto era parte de la ventana principal y solo podía haber uno.
/// </summary>
/// <param name="find">La lista de páginas en pantalla. Se busca cada vez: WPF la arma de nuevo al volver de Inicio.</param>
/// <param name="current">El documento que muestra ahora.</param>
internal sealed partial class PageViewer(Dispatcher dispatcher, Func<ItemsControl?> find, Func<DocumentViewModel?> current)
{
    /// <summary>La vista va a moverse por un salto o un cambio de zoom: lo que se esté arrastrando ya no vale.</summary>
    public event Action? Moving;

    /// <summary>Cambió el zoom, el encaje o el modo.</summary>
    public event Action? ViewChanged;

    /// <summary>Puede haber cambiado la página que se está leyendo.</summary>
    public event Action? PageShown;

    private Dispatcher Dispatcher => dispatcher;

    private DocumentViewModel? Current => current();

    public ItemsControl? Host => find();

    public ScrollViewer? Scroller => Host is { } host ? MainWindow.FindDescendant<ScrollViewer>(host, "Scroller") : null;

    // ---------------------------------------------------------------- Páginas a la vista

    /// <summary>Borde visible de cada página realizada: sirve para saber su posición en cualquier modo de vista.</summary>
    internal Dictionary<PageViewModel, FrameworkElement> Elements { get; } = [];

    /// <summary>
    /// Qué página muestra cada elemento en pantalla. Al salir de pantalla (virtualización), WPF le quita el DataContext
    /// ANTES de avisar Unloaded, así que la página se busca aquí y no en el DataContext: antes, por eso, ninguna página
    /// soltaba nunca su imagen (cientos de MB por pestaña).
    /// </summary>
    internal Dictionary<FrameworkElement, PageViewModel> Shown { get; } = [];

    /// <summary>Una página entró en pantalla.</summary>
    /// <returns>False si el elemento no es de una página con documento.</returns>
    internal bool Realize(FrameworkElement element)
    {
        if (element.DataContext is not PageViewModel { Owner: { } doc } page) return false;
        if (Shown.TryGetValue(element, out var previous) && previous != page) ReleasePage(element, previous);
        Shown[element] = page;
        Elements[page] = element;
        page.IsRealized = true;
        doc.RequestRender(page);
        doc.RequestLinks(page);
        doc.ShowHighlights(page);
        return true;
    }

    internal void Release(FrameworkElement element)
    {
        if (Shown.Remove(element, out var page)) ReleasePage(element, page);
    }

    /// <summary>El documento se cerró.</summary>
    internal void Forget(DocumentViewModel doc)
    {
        foreach (var element in Shown.Where(kv => kv.Value.Owner == doc).Select(kv => kv.Key).ToList()) Shown.Remove(element);
        foreach (var page in Elements.Keys.Where(p => p.Owner == doc).ToList()) Elements.Remove(page);
    }

    private void ReleasePage(FrameworkElement element, PageViewModel page)
    {
        if (Elements.TryGetValue(page, out var known) && known == element) Elements.Remove(page);
        if (Elements.ContainsKey(page)) return; // otro elemento la sigue mostrando
        page.IsRealized = false;
        if (page.Highlights.Count > 0) page.Highlights.Clear(); // se vuelven a dibujar al volver
        // La imagen pasa a una caché limitada; si se vuelve a la página no hay que dibujarla otra vez.
        if (page.Owner is { } doc) doc.ReleaseImage(page);
        else page.Image = null;
    }

    /// <summary>Se movió o cambió de tamaño lo que se ve.</summary>
    internal void Scrolled()
    {
        if (Current is not { IsLoaded: true } doc || Scroller is not { } scroller) return;
        foreach (var page in Elements.Keys) doc.RequestDetail(page);
        // Cambió el área visible (ventana, panel lateral): en «Una página» y «Dos páginas» se vuelve a encajar.
        // Se mira el tamaño del visor (no el área útil), para no oscilar cuando aparecen o desaparecen las barras.
        var size = new Size(Math.Round(scroller.ActualWidth), Math.Round(scroller.ActualHeight));
        if (size != _lastViewerSize)
        {
            _lastViewerSize = size;
            if (doc.AutoFitView && doc.Mode != ViewMode.Continuous) ScheduleRefit(doc);
        }
        if (doc.Mode == ViewMode.SinglePage)
        {
            KeepPlace(doc);
            PageShown?.Invoke();
            return;
        }

        if (Host is { } host && PageInView(doc, host, scroller) is { } reading) doc.CurrentPage = reading;
        KeepPlace(doc);
        // El número de página queda al día en el acto; lo que lo muestra, una vez y después de dibujar. Escribirlo aquí, a mitad de la distribución de
        // la ventana, obligaba a repetirla: al arrastrar la barra, las pausas largas casi se duplicaban.
        if (_pageBoxQueued) return;
        _pageBoxQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _pageBoxQueued = false;
            PageShown?.Invoke();
        }, DispatcherPriority.Background);
    }

    private bool _pageBoxQueued;

    /// <summary>Con Ctrl, el zoom. En «Una página», al llegar al borde pasa a la vecina. Lo demás, el desplazamiento suave si está pedido.</summary>
    /// <returns>Si la rueda se atendió aquí.</returns>
    internal bool Wheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && Current is { IsLoaded: true } doc)
        {
            ZoomAt(doc, doc.NextZoomStep(e.Delta > 0), Scroller is { } under ? e.GetPosition(under) : new Point(-1, -1));
            return true;
        }
        _move++; // se mueve la persona: el salto anterior ya no corrige nada

        // Página individual: la rueda al llegar al borde pasa a la página siguiente o anterior.
        if (Current is { IsLoaded: true, Mode: ViewMode.SinglePage } single && Scroller is { } scroller)
        {
            if (e.Delta < 0 && scroller.VerticalOffset >= scroller.ScrollableHeight - 1 && single.CurrentPage < single.PageCount)
            {
                GoToPage(single.CurrentPage + 1);
                return true;
            }
            else if (e.Delta > 0 && scroller.VerticalOffset <= 1 && single.CurrentPage > 1)
            {
                GoToPage(single.CurrentPage - 1);
                return true;
            }
        }
        return Current is { IsLoaded: true } && (_glideScroller ?? Scroller) is { } glided && GlideByWheel(glided, e);
    }

    // ---------------------------------------------------------------- Encaje, saltos y zoom

    private DispatcherTimer? _refitTimer;

    private Size _lastViewerSize;

    private void ScheduleRefit(DocumentViewModel doc)
    {
        _refitTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _refitTimer.Stop();
        _refitTimer.Tick -= RefitTick;
        _refitTimer.Tick += RefitTick;
        _refitTimer.Start();
    }

    private void RefitTick(object? sender, EventArgs e)
    {
        _refitTimer?.Stop();
        if (Current is { IsLoaded: true, AutoFitView: true } doc && doc.Mode != ViewMode.Continuous) FitWhole(doc);
    }

    /// <summary>
    /// Encaja la vista para que se vea completa cualquier página (o par de páginas en «Dos páginas»): el zoom es el
    /// mayor que deja caber la fila más ancha y la más alta del documento.
    /// </summary>
    internal void FitWhole(DocumentViewModel doc)
    {
        if (WholeZoom(doc) is not { } zoom) return;
        int current = doc.CurrentPage;
        ApplyZoom(doc, zoom);
        doc.AutoFitView = true;
        ViewChanged?.Invoke();
        GoToPage(current);
    }

    private double? WholeZoom(DocumentViewModel doc)
    {
        if (!doc.IsLoaded || doc.PageCount == 0 || Scroller is not { } scroller || scroller.ViewportWidth <= 0) return null;
        IEnumerable<IReadOnlyList<PageViewModel>> rows = doc.IsSpread
            ? doc.Rows.Select(r => (IReadOnlyList<PageViewModel>)r.Pages)
            : doc.Pages.Select(p => (IReadOnlyList<PageViewModel>)[p]);
        var list = rows.ToList();
        double width1 = list.Max(r => r.Sum(p => p.DisplayWidth)) / doc.Zoom;
        double height1 = list.Max(r => r.Max(p => p.DisplayHeight)) / doc.Zoom;
        int perRow = list.Max(r => r.Count);
        // Se descuenta el ancho de una barra de desplazamiento para que, encajado, no aparezcan barras.
        double bar = SystemParameters.VerticalScrollBarWidth;
        double byWidth = (scroller.ActualWidth - bar - 16 - PageRow.PageMargin * perRow) / width1;
        double byHeight = (scroller.ActualHeight - bar - 24) / height1;
        return Math.Max(0.05, Math.Min(byWidth, byHeight));
    }

    /// <param name="top">Posición vertical relativa dentro de la página (0 = borde superior). Si es mayor que 0, se deja a un tercio de la vista.</param>
    internal void GoToPage(int pageNumber, double top = 0)
    {
        if (Current is not { IsLoaded: true } doc || Host is not { } host || Scroller is not { } scroller) return;
        Moving?.Invoke();
        StopGlide();
        int move = ++_move;
        int index = Math.Clamp(pageNumber, 1, doc.PageCount) - 1;
        doc.CurrentPage = index + 1;
        double inside = top * doc.Pages[index].DisplayHeight - (top > 0 ? scroller.ViewportHeight / 3 : 0);

        if (doc.Mode == ViewMode.SinglePage)
        {
            doc.ShowSinglePage(index);
            scroller.ScrollToVerticalOffset(Math.Max(0, inside));
            Dispatcher.InvokeAsync(() => PageShown?.Invoke(), DispatcherPriority.Loaded);
            return;
        }

        // Posición estimada a partir de los tamaños conocidos de las filas (márgenes de 6 + 6 DIP y 8 arriba).
        int row = doc.RowIndexOf(index);
        doc.Place = PlaceAt(doc, scroller, row, (inside - 8) / doc.Rows[row].Height); // si se cambia de pestaña antes de terminar, se vuelve aquí
        _settling = (doc, move);
        double offset = 8 + 6;
        for (int i = 0; i < row && i < doc.Rows.Count; i++) offset += doc.Rows[i].Height + PageViewModel.Gap;
        scroller.ScrollToVerticalOffset(Math.Max(0, offset + inside - 8));

        // Tras el diseño, alinear con precisión con la posición real de la página.
        Dispatcher.InvokeAsync(() =>
        {
            if (move != _move || doc != Current) return; // entre medio se pidió otro lugar
            // Con páginas de varios tamaños, o después de cambiar el zoom, WPF calcula mal lo que no ha armado y se queda corto.
            double Inside(double height) => PageInset(doc, host, scroller, row, index) + inside - 8;
            ScrollToRow(doc, host, scroller, row, Inside);
            PageShown?.Invoke();
            Settle(doc, move, row, Inside);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>En «Dos páginas», la más baja del par no empieza donde empieza la fila.</summary>
    private double PageInset(DocumentViewModel doc, ItemsControl host, ScrollViewer scroller, int row, int index) =>
        doc.Rows[row].Pages.Count > 1 && RowArea(host, scroller, row) is { } area && Elements.TryGetValue(doc.Pages[index], out var element) &&
        TopWithin(element, scroller) is { } top ? top - area.Top : 0;

    /// <summary>Orden para dibujar una página que está en pantalla o cerca: menos es antes. Null si su elemento no está a la vista del visor.</summary>
    internal int? Nearness(PageViewModel page)
    {
        const int Outside = 1_000_000; // más que cualquier posición dentro del visor
        if (!Dispatcher.CheckAccess() || !Elements.TryGetValue(page, out var element) || Scroller is not { } scroller || TopWithin(element, scroller) is not { } top) return null;
        double height = scroller.ViewportHeight, bottom = top + element.ActualHeight;
        if (top >= height) return Outside + (int)Math.Min(top - height, Outside);
        if (bottom <= 0) return Outside + (int)Math.Min(-bottom, Outside) + 1;
        return bottom > height / 3 ? (int)Math.Max(top, 0) : (int)height; // de la que ya se fue casi entera solo queda un borde: al final de las visibles
    }

    /// <summary>Qué parte de una página se ve, de 0 a 1 de lo que ocupa su imagen. Null si no se ve nada de ella.</summary>
    internal Rect? VisiblePart(PageViewModel page)
    {
        if (!Dispatcher.CheckAccess() || !Elements.TryGetValue(page, out var element) || Scroller is not { } scroller || element.ActualWidth <= 2 || element.ActualHeight <= 2) return null;
        try
        {
            if (!element.IsVisible || !scroller.IsAncestorOf(element)) return null;
            var image = element.TransformToAncestor(scroller).TransformBounds(new Rect(1, 1, element.ActualWidth - 2, element.ActualHeight - 2)); // sin el borde
            var seen = Rect.Intersect(image, new Rect(0, 0, scroller.ViewportWidth, scroller.ViewportHeight));
            return seen.IsEmpty || seen.Width <= 0 || seen.Height <= 0 ? null
                : new Rect((seen.X - image.X) / image.Width, (seen.Y - image.Y) / image.Height, seen.Width / image.Width, seen.Height / image.Height);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static double? TopWithin(FrameworkElement element, ScrollViewer scroller)
    {
        try
        {
            return element.IsVisible && scroller.IsAncestorOf(element)
                ? element.TransformToAncestor(scroller).Transform(new Point(0, 0)).Y
                : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Página destino al avanzar o retroceder: en «Dos páginas» se avanza de par en par.</summary>
    internal int StepTarget(int direction)
    {
        if (Current is not { } d) return 1;
        if (!d.IsSpread) return d.CurrentPage + direction;
        int row = d.RowIndexOf(d.CurrentPage - 1) + direction;
        // Primera página de la fila: en «Dos», 1, 3, 5…; en «Libro», la portada y después 2, 4, 6…
        int first = d.Mode == ViewMode.Book ? (row <= 0 ? 1 : row * 2) : row * 2 + 1;
        return Math.Clamp(first, 1, d.PageCount);
    }

    internal void FitWidth(DocumentViewModel doc)
    {
        if (doc != Current || WidthZoom(doc) is not { } zoom) return;
        int current = doc.CurrentPage;
        SetZoom(_ => zoom);
        doc.FitsWidth = true;
        GoToPage(current);
    }

    private double? WidthZoom(DocumentViewModel doc)
    {
        if (!doc.IsLoaded || doc.PageCount == 0 || Scroller is not { } scroller || scroller.ViewportWidth <= 0) return null;
        // Fila más ancha a zoom 1: en doble página, la suma de las dos páginas más sus márgenes.
        int perRow = doc.IsSpread ? 2 : 1;
        double widest = doc.IsSpread
            ? doc.Rows.Max(r => r.Pages.Sum(p => p.DisplayWidth)) / doc.Zoom
            : doc.Pages.Max(p => p.DisplayWidth) / doc.Zoom;
        return (scroller.ViewportWidth - 16 - PageRow.PageMargin * perRow) / widest;
    }

    internal void SetZoom(Func<DocumentViewModel, double> zoom)
    {
        if (Current is not { IsLoaded: true } doc) return;
        ZoomAround(doc, zoom(doc), null);
        doc.AutoFitView = false; // zoom manual o «ajustar al ancho»: no se reencaja solo
        ViewChanged?.Invoke();
    }

    /// <summary>La rueda con Ctrl: lo que está bajo el cursor sigue bajo el cursor.</summary>
    /// <param name="at">El cursor dentro del visor; fuera de él vale el centro.</param>
    internal void ZoomAt(DocumentViewModel doc, double zoom, Point at)
    {
        ZoomAround(doc, zoom, Scroller is { } s && at.X >= 0 && at.Y >= 0 && at.X <= s.ViewportWidth && at.Y <= s.ViewportHeight ? at : null);
        doc.AutoFitView = false; // zoom elegido a mano: ya no se reencaja solo
        ViewChanged?.Invoke();
    }

    /// <summary>El punto del documento que no se debe mover: la fila, a qué altura de ella y a cuánto del eje de la página, medido sin zoom.</summary>
    private readonly record struct Held(int Move, int Row, double Part, double Aside);

    private Held? _held;

    /// <summary>
    /// Cambia el zoom sin que se mueva lo que está en <paramref name="at"/> o, si no se indica, en el centro de la vista. Todas las filas cambian de alto a la vez y WPF solo conoce
    /// el de las que tiene armadas: el lugar se vuelve a poner aquí, y no se deja a lo que resulte.
    /// </summary>
    private void ZoomAround(DocumentViewModel doc, double zoom, Point? at)
    {
        if (Host is not { } host || Scroller is not { ViewportHeight: > 0, ExtentHeight: > 0 } scroller)
        {
            ApplyZoom(doc, zoom);
            return;
        }
        // Con varios pasos seguidos, WPF todavía no termina de colocar el anterior y lo que se ve no es lo que se pidió: midiendo ahí, cada paso sumaba un poco y se terminaba en otra página.
        var before = IsSettling(doc) && _held is { } last && last.Move == _move ? _held : null;
        StopGlide();
        _move++;
        _settling = null;
        var fixedAt = at ?? new Point(scroller.ViewportWidth / 2, scroller.ViewportHeight / 2);
        // Sin mover el cursor es el mismo punto; si se movió, se mide de nuevo.
        if ((before is { } held && _heldAt == fixedAt ? held with { Move = _move } : At(fixedAt.Y)) is not { } keep)
        {
            ApplyZoom(doc, zoom);
            return;
        }
        ApplyZoom(doc, zoom);
        host.UpdateLayout();
        double Inside(double height) => keep.Part * height - fixedAt.Y;
        ScrollToRow(doc, host, scroller, keep.Row, Inside);
        Across();
        if (doc.PlaceShown) doc.Place = CapturePlace(doc);
        (_held, _heldAt, _settling) = (keep, fixedAt, (doc, _move));
        Settle(doc, _move, keep.Row, Inside, Across);

        // Se mira dónde quedó la página, y no el ancho total: al achicar, WPF sigue contando un rato el de antes.
        void Across()
        {
            for (int attempt = 0; attempt < 4 && RowCenter(host, scroller, keep.Row) is { } center; attempt++)
            {
                double off = center - (fixedAt.X - keep.Aside * doc.Zoom), was = scroller.HorizontalOffset;
                if (Math.Abs(off) < 0.5) break;
                scroller.ScrollToHorizontalOffset(Math.Max(0, was + off));
                host.UpdateLayout();
                if (scroller.HorizontalOffset == was) break; // cabe entera, o es el borde
            }
        }

        Held? At(double y)
        {
            if (ShownRow(doc, host, scroller, doc.RowIndexOf(doc.CurrentPage - 1)) is not { } shown) return null;
            int row = shown.Row;
            while (row > 0 && ShownArea(host, scroller, row) is { } here && here.Top > y && ShownArea(host, scroller, row - 1) is not null) row--;
            while (row + 1 < doc.Rows.Count && ShownArea(host, scroller, row) is { } here && here.Top + here.Height < y && ShownArea(host, scroller, row + 1) is not null) row++;
            return ShownArea(host, scroller, row) is { } area && RowCenter(host, scroller, row) is { } axis ? new Held(_move, row, (y - area.Top) / area.Height, (fixedAt.X - axis) / doc.Zoom) : null;
        }
    }

    private Point _heldAt;

    internal void ApplyZoom(DocumentViewModel doc, double zoom)
    {
        Moving?.Invoke();
        doc.SetZoom(zoom);
    }
}
