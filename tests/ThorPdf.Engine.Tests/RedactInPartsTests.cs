using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;

namespace ThorPdf.Engine.Tests;

/// <summary>
/// Ocultar en una página con campos fija los de todas las demás, y con fotos grandes lo hace por partes, agregando cada una al final de la misma copia. El resultado debe ser el
/// mismo que de una vez.
/// </summary>
public sealed class RedactInPartsTests
{
    private const int Pages = 14, Side = 700; // 1,5 MB por foto: varias partes con el sitio que se reserva

    /// <summary>Cada página con su foto de ruido, un texto y un campo con su valor; los recursos vienen heredados.</summary>
    private static byte[] Document()
    {
        var noise = new byte[Side * Side * 3];
        var random = new Random(20261229);
        var objects = new List<byte[]>
        {
            MiniPdf.Obj($"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [{string.Join(' ', Enumerable.Range(0, Pages).Select(i => $"{7 + 4 * i} 0 R"))}] /DA (/F1 0 Tf 0 g) /DR << /Font << /F1 3 0 R >> >> >> >>"),
            MiniPdf.Obj($"<< /Type /Pages /Count {Pages} /Kids [{string.Join(' ', Enumerable.Range(0, Pages).Select(i => $"{4 + 4 * i} 0 R"))}] /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> >>"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
        };
        for (int i = 0; i < Pages; i++)
        {
            int n = 4 + 4 * i;
            objects.Add(MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /Contents {n + 1} 0 R /Annots [{n + 3} 0 R] /Resources << /Font << /F1 3 0 R >> /XObject << /Im {n + 2} 0 R >> >> >>"));
            objects.Add(MiniPdf.Stream("", $"q 300 0 0 300 72 400 cm /Im Do Q BT /F1 14 Tf 72 760 Td (Hoja{i + 1}ficticia) Tj ET"));
            random.NextBytes(noise);
            objects.Add(MiniPdf.Stream($"/Type /XObject /Subtype /Image /Width {Side} /Height {Side} /BitsPerComponent 8 /ColorSpace /DeviceRGB", noise));
            string shown = $"Valor{i + 1}inventado";
            objects.Add(MiniPdf.Obj($"<< /Type /Annot /Subtype /Widget /FT /Tx /T (campo{i + 1}) /V ({shown}) /Rect [72 300 300 320] /P {n} 0 R /F 4 /DA (/F1 12 Tf 0 g) >>"));
        }
        return MiniPdf.Build(objects);
    }

    [Fact]
    public void WithLargePictures_TheFormIsFlattenedInParts_AndNothingIsLost()
    {
        byte[] pdf = Document();
        ProcessedDocument done;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(pdf, null));
            Assert.Equal(Pages, e.ListFormFields().Items.Length); // lee todas las páginas, como el panel de formularios
            done = e.Redact(new RedactRequest([new RedactArea(0, 0.05f, 0.05f, 0.6f, 0.15f)]));
            Assert.Equal(Verification.Complete, done.Verification);
            // El documento abierto no cambió, y se puede volver a ocultar sin cerrarlo.
            Assert.Contains("Hoja1ficticia", e.ExtractText(new ExtractTextRequest(0)).Text, StringComparison.Ordinal);
            Assert.Equal(Verification.Complete, e.Redact(new RedactRequest([new RedactArea(3, 0.05f, 0.05f, 0.6f, 0.15f)])).Verification);
        }
        Assert.InRange(done.Pdf.Length, (Pages - 1) * Side * Side * 3 * 9 / 10, pdf.Length + 2_000_000); // cada foto, una sola vez
        using var copy = new PdfEngine();
        Assert.Equal(Pages, copy.Open(new OpenDocumentRequest(done.Pdf, null)).PageCount);
        Assert.Empty(copy.ListFormFields().Items);
        Assert.Equal("", copy.ExtractText(new ExtractTextRequest(0)).Text.Trim());
        for (int i = 1; i < Pages; i++)
        {
            string text = copy.ExtractText(new ExtractTextRequest(i)).Text;
            Assert.Contains($"Hoja{i + 1}ficticia", text, StringComparison.Ordinal);
            Assert.Contains($"Valor{i + 1}inventado", text, StringComparison.Ordinal);
            Assert.Single(copy.GetImages(i));
        }
    }
}
