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
    /// <param name="across">Qué parte de la página queda en el centro hacia los lados; null, donde esté.</param>
    internal void PutAt(int page, double part, double y, bool settle, double? across = null)
    {
        if (Current is not { IsLoaded: true } doc || page < 0 || page >= doc.PageCount || Host is not { } host || Scroller is not { ViewportHeight: > 0 } scroller) return;
        StopGlide();
        int move = ++_move, row = doc.RowIndexOf(page);
        _settling = null;
        double Inside(double height) => part * height - y;
        ScrollToRow(doc, host, scroller, row, Inside);
        if (across is { } middle) PutAcross(page, middle);
        if (!settle) return;
        doc.CurrentPage = page + 1;
        _settling = (doc, move);
        Settle(doc, move, row, Inside, across is { } side ? () => PutAcross(page, side) : null);
    }

    /// <summary>La parte de una página, de lado a lado, que está en el centro del visor. Null si no está armada.</summary>
    internal double? AcrossAt(int page)
    {
        if (Current is not { IsLoaded: true } doc || page < 0 || page >= doc.PageCount || Host is not { } host || Scroller is not { } scroller) return null;
        double width = doc.Pages[page].DisplayWidth;
        return width > 0 && RowCenter(host, scroller, doc.RowIndexOf(page)) is { } axis ? 0.5 + (scroller.ViewportWidth / 2 - axis) / width : null;
    }

    /// <summary>Deja esa parte de la página en el centro, hacia los lados. Si la página cabe entera no hay nada que mover.</summary>
    internal void PutAcross(int page, double part)
    {
        if (AcrossAt(page) is not { } now || Current is not { } doc || Scroller is not { } scroller) return;
        double off = (part - now) * doc.Pages[page].DisplayWidth;
        if (Math.Abs(off) >= 0.5) scroller.ScrollToHorizontalOffset(Math.Max(0, scroller.HorizontalOffset + off));
    }
}
