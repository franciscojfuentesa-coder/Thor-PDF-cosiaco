using ThorPdf.App.ViewModels;

namespace ThorPdf.App;

/// <summary>Un punto exacto de una página: saber cuál se ve a cierta altura, y poner uno ahí. Con esto dos visores se mueven juntos.</summary>
internal sealed partial class PageViewer
{
    /// <summary>La página que se ve a esa altura del visor, y a qué parte de ella corresponde (0 = su borde superior, 1 = el inferior).</summary>
    internal (int Page, double Part)? PointAt(double y)
    {
        if (Current is not { IsLoaded: true } doc || Host is not { } host || Scroller is not { ViewportHeight: > 0 } scroller) return null;
        if (ShownRow(doc, host, scroller, doc.RowIndexOf(doc.CurrentPage - 1)) is not { } shown) return null;
        int row = shown.Row;
        while (row > 0 && ShownArea(host, scroller, row) is { } here && here.Top > y && ShownArea(host, scroller, row - 1) is not null) row--;
        while (row + 1 < doc.Rows.Count && ShownArea(host, scroller, row) is { } here && here.Top + here.Height < y && ShownArea(host, scroller, row + 1) is not null) row++;
        return ShownArea(host, scroller, row) is { } area ? (doc.Rows[row].Pages[0].Index, (y - area.Top) / area.Height) : null;
    }

    /// <summary>Pone un punto de una página a cierta altura del visor, en el acto.</summary>
    /// <param name="settle">Es un salto: se vuelve a colocar cuando WPF termina de armar las páginas cercanas.</param>
    internal void PutAt(int page, double part, double y, bool settle)
    {
        if (Current is not { IsLoaded: true } doc || page < 0 || page >= doc.PageCount || Host is not { } host || Scroller is not { ViewportHeight: > 0 } scroller) return;
        StopGlide();
        int move = ++_move, row = doc.RowIndexOf(page);
        _settling = null;
        double Inside(double height) => part * height - y;
        ScrollToRow(doc, host, scroller, row, Inside);
        if (!settle) return;
        doc.CurrentPage = page + 1;
        _settling = (doc, move);
        Settle(doc, move, row, Inside);
    }
}
