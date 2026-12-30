using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ThorPdf.Core.Comparison;

namespace ThorPdf.App;

/// <summary>Moverse por los dos documentos: juntos o cada uno por su lado, por número de página, hasta un cambio y de cerca.</summary>
public sealed partial class ComparisonWindow
{
    /// <summary>El documento que movió la persona. El otro lo sigue; sin esto se empujarían entre los dos.</summary>
    private PageArea? _leader;
    private double _ratio = 1;
    private bool _zooming, _placing, _aligning;

    /// <summary>Qué lugar de uno va con cada lugar del otro. Es del texto del resultado que se muestra, y no del que se leyó primero: al mirar las páginas, ese texto se rehace.</summary>
    private PlaceMap? _map;
    private (ComparedText Old, ComparedText New)? _mapped;

    /// <summary>La persona eligió cómo se mueven juntos: ya no se propone otra manera.</summary>
    private bool _modeChosen, _suggesting;

    internal TogetherMode Mode => ModeBox.SelectedIndex == 1 ? TogetherMode.ByContent : TogetherMode.ByPage;

    private void InitTogether()
    {
        foreach (var side in new[] { _old, _new })
        {
            var (area, other) = (side.Area, side == _old ? _new : _old);
            area.PreviewMouseWheel += (_, _) => _leader = area;
            area.PreviewMouseDown += (_, _) => _leader = area;
            area.PreviewKeyDown += (_, _) => _leader = area;
            area.PreviewTouchDown += (_, _) => _leader = area;
            area.Scrolled += () => Moved(area);
            area.Viewer.ViewChanged += () => ZoomTogether(side, other);
            side.Pages.Asked += page =>
            {
                _leader = area;
                area.Viewer.GoToPage(page);
            };
        }
    }

    // ---------------------------------------------------------------- Mover juntos

    private void Moved(PageArea area)
    {
        if (_placing || _leader is null || Together.IsChecked != true) return;
        if (_leader == area) Align();
        // Al que sigue lo movió WPF, que termina de armar sus páginas después de colocarlo: vuelve a su lugar.
        else AlignLater();
    }

    private void AlignLater()
    {
        if (_aligning) return;
        _aligning = true;
        Dispatcher.InvokeAsync(() =>
        {
            _aligning = false;
            Align();
        }, DispatcherPriority.Background);
    }

    /// <summary>Lleva el otro documento al lugar que corresponde a lo que muestra el que se movió. Siempre desde ese lugar, y no sumando lo recorrido: un error no se arrastra.</summary>
    private void Align()
    {
        if (_placing || _leader is not { } area || Together.IsChecked != true) return;
        var (side, other) = _old.Area == area ? (_old, _new) : (_new, _old);
        if (other.Document is not { IsLoaded: true } || area.Viewer.Scroller is not { } scroller) return;
        // Se alinean por lo que está a un tercio de la altura, que es donde se lee.
        double eye = scroller.ViewportHeight / 3;
        if (area.Viewer.PointAt(eye) is not { } point) return;
        var (page, part) = Partner(side, point.Page, point.Part);
        _placing = true;
        try { other.Area.Viewer.PutAt(page, part, eye, settle: false, area.Viewer.AcrossAt(point.Page)); }
        finally { _placing = false; }
    }

    /// <summary>Qué parte del otro documento va con esta. Mientras no se han comparado, la misma página.</summary>
    internal (int Page, double Part) Partner(ComparisonSide side, int page, double part)
    {
        if (_map is { } map) return map.Find(page, part, fromOld: side == _old, Mode);
        int last = (side == _old ? _new : _old).Document!.PageCount - 1;
        return page <= last ? (page, part) : (last, 1);
    }

    /// <summary>Prepara el mapa del resultado que se va a mostrar. Los filtros usan el mismo: solo sacan cambios de la lista.</summary>
    private async Task MapAsync(ComparisonResult result, CancellationToken ct)
    {
        if (_mapped is { } known && ReferenceEquals(known.Old, result.Old) && ReferenceEquals(known.New, result.New)) return;
        float[] old = [.. _old.Sizes.Select(s => s.H)], @new = [.. _new.Sizes.Select(s => s.H)];
        _map = await Task.Run(() => new PlaceMap(result, old, @new), ct);
        _mapped = (result.Old, result.New);
        if (_modeChosen) return;
        _suggesting = true;
        ModeBox.SelectedIndex = _map.Suggested == TogetherMode.ByContent ? 1 : 0;
        _suggesting = false;
    }

    private void Together_Click(object sender, RoutedEventArgs e)
    {
        ModeBox.IsEnabled = Together.IsChecked == true;
        AlignLater(); // al volver a moverse juntos, desde lo último que se movió
    }

    private void Mode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suggesting || !IsLoaded) return;
        _modeChosen = true;
        AlignLater();
    }

    // ---------------------------------------------------------------- Ir a un cambio

    /// <summary>Deja el cambio en el centro de los dos documentos, sin tocar el zoom.</summary>
    internal void GoTo(ChangeEntry entry)
    {
        _leader = null; // los dos van a su lugar exacto; ninguno sigue al otro
        foreach (var side in new[] { _old, _new })
        {
            if (side.Marks?.Place(entry) is not { } place || side.Document is not { } doc || side.Area.Viewer.Scroller is not { } scroller) continue;
            double view = scroller.ViewportHeight, tall = place.H * doc.Pages[place.Page].DisplayHeight;
            // Lo que casi no cabe se muestra desde su comienzo.
            var (part, y) = tall > view * 0.7 ? (place.Y, view * 0.15) : (place.Y + place.H / 2, view / 2);
            side.Area.Viewer.PutAt(place.Page, part, y, settle: true, place.X + place.W / 2);
        }
    }

    private void Changes_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && Selected is { } entry && ItemsControl.ContainerFromElement(Changes, (DependencyObject)e.OriginalSource) is ListBoxItem) GoTo(entry);
    }

    private void Changes_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Selected is not { } entry) return;
        e.Handled = true;
        GoTo(entry);
    }

    // ---------------------------------------------------------------- Zoom

    /// <summary>Lo que se veía antes de «Ver de cerca».</summary>
    private sealed record Before(ChangeEntry Entry, double OldZoom, double NewZoom, (int Page, double Part)? OldPlace, (int Page, double Part)? NewPlace);

    private Before? _before;

    internal bool IsClose => _before is not null;

    private void Close_Click(object sender, RoutedEventArgs e) => LookClosely(_before is null);

    /// <summary>Amplía los dos documentos en el cambio elegido y, al apagarlo, vuelve al zoom que había y al mismo lugar.</summary>
    internal void LookClosely(bool on)
    {
        if (_old.Document is { IsLoaded: true } a && _new.Document is { IsLoaded: true } b)
        {
            if (on && _before is null && Selected is { } entry)
            {
                _before = new Before(entry, a.Zoom, b.Zoom, Eye(_old), Eye(_new));
                SetZooms(a.Zoom * Closer(entry), b.Zoom * Closer(entry));
                GoTo(entry);
            }
            else if (!on && _before is { } before)
            {
                _before = null;
                SetZooms(before.OldZoom, before.NewZoom);
                // Si entretanto se pasó a otro cambio, se queda en ese.
                if (Selected is { } now && now != before.Entry) GoTo(now);
                else foreach (var (side, place) in new[] { (_old, before.OldPlace), (_new, before.NewPlace) })
                {
                    if (place is { } was && side.Area.Viewer.Scroller is { } scroller) side.Area.Viewer.PutAt(was.Page, was.Part, scroller.ViewportHeight / 3, settle: true, 0.5);
                }
            }
        }
        CloseButton.IsChecked = _before is not null;

        static (int, double)? Eye(ComparisonSide side) => side.Area.Viewer.Scroller is { } scroller ? side.Area.Viewer.PointAt(scroller.ViewportHeight / 3) : null;
    }

    /// <summary>Cuánto acercarse: que el cambio se lea con comodidad y quepa a lo ancho. Una palabra suelta, no más de cuatro veces.</summary>
    private double Closer(ChangeEntry entry)
    {
        double most = 4;
        foreach (var side in new[] { _old, _new })
        {
            if (side.Marks?.Place(entry) is not { } place || side.Document is not { } doc || side.Area.Viewer.Scroller is not { } scroller) continue;
            double wide = place.W * doc.Pages[place.Page].DisplayWidth, tall = place.H * doc.Pages[place.Page].DisplayHeight;
            most = Math.Min(most, Math.Min(scroller.ViewportWidth * 0.8 / Math.Max(1, wide), scroller.ViewportHeight * 0.8 / Math.Max(1, tall)));
        }
        return Math.Max(1.5, most);
    }

    private void SetZooms(double old, double @new)
    {
        _zooming = true;
        try
        {
            _old.Area.Viewer.SetZoom(_ => old);
            _new.Area.Viewer.SetZoom(_ => @new);
        }
        finally { _zooming = false; }
    }

    /// <summary>La persona eligió otro zoom: ese es el que vale, y ya no hay a cuál volver.</summary>
    private void KeepThisZoom()
    {
        _before = null;
        CloseButton.IsChecked = false;
    }

    private void FitBoth()
    {
        KeepThisZoom();
        _zooming = true;
        try
        {
            foreach (var side in new[] { _old, _new }) if (side.Document is { } doc) side.Area.Viewer.FitWidth(doc);
        }
        finally { _zooming = false; }
        if (_old.Document is { } a && _new.Document is { } b) _ratio = b.Zoom / a.Zoom;
        AlignLater();
    }

    private void Zoom(double by) => _old.Area.Viewer.SetZoom(d => d.Zoom * by);

    /// <summary>Al ampliar uno, el otro también, conservando la proporción entre los dos.</summary>
    private void ZoomTogether(ComparisonSide side, ComparisonSide other)
    {
        if (_zooming || other.Document is not { IsLoaded: true } || side.Document is not { } doc) return;
        KeepThisZoom();
        _zooming = true;
        try { other.Area.Viewer.SetZoom(_ => side == _old ? doc.Zoom * _ratio : doc.Zoom / _ratio); }
        finally { _zooming = false; }
        AlignLater();
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Zoom(1.25);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Zoom(0.8);

    private void FitWidth_Click(object sender, RoutedEventArgs e) => FitBoth();
}
