using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Reading;

namespace ThorPdf.App;

/// <summary>El lugar exacto de la lectura: guardarlo, recuperarlo y que no se mueva cuando la ventana cambia.</summary>
internal sealed partial class PageViewer
{
    /// <summary>Separación entre el borde de una fila y sus páginas (margen de la plantilla de página).</summary>
    private const double RowMargin = PageViewModel.Gap / 2;

    /// <summary>Lugar pedido más reciente: uno anterior que todavía esperaba el diseño ya no vale.</summary>
    private int _move;

    /// <summary>El salto que WPF todavía está terminando de colocar. Mientras tanto, el lugar del documento es el destino y no por dónde va pasando.</summary>
    private (DocumentViewModel Doc, int Move)? _settling;

    private bool IsSettling(DocumentViewModel doc) => _settling == (doc, _move);

    /// <summary>
    /// El lugar que se está viendo. Las pestañas comparten el visor: si no es la que está en pantalla, el que dejó al salir de ella.
    /// </summary>
    internal ReadingPlace? CapturePlace(DocumentViewModel doc)
    {
        if (!doc.IsLoaded || doc.PageCount == 0) return null;
        if (!doc.PlaceShown || IsSettling(doc)) return doc.Place;
        if (Host is not { } host || host.DataContext != doc || Scroller is not { ViewportHeight: > 0 } scroller) return doc.Place;
        if (ShownRow(doc, host, scroller, doc.RowIndexOf(doc.CurrentPage - 1)) is not { } shown) return doc.Place;
        int row = shown.Row;
        while (row > 0 && ShownArea(host, scroller, row - 1) is not null) row--;
        if (ShownArea(host, scroller, row) is not { } area) return doc.Place;
        return PlaceAt(doc, scroller, row, -area.Top / area.Height);
    }

    private static ReadingPlace PlaceAt(DocumentViewModel doc, ScrollViewer scroller, int row, double top)
    {
        double left = scroller.ExtentWidth > scroller.ViewportWidth ? (scroller.HorizontalOffset + scroller.ViewportWidth / 2) / scroller.ExtentWidth : 0.5;
        var fit = doc.AutoFitView && doc.Mode != ViewMode.Continuous ? ZoomFit.Whole : doc.FitsWidth ? ZoomFit.Width : ZoomFit.None;
        return new ReadingPlace(doc.Rows[row].Pages[0].Number, Math.Clamp(top, ReadingPlace.Highest, 1), Math.Clamp(left, 0, 1),
            doc.Zoom, fit, (int)doc.Mode, doc.Rotation);
    }

    /// <summary>Dónde está una fila respecto del borde superior del visor. Null si no está armada.</summary>
    private static (double Top, double Height)? RowArea(ItemsControl host, ScrollViewer scroller, int row) =>
        host.ItemContainerGenerator.ContainerFromIndex(row) is FrameworkElement { ActualHeight: > 2 * RowMargin } container && TopWithin(container, scroller) is { } top
            ? (top + RowMargin, container.ActualHeight - 2 * RowMargin)
            : null;

    /// <summary>El eje de una fila, donde van centradas sus páginas, respecto del borde izquierdo del visor.</summary>
    private static double? RowCenter(ItemsControl host, ScrollViewer scroller, int row) =>
        host.ItemContainerGenerator.ContainerFromIndex(row) is FrameworkElement { ActualWidth: > 0 } container && scroller.IsAncestorOf(container)
            ? container.TransformToAncestor(scroller).Transform(new Point(container.ActualWidth / 2, 0)).X
            : null;

    /// <summary>
    /// Igual, solo si se ve en pantalla. Las filas que WPF dejó de mostrar siguen armadas un momento y las pone a continuación de las visibles,
    /// no en su lugar: esas posiciones no dicen dónde están.
    /// </summary>
    private static (double Top, double Height)? ShownArea(ItemsControl host, ScrollViewer scroller, int row) =>
        RowArea(host, scroller, row) is { } area && area.Top < scroller.ViewportHeight && area.Top + area.Height > 0 ? area : null;

    /// <summary>
    /// Muestra un lugar guardado. Lo hace de una vez, antes de que se dibuje el cuadro: no se ve pasar por el comienzo del documento.
    /// </summary>
    internal void ShowPlace(DocumentViewModel doc, ReadingPlace place)
    {
        if (doc != Current || !doc.IsLoaded || !place.IsValid(doc.PageCount) || Host is not { } host || Scroller is not { } scroller) return;
        StopGlide();
        _move++;
        doc.CurrentPage = place.Page;
        doc.SetMode((ViewMode)place.Mode);
        if (doc.Rotation != place.Rotation) doc.Rotate(place.Rotation - doc.Rotation);
        doc.ShowSinglePage(place.Page - 1);
        host.UpdateLayout();
        double? fitted = place.Fit switch { ZoomFit.Width => WidthZoom(doc), ZoomFit.Whole => WholeZoom(doc), _ => null };
        ApplyZoom(doc, fitted ?? place.Zoom);
        doc.AutoFitView = place.Fit == ZoomFit.Whole;
        doc.FitsWidth = place.Fit == ZoomFit.Width;
        host.UpdateLayout();

        int row = doc.RowIndexOf(place.Page - 1);
        ScrollToRow(doc, host, scroller, row, height => place.Top * height);
        scroller.ScrollToHorizontalOffset(Math.Max(0, place.Left * scroller.ExtentWidth - scroller.ViewportWidth / 2));
        doc.CurrentPage = FirstInView(doc, host, scroller, row) ?? place.Page;
        doc.Place = place;
        _settling = (doc, _move);
        ViewChanged?.Invoke();
        Settle(doc, _move, row, height => place.Top * height);
    }

    /// <summary>
    /// Después de un salto, WPF arma en segundo plano las páginas cercanas y, si miden distinto de lo que suponía, corre la vista. Se vuelve a
    /// poner en su lugar, salvo que entre medio la persona se haya movido.
    /// </summary>
    /// <param name="across">Lo mismo hacia los lados, si importa.</param>
    private void Settle(DocumentViewModel doc, int move, int row, Func<double, double> inside, Action? across = null, int times = 3) => Dispatcher.InvokeAsync(() =>
    {
        if (move != _move || doc != Current || !doc.IsLoaded || row >= doc.Rows.Count || Host is not { } host || Scroller is not { } scroller) return;
        ScrollToRow(doc, host, scroller, row, inside);
        across?.Invoke();
        PageShown?.Invoke();
        if (times > 1)
        {
            Settle(doc, move, row, inside, across, times - 1);
            return;
        }
        _settling = null;
        KeepPlace(doc);
    }, DispatcherPriority.Background);

    /// <summary>Al desplazar: por dónde va la lectura. Recién abierto o al volver a su pestaña no cuenta hasta que se muestre el lugar guardado.</summary>
    private void KeepPlace(DocumentViewModel doc)
    {
        if (doc.PlaceShown) doc.Place = CapturePlace(doc);
    }

    /// <summary>
    /// Se pasó a otra pestaña. El visor es el mismo para todas y WPF ya le puso el documento nuevo: el lugar del que se deja es el último que se
    /// anotó o, si iba en medio de un salto, su destino.
    /// </summary>
    internal void LeavePlace(DocumentViewModel doc)
    {
        if (IsSettling(doc) && doc.Place is { } going) doc.CurrentPage = going.Page;
        doc.PlaceShown = false;
    }

    /// <summary>Lleva una fila al borde superior del visor, aunque todavía no esté armada.</summary>
    /// <param name="inside">Cuánto de la fila queda arriba del borde, según su alto.</param>
    private static void ScrollToRow(DocumentViewModel doc, ItemsControl host, ScrollViewer scroller, int row, Func<double, double> inside)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            double distance;
            bool shown = false;
            if (ShownArea(host, scroller, row) is { } area)
            {
                distance = area.Top + inside(area.Height);
                shown = true;
            }
            else if (ShownRow(doc, host, scroller, row) is { } near)
            {
                // Todavía no está a la vista: se calcula desde la que sí, con los tamaños conocidos.
                distance = near.Top;
                for (int i = near.Row; i < row; i++) distance += doc.Rows[i].Height + PageViewModel.Gap;
                for (int i = near.Row; i > row; i--) distance -= doc.Rows[i - 1].Height + PageViewModel.Gap;
                distance += inside(doc.Rows[row].Height);
            }
            else break;
            if (Math.Abs(distance) < 0.5) break;
            double before = scroller.VerticalOffset;
            scroller.ScrollToVerticalOffset(Math.Max(0, before + distance));
            host.UpdateLayout();
            if (shown && scroller.VerticalOffset == before) break; // el final del documento
        }
    }

    /// <summary>La fila a la vista más cercana a la que se busca.</summary>
    private static (int Row, double Top)? ShownRow(DocumentViewModel doc, ItemsControl host, ScrollViewer scroller, int around)
    {
        for (int away = 0; away < doc.Rows.Count; away++)
        {
            if (around - away >= 0 && ShownArea(host, scroller, around - away) is { } above) return (around - away, above.Top);
            if (around + away < doc.Rows.Count && ShownArea(host, scroller, around + away) is { } below) return (around + away, below.Top);
        }
        return null;
    }

    /// <summary>La página que cuenta como actual: la primera que pasa del primer tercio de la vista.</summary>
    private static int? FirstInView(DocumentViewModel doc, ItemsControl host, ScrollViewer scroller, int from)
    {
        if (doc.Mode == ViewMode.SinglePage) return null;
        for (int row = Math.Max(0, from); row < doc.Rows.Count && ShownArea(host, scroller, row) is { } area; row++)
        {
            if (area.Top + area.Height > scroller.ViewportHeight / 3) return doc.Rows[row].Pages[0].Number;
        }
        return null;
    }

    /// <summary>
    /// La página que se está leyendo: la primera cuyo borde inferior pasa del primer tercio de la vista. Se mira dónde están las filas y no qué páginas
    /// avisaron que terminaron de cargar: ese aviso llega después de moverse la vista y, si un salto terminaba antes, quedaba anotada una página
    /// anterior a la que se veía. Girar, imprimir o exportar «la página actual» usan este número.
    /// </summary>
    private int? PageInView(DocumentViewModel doc, ItemsControl host, ScrollViewer scroller)
    {
        // Al cambiar de pestaña, el visor puede tener todavía las filas del otro documento.
        if (host.DataContext != doc || !ReferenceEquals(host.ItemsSource, doc.Rows)) return null;
        if (ShownRow(doc, host, scroller, doc.RowIndexOf(doc.CurrentPage - 1)) is not { } shown) return null;
        int row = shown.Row;
        while (row > 0 && ShownArea(host, scroller, row - 1) is not null) row--;
        double threshold = scroller.ViewportHeight / 3;
        for (; row < doc.Rows.Count && ShownArea(host, scroller, row) is { } area; row++)
        {
            if (area.Top + area.Height <= threshold) continue;
            var pages = doc.Rows[row].Pages;
            // En «Dos páginas», la más baja del par puede haber pasado ya.
            return (pages.FirstOrDefault(p => !Elements.TryGetValue(p, out var element) || TopWithin(element, scroller) + element.ActualHeight > threshold) ?? pages[0]).Number;
        }
        return null;
    }

    /// <summary>
    /// Al abrir un documento o volver a su pestaña: el lugar donde se estaba o, la primera vez, encajado al ancho. Las pestañas
    /// comparten el visor, así que cada una tiene que volver a poner el suyo.
    /// </summary>
    internal void ShowLastPlace(DocumentViewModel doc, int attempts = 5)
    {
        if (doc != Current || !doc.IsLoaded) return; // se hará cuando se la mire
        if (Scroller is not { ViewportHeight: > 0 } || Host?.DataContext != doc)
        {
            // Al volver de Inicio, WPF arma el visor de nuevo y todavía no está.
            if (attempts > 0) Dispatcher.InvokeAsync(() => ShowLastPlace(doc, attempts - 1), DispatcherPriority.Loaded);
            return;
        }
        if (doc.Place is { } place && place.IsValid(doc.PageCount)) ShowPlace(doc, place);
        else FitWidth(doc);
        doc.PlaceShown = true;
    }

    /// <summary>
    /// Al cambiar entre claro y oscuro, WPF vuelve a aplicar todos los estilos y la vista queda al comienzo. Se anota el lugar y se repone enseguida.
    /// </summary>
    internal void KeepPlaceThroughTheme()
    {
        if (Current is not { IsLoaded: true, PlaceShown: true } doc) return;
        doc.Place = CapturePlace(doc);
        doc.PlaceShown = false; // mientras tanto, el comienzo no cuenta como lugar
        Dispatcher.InvokeAsync(() => ShowLastPlace(doc), DispatcherPriority.DataBind);
    }
}
