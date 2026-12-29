using System.Windows;
using ThorPdf.App.Engine;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;

namespace ThorPdf.App.ViewModels;

/// <summary>
/// Con mucho zoom, la página entera se pide en una resolución fija y encima va, nítida, solo la zona que se ve. Antes se pedía entera: una A4 al 800 % eran 217 MB por imagen, y con la
/// pantalla al 150 % ni así salía nítida, porque pasaba el tope del motor. Al desplazarse se ve la página entera, algo borrosa, hasta que llega la zona nueva: nunca un hueco.
/// </summary>
public sealed partial class DocumentViewModel
{
    /// <summary>Hasta aquí la página se pide entera, como siempre: una A4 al 350 % en una pantalla al 100 %.</summary>
    internal const long WholePixels = 12_000_000;

    /// <summary>Lo que se pide de la página entera cuando pasa de ahí: 16 MB, sin importar el zoom.</summary>
    private const long BackgroundPixels = 4_000_000;

    /// <summary>Se pide algo más de lo que se ve, para que un desplazamiento corto no obligue a dibujar; pero no más que esto.</summary>
    private const long DetailPixels = 16_000_000;

    /// <summary>El borde de la página, que le quita un punto por lado a la imagen.</summary>
    private const double Frame = 2;

    /// <summary>Qué parte de una página se ve, de 0 a 1 de la página tal como está en pantalla; null si ninguna. Lo pone la ventana.</summary>
    internal Func<PageViewModel, Rect?>? VisiblePart { get; set; }

    private (double Width, double Height) FullPixels(PageViewModel page) => (page.WidthPt * 96.0 / 72.0 * _zoom * DpiScale, page.HeightPt * 96.0 / 72.0 * _zoom * DpiScale);

    /// <summary>La página ampliada es demasiado grande para pedirla entera.</summary>
    internal bool IsZoomedIn(PageViewModel page)
    {
        var (w, h) = FullPixels(page);
        return w * h > WholePixels || Math.Max(w, h) > Limits.MaxBitmapDimension;
    }

    /// <summary>El zoom con que se pide la página entera. Con mucho zoom es siempre el mismo, así que al cambiarlo no se vuelve a dibujar.</summary>
    private double ImageZoom(PageViewModel page)
    {
        if (!IsZoomedIn(page)) return _zoom;
        var (w, h) = FullPixels(page);
        return Math.Min(_zoom, _zoom * Math.Sqrt(BackgroundPixels / (w * h)));
    }

    /// <summary>Pide la zona que se ve, si falta. Se llama al desplazarse: con la página entera a la vista no hace nada.</summary>
    internal void RequestDetail(PageViewModel page)
    {
        if (page.IsDetailRendering || (page.Detail is null && !IsZoomedIn(page))) return;
        if (Seen(page) is null) page.Detail = null; // no se ve: ocupa hasta 64 MB para nada, aunque la página espere otra imagen
        else if (!IsCurrentImage(page)) return;
        else if (!IsZoomedIn(page)) page.Detail = null; // ya no hace falta
        else if (MissingDetail(page) is not null) _ = DetailLoopAsync(page);
    }

    private Rect? Seen(PageViewModel page) => page.IsRealized && VisiblePart?.Invoke(page) is { Width: > 0, Height: > 0 } seen ? seen : null;

    /// <summary>Lo que se ve y todavía no está nítido.</summary>
    private Rect? MissingDetail(PageViewModel page)
    {
        // Primero la página entera, que es lo que se ve mientras tanto; cuando llega, se vuelve aquí.
        if (_client is null || !IsZoomedIn(page) || !IsCurrentImage(page) || Seen(page) is not { } seen) return null;
        if (page.Detail is { } detail && ReferenceEquals(detail.Whole, page.Image) && Math.Abs(detail.Zoom - _zoom) < 0.001 && detail.Rotation == _rotation && detail.Mode == Reading &&
            detail.Comments == CommentsOnPage && (detail.Seen == seen || Covers(detail.Place, seen))) return null;
        return seen;
    }

    private static bool Covers(Rect place, Rect seen)
    {
        const double Slack = 1e-4; // menos de un píxel de la pantalla
        return place.Left <= seen.Left + Slack && place.Top <= seen.Top + Slack && place.Right >= seen.Right - Slack && place.Bottom >= seen.Bottom - Slack;
    }

    /// <summary>El tamaño de la página ampliada, ya girada, y la zona que se pide de ella.</summary>
    internal static (int Width, int Height, PixelArea Part) PlanDetail(double width, double height, Rect seen)
    {
        double fit = Math.Min(1, Limits.MaxZoomedSide / Math.Max(width, height));
        int w = Math.Max(1, (int)Math.Round(width * fit)), h = Math.Max(1, (int)Math.Round(height * fit));
        double x = seen.X * w, y = seen.Y * h, wide = Math.Max(1, seen.Width * w), tall = Math.Max(1, seen.Height * h);
        // Un cuarto más por cada lado, o lo que quepa en el tope.
        double margin = Math.Clamp((Math.Sqrt(DetailPixels / (wide * tall)) - 1) / 2, 0, 0.25);
        var (left, right) = Side(x - wide * margin, x + wide * (1 + margin), w);
        var (top, bottom) = Side(y - tall * margin, y + tall * (1 + margin), h);
        if ((long)(right - left) * (bottom - top) > Limits.MaxBitmapPixels) bottom = top + Limits.MaxBitmapPixels / (right - left); // más que una pantalla de 8K
        return (w, h, new PixelArea(left, top, right - left, bottom - top));

        static (int From, int To) Side(double from, double to, int size)
        {
            int a = Math.Clamp((int)Math.Floor(from), 0, size - 1);
            return (a, Math.Clamp((int)Math.Ceiling(to), a + 1, Math.Min(size, a + Limits.MaxBitmapDimension)));
        }
    }

    private async Task DetailLoopAsync(PageViewModel page)
    {
        page.IsDetailRendering = true;
        Interlocked.Increment(ref _pendingMainRenders);
        try
        {
            while (MissingDetail(page) is not null)
            {
                await _renderGate.WaitAsync(() => Distance(page), _lifetime.Token);
                try
                {
                    // Se mira de nuevo tras esperar el turno: entre tanto se pudo mover.
                    if (_client is not { IsFaulted: false } client || MissingDetail(page) is not { } seen) break;
                    double zoom = _zoom;
                    int rotation = _rotation;
                    var mode = Reading;
                    var view = CommentsOnPage;
                    var whole = page.Image;
                    var (width, height, part) = PlanDetail((page.DisplayWidth - Frame) * DpiScale, (page.DisplayHeight - Frame) * DpiScale, seen);
                    var (w, h) = rotation % 2 == 1 ? (height, width) : (width, height);
                    LastRender = DateTime.UtcNow;
                    var image = ToBitmapSource(await client.RenderAsync(new RenderPageRequest(page.Index, w, h, rotation, mode, view, part), _lifetime.Token));
                    DetailCount++;
                    // Si la página salió de pantalla o cambió, esta zona ya no es suya.
                    if (Seen(page) is null || !ReferenceEquals(whole, page.Image) || rotation != _rotation || !IsZoomedIn(page)) continue;
                    page.Detail = new PageDetail(image, new Rect(part.Left / (double)width, part.Top / (double)height, part.Width / (double)width, part.Height / (double)height), seen, whole, zoom, rotation, mode, view);
                }
                finally
                {
                    _renderGate.Release();
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or EngineErrorException)
        {
            // Documento cerrado, o una zona que no se pudo dibujar: queda la página entera.
        }
        catch (EngineFaultedException ex)
        {
            MarkEngineStopped(ex.Message);
        }
        finally
        {
            page.IsDetailRendering = false;
            if (Seen(page) is null) page.Detail = null; // se fue de la vista mientras se dibujaba, y nadie más vuelve a mirarla
            Interlocked.Decrement(ref _pendingMainRenders);
        }
    }

    /// <summary>Zonas dibujadas, para las pruebas.</summary>
    internal int DetailCount { get; private set; }
}
