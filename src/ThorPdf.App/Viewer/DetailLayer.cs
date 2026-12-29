using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ThorPdf.Core.Ipc;

namespace ThorPdf.App;

/// <summary>La zona nítida de una página con mucho zoom, y con qué se dibujó.</summary>
/// <param name="Place">Su lugar, de 0 a 1 de la página tal como se ve.</param>
/// <param name="Seen">Lo que se veía al pedirla.</param>
/// <param name="Whole">La imagen de la página entera que tiene debajo: si llegó otra, la página cambió y la zona ya no sirve.</param>
public sealed record PageDetail(BitmapSource Image, Rect Place, Rect Seen, ImageSource? Whole, double Zoom, int Rotation, ReadingMode Mode, CommentView Comments);

/// <summary>Dibuja la zona nítida encima de la página entera, que con mucho zoom se pide en menos resolución. Un solo elemento, sin más diseño que calcular.</summary>
internal sealed class DetailLayer : FrameworkElement
{
    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(nameof(Detail), typeof(PageDetail), typeof(DetailLayer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public DetailLayer()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    public PageDetail? Detail
    {
        get => (PageDetail?)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (Detail is not { } detail) return;
        var at = detail.Place;
        drawingContext.DrawImage(detail.Image, new Rect(at.X * ActualWidth, at.Y * ActualHeight, at.Width * ActualWidth, at.Height * ActualHeight));
    }
}
