using ThorPdf.Core.Printing;
using Xunit;

namespace ThorPdf.Core.Tests;

/// <summary>Dónde queda cada página en el papel. Las medidas van en puntos: 72 son una pulgada.</summary>
public class PrintLayoutTests
{
    private static readonly (double, double) A4 = (595.28, 841.89), Letter = (612, 792), A3 = (841.89, 1190.55);

    private static PlacedPage One(PrintLayout layout, (double W, double H) paper, (double W, double H) page) => Assert.Single(layout.Place(paper.W, paper.H, [page]));

    [Fact]
    public void ActualSize_IsExact_OnEveryPaper()
    {
        foreach (var paper in new[] { A4, Letter, A3 })
        {
            // 100 mm son 283,46 puntos, sin importar el papel.
            var ruler = One(new PrintLayout(1), paper, (283.4646, 100));
            Assert.Equal((0, 283.4646, 100, false), (ruler.Rotation, ruler.Width, ruler.Height, ruler.Cut));
            var half = One(new PrintLayout(0.5), paper, (283.4646, 100));
            Assert.Equal(141.7323, half.Width, 4);
        }
        // Del mismo tamaño que el papel: queda justo encima, sin correrse.
        Assert.Equal(new PlacedPage(0, 0, 0, A4.Item1, A4.Item2, false), One(new PrintLayout(1), A4, A4));
    }

    [Fact]
    public void ActualSize_Turns_OnlyIfItMust_AndSaysWhatIsCut()
    {
        Assert.Equal(0, One(new PrintLayout(1), A4, (300, 100)).Rotation); // apaisada, pero cabe derecha
        var landscape = One(new PrintLayout(1), A4, (A4.Item2, A4.Item1));
        Assert.Equal((1, 0.0, 0.0, false), (landscape.Rotation, landscape.X, landscape.Y, landscape.Cut));
        Assert.True(One(new PrintLayout(1), A4, A3).Cut);
        Assert.False(One(new PrintLayout(0.7), A4, A3).Cut);
        Assert.True(One(new PrintLayout(1), Letter, A4).Cut); // la A4 es más alta que la carta
        Assert.False(One(new PrintLayout(1), Letter, (612.4, 792.3)).Cut); // solo redondeo
        Assert.False(One(new PrintLayout(), A4, (5000, 9000)).Cut); // ajustada siempre cabe
    }

    /// <summary>Lo de siempre: ajustada, con 6 mm de margen, centrada, y girada si la hoja está al revés.</summary>
    [Fact]
    public void Fitting_IsAsBefore()
    {
        var page = One(new PrintLayout(), Letter, (400, 400));
        Assert.Equal((0, 18.0, 108.0, 576.0, 576.0), (page.Rotation, page.X, page.Y, page.Width, page.Height));
        var turned = One(new PrintLayout(), (600, 800), (800, 600));
        Assert.Equal((1, 564.0, 752.0), (turned.Rotation, turned.Width, turned.Height));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(4, false)]
    [InlineData(6, true)]
    [InlineData(9, false)]
    public void SeveralPerSheet_NeverOverlap_NorLeaveThePaper_AndReadInOrder(int count, bool turned)
    {
        var pages = Enumerable.Repeat<(double, double)>(A4, count).ToArray();
        pages[1] = (A4.Item2, A4.Item1); // una apaisada entre las demás
        var placed = new PrintLayout(PerSheet: count).Place(A4.Item1, A4.Item2, pages);
        Assert.Equal(count, placed.Length);
        Assert.All(placed, p => Assert.Equal(turned ? 1 : 0, p.Rotation));
        Assert.All(placed, p => Assert.True(p.X >= 17.9 && p.Y >= 17.9 && p.X + p.Width <= A4.Item1 - 17.9 && p.Y + p.Height <= A4.Item2 - 17.9, $"{p}"));
        for (int i = 0; i < count; i++)
        {
            for (int j = i + 1; j < count; j++)
            {
                var (a, b) = (placed[i], placed[j]);
                Assert.True(a.X + a.Width <= b.X || b.X + b.Width <= a.X || a.Y + a.Height <= b.Y || b.Y + b.Height <= a.Y, $"La {i + 1} y la {j + 1} se tapan.");
            }
        }
        // Con la hoja en la mano, como se lee: de izquierda a derecha y de arriba abajo.
        var centers = placed.Select(p => (X: p.X + p.Width / 2, Y: p.Y + p.Height / 2)).Select(c => turned ? (X: c.Y, Y: A4.Item1 - c.X) : c).ToArray();
        for (int i = 1; i < count; i++) Assert.True(centers[i].Y > centers[i - 1].Y + 1 || centers[i].X > centers[i - 1].X + 1, $"La {i + 1} no sigue a la {i}.");
        // Y no se achican de más: la hoja se aprovecha.
        Assert.True(placed[0].Width * placed[0].Height * count > A4.Item1 * A4.Item2 * 0.55, $"{placed[0]}");
    }

    [Fact]
    public void TheLastSheet_MayHaveFewer()
    {
        var layout = new PrintLayout(PerSheet: 4);
        Assert.Equal([0, 1, 1, 2], new[] { 0, 1, 4, 5 }.Select(layout.SheetsFor));
        Assert.Equal(3, layout.Place(595, 842, [A4, A4, A4]).Length);
        Assert.Empty(layout.Place(595, 842, []));
    }
}
