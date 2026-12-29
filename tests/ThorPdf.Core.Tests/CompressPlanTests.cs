using ThorPdf.Core.Imaging;
using ThorPdf.Core.Ipc;
using Xunit;

namespace ThorPdf.Core.Tests;

public class CompressPlanTests
{
    /// <summary>Pedir más compresión prueba también todo lo que se prueba al pedir menos: por eso no puede salir más pesado.</summary>
    [Fact]
    public void AskingForMore_TriesEverythingThatAskingForLessTries()
    {
        CompressRequest[] before = [];
        foreach (var step in CompressPlan.Steps)
        {
            var ladder = CompressPlan.Ladder(step with { MaxBytes = 1000 });
            Assert.Subset(new HashSet<CompressRequest>(ladder), new HashSet<CompressRequest>(before));
            Assert.Equal(step, ladder[^1]);
            before = ladder;
        }
        Assert.Equal(CompressPlan.Steps, before);
    }

    [Theory]
    [InlineData(50, 20, 7)]
    [InlineData(600, 95, 1)]
    [InlineData(150, 80, 2)] // 200/85 y lo pedido
    [InlineData(72, 95, 1)]
    public void Ladder_NeverGoesBelowWhatWasAsked(int dpi, int quality, int count)
    {
        var ladder = CompressPlan.Ladder(new CompressRequest(dpi, quality));
        Assert.Equal(count, ladder.Length);
        Assert.All(ladder, r => Assert.True(r.MaxDpi >= dpi && r.Quality >= quality && !r.Again && r.MaxBytes == 0));
    }

    /// <summary>El sitio se pide por lo que medirá el resultado: contar las fotos viejas y las nuevas no cabía con cientos de MB.</summary>
    [Fact]
    public void TheRoomForTheResult_DoesNotCountWhatIsReplaced()
    {
        (byte[], byte[])[] changes = [(new byte[100], new byte[5_000]), (new byte[50], new byte[2_000])];
        long all = ThorPdf.Core.Pdf.ImageStreams.Room(1_000_000, 0, changes), real = ThorPdf.Core.Pdf.ImageStreams.Room(1_000_000, 900_000, changes);
        Assert.Equal(900_000, all - real);
        Assert.InRange(real, 100_000 + 7_150, 100_000 + 7_150 + 1_000);
    }

    [Fact]
    public void Steps_GoFromBestToWorst()
    {
        for (int i = 1; i < CompressPlan.Steps.Length; i++)
        {
            Assert.True(CompressPlan.Steps[i].MaxDpi < CompressPlan.Steps[i - 1].MaxDpi && CompressPlan.Steps[i].Quality < CompressPlan.Steps[i - 1].Quality);
        }
    }
}
