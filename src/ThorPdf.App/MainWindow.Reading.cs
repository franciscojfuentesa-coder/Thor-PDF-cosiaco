using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Reading;

namespace ThorPdf.App;

/// <summary>
/// Dónde va la lectura (THOR PDF 1.3.7): guardar y recuperar el lugar exacto de cada documento, volver atrás y adelante, y el
/// desplazamiento suave opcional.
/// </summary>
public partial class MainWindow
{
    // ---------------------------------------------------------------- Lugar de lectura

    /// <summary>
    /// Un pincel del tema de Windows, solo para enterarse de que cambió, lo haya pedido THOR o Windows. Avisa apenas cambia el tema, antes de que la
    /// ventana se vuelva a colocar.
    /// </summary>
    private static readonly DependencyProperty ThemeMarkProperty = DependencyProperty.Register("ThemeMark", typeof(object), typeof(MainWindow),
        new PropertyMetadata(null, (d, _) => ((MainWindow)d)._viewer?.KeepPlaceThroughTheme()));

    private void WatchTheme() => SetResourceReference(ThemeMarkProperty, "TextFillColorPrimaryBrush");

    /// <summary>Anota en los recientes por dónde iba la lectura, si se recuerdan y el archivo sigue siendo el que se leyó.</summary>
    private void RememberPlaces(params IEnumerable<DocumentViewModel> documents)
    {
        if (_memoryTestRunning) return;
        RecentFiles.SavePlaces([.. documents.Select(d => (d.FilePath, Place: CapturePlace(d), Stamp: d.KnownStamp)).Where(d => d.Place is not null && d.Stamp is not null)
            .Select(d => (d.FilePath, d.Place!, d.Stamp!.Value))]);
    }

    // ---------------------------------------------------------------- Atrás y adelante

    /// <summary>Un salto: deja anotado de dónde se vino, para volver con «Atrás».</summary>
    /// <param name="series">Saltos seguidos que cuentan como uno solo (F3 sobre la misma búsqueda).</param>
    internal void JumpTo(int pageNumber, double top = 0, object? series = null)
    {
        if (Current is not { IsLoaded: true } doc || GetScroller() is not { } scroller) return;
        var start = CapturePlace(doc);
        GoToPage(pageNumber, top);
        if (start is null) return;
        var target = doc.Pages[Math.Clamp(pageNumber, 1, doc.PageCount) - 1];
        int page = doc.Mode == ViewMode.SinglePage ? target.Number : doc.Rows[doc.RowIndexOf(target.Index)].Pages[0].Number;
        double inside = top > 0 ? top - scroller.ViewportHeight / 3 / target.DisplayHeight : 0;
        if (doc.History.Jump(start, start with { Page = page, Top = inside }, series)) ShowHistoryButtons();
    }

    /// <summary>«Atrás» y «Adelante» aparecen en la barra de página recién cuando hay adónde volver.</summary>
    private void ShowHistoryButtons()
    {
        var shown = Current is { History: { } history } && (history.CanGoBack || history.CanGoForward) ? Visibility.Visible : Visibility.Collapsed;
        if (PageBarBack.Visibility != shown)
        {
            PageBarBack.Visibility = PageBarForward.Visibility = shown;
            PlacePageBar(); // con el panel abierto en una ventana angosta ya no hay más sitio hacia la derecha: su tamaño no cambia y nadie la correría
        }
        CommandManager.InvalidateRequerySuggested();
    }

    private void Back_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = Current is { IsLoaded: true, History.CanGoBack: true };
    private void Forward_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = Current is { IsLoaded: true, History.CanGoForward: true };
    private void Back_Executed(object sender, ExecutedRoutedEventArgs e) => Travel(forward: false);
    private void Forward_Executed(object sender, ExecutedRoutedEventArgs e) => Travel(forward: true);

    /// <summary>Vuelve al lugar, la página y el zoom. El modo de vista y el giro que se eligieron después se conservan.</summary>
    internal bool Travel(bool forward)
    {
        if (Current is not { IsLoaded: true } doc || CapturePlace(doc) is not { } now) return false;
        if ((forward ? doc.History.GoForward(now) : doc.History.GoBack(now)) is not { } place) return false;
        bool sameView = place.Mode == now.Mode && place.Rotation == now.Rotation;
        ShowPlace(doc, sameView ? place with { Page = Math.Min(place.Page, doc.PageCount) }
            : now with { Page = Math.Min(place.Page, doc.PageCount), Top = place.Top });
        StatusText.Text = forward ? L.F($"Adelante: página {doc.CurrentPage}.") : L.F($"Atrás: página {doc.CurrentPage}.");
        FocusViewer();
        ShowHistoryButtons();
        return true;
    }

    /// <summary>Los botones laterales del mouse, como en un navegador.</summary>
    internal bool HandleSideButton(MouseButton button)
    {
        if (button is not (MouseButton.XButton1 or MouseButton.XButton2)) return false;
        if (Current is { IsLoaded: true }) Travel(forward: button == MouseButton.XButton2);
        return true;
    }

    // ---------------------------------------------------------------- Desplazamiento suave

}
