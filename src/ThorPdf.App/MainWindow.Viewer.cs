using System.Windows;
using System.Windows.Controls;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Reading;

namespace ThorPdf.App;

/// <summary>El visor de las pestañas, visto desde la ventana.</summary>
public partial class MainWindow
{
    private PageViewer CreateViewer()
    {
        var viewer = new PageViewer(Dispatcher, GetPagesHost, () => Current);
        viewer.Moving += CancelGestures;
        viewer.ViewChanged += UpdateToolbar;
        viewer.PageShown += UpdatePageBox;
        return viewer;
    }

    private ItemsControl? GetPagesHost() => Tabs is null ? null : FindDescendant<ItemsControl>(Tabs, "PagesHost");

    private ScrollViewer? GetScroller() => _viewer.Scroller;

    internal ReadingPlace? CapturePlace(DocumentViewModel doc) => _viewer.CapturePlace(doc);

    internal int? Nearness(PageViewModel page) => _viewer.Nearness(page);

    /// <param name="top">Posición vertical relativa dentro de la página (0 = borde superior). Si es mayor que 0, se deja a un tercio de la vista.</param>
    internal void GoToPage(int pageNumber, double top = 0) => _viewer.GoToPage(pageNumber, top);

    private void ShowPlace(DocumentViewModel doc, ReadingPlace place) => _viewer.ShowPlace(doc, place);

    private void ShowLastPlace(DocumentViewModel doc) => _viewer.ShowLastPlace(doc);

    private void LeavePlace(DocumentViewModel doc) => _viewer.LeavePlace(doc);

    private void FitWhole(DocumentViewModel doc) => _viewer.FitWhole(doc);

    private void FitWidth(DocumentViewModel doc) => _viewer.FitWidth(doc);

    private void SetZoom(Func<DocumentViewModel, double> zoom) => _viewer.SetZoom(zoom);

    internal bool IsGliding => _viewer.IsGliding;

    private void StopGlide() => _viewer.StopGlide();

    /// <summary>Las pruebas simulan aquí «Mostrar animaciones en Windows».</summary>
    internal static Func<bool>? AnimationsAllowed { get => PageViewer.AnimationsAllowed; set => PageViewer.AnimationsAllowed = value; }

    internal static double WheelDistance(int delta, int lines, double viewport) => PageViewer.WheelDistance(delta, lines, viewport);
}
