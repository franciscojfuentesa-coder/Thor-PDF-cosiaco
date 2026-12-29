using System.Text;
using System.Text.RegularExpressions;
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
    /// <param name="layerPage">La que tiene una capa, o ninguna.</param>
    private static byte[] Document(int side = Side, int layerPage = -1)
    {
        var noise = new byte[side * side * 3];
        var random = new Random(20261229);
        var objects = new List<byte[]>
        {
            MiniPdf.Obj($"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [{string.Join(' ', Enumerable.Range(0, Pages).Select(i => $"{7 + 4 * i} 0 R"))}] /DA (/F1 0 Tf 0 g) /DR << /Font << /F1 3 0 R >> >> >> {(layerPage < 0 ? "" : $"/OCProperties << /OCGs [{4 + 4 * Pages} 0 R] /D << /OFF [{4 + 4 * Pages} 0 R] >> >>")} >>"),
            MiniPdf.Obj($"<< /Type /Pages /Count {Pages} /Kids [{string.Join(' ', Enumerable.Range(0, Pages).Select(i => $"{4 + 4 * i} 0 R"))}] /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> >>"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
        };
        for (int i = 0; i < Pages; i++)
        {
            int n = 4 + 4 * i;
            objects.Add(MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /Contents {n + 1} 0 R /Annots [{n + 3} 0 R] /Resources << /Font << /F1 3 0 R >> /XObject << /Im {n + 2} 0 R >> {(i == layerPage ? $"/Properties << /MC0 {4 + 4 * Pages} 0 R >>" : "")} >> >>"));
            objects.Add(MiniPdf.Stream("", (i == layerPage ? "/OC /MC0 BDC EMC " : "") + $"q 300 0 0 300 72 400 cm /Im Do Q BT /F1 14 Tf 72 760 Td (Hoja{i + 1}ficticia) Tj ET"));
            random.NextBytes(noise);
            objects.Add(MiniPdf.Stream($"/Type /XObject /Subtype /Image /Width {side} /Height {side} /BitsPerComponent 8 /ColorSpace /DeviceRGB", noise));
            string shown = $"Valor{i + 1}inventado";
            objects.Add(MiniPdf.Obj($"<< /Type /Annot /Subtype /Widget /FT /Tx /T (campo{i + 1}) /V ({shown}) /Rect [72 300 300 320] /P {n} 0 R /F 4 /DA (/F1 12 Tf 0 g) >>"));
        }
        if (layerPage >= 0) objects.Add(MiniPdf.Obj("<< /Type /OCG /Name (Capa ficticia) >>"));
        return MiniPdf.Build(objects);
    }

    /// <summary>
    /// El motor puede haberse reiniciado y no haber mostrado todavía el formulario. Muchos no traen dibujado lo escrito en sus campos, y al fijarlos desaparecía sin aviso.
    /// </summary>
    [Theory]
    [InlineData("ocultar")]
    [InlineData("fijar")]
    [InlineData("fijar con capas")]
    public void ValuesWithoutTheirDrawing_AreKept_EvenIfTheFormWasNeverShown(string how)
    {
        byte[] pdf = Document(side: 40, layerPage: how == "fijar con capas" ? 5 : -1), made;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(pdf, null));
            made = how == "ocultar" ? e.Redact(new RedactRequest([new RedactArea(0, 0.05f, 0.05f, 0.6f, 0.15f)])).Pdf
                : e.Sanitize(new SanitizeRequest(RemoveComments: false, KeepOutline: true, FormCleanup.Flatten, RasterizeLayerPages: how == "fijar con capas")).Pdf;
            Assert.Equal(Pages, e.ListFormFields().Items.Length); // el documento abierto conserva su formulario
        }
        using var copy = new PdfEngine();
        copy.Open(new OpenDocumentRequest(made, null));
        Assert.Empty(copy.ListFormFields().Items);
        for (int i = how == "ocultar" ? 1 : 0; i < Pages; i++)
        {
            if (how == "fijar con capas" && i == 5) continue; // es una imagen
            Assert.Contains($"Valor{i + 1}inventado", copy.ExtractText(new ExtractTextRequest(i)).Text, StringComparison.Ordinal);
        }
    }

    /// <summary>Lo mismo al armar un documento nuevo con páginas del abierto y de otro, y al comprimir: el resultado lleva su formulario, y el valor tiene que verse también en un lector que no lo dibuje.</summary>
    [Fact]
    public void ValuesWithoutTheirDrawing_AreSeen_InANewDocument()
    {
        // La letra de los campos la da el formulario del documento, como en la mayoría: sin él, ningún lector sabría cómo dibujarlos.
        const string Style = "/DA (/F1 12 Tf 0 g)";
        byte[] pdf = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(Document(side: 40)).Replace(Style, new string(' ', Style.Length), StringComparison.Ordinal)), joined, small;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(pdf, null));
            Assert.Equal(1, e.LoadSource(new OpenDocumentRequest(pdf, null)).SourceId);
            joined = e.BuildDocument(new BuildDocumentRequest([new PagePick(0, 2, 0), new PagePick(1, 3, 0)]));
            small = e.Compress(new CompressRequest(72, 50)).Pdf;
            Assert.Equal(Pages, e.ListFormFields().Items.Length);
        }
        // Mirar la página no basta: PDFium dibuja por su cuenta un campo sin dibujo, y otros lectores no (con Poppler quedaba vacío).
        Assert.Equal(2, Regex.Count(Encoding.Latin1.GetString(QpdfDump.Uncompressed(joined)), "/AP ?<<"));
        Assert.Equal(Pages, Regex.Count(Encoding.Latin1.GetString(QpdfDump.Uncompressed(small)), "/AP ?<<"));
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
