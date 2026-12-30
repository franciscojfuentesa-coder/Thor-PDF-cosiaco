using System.Globalization;
using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;

namespace ThorPdf.Engine.Tests;

/// <summary>Las falsas ocultaciones más comunes: lo que parece tapado y sigue en el archivo. Y lo que no lo es, que no debe dar alarma.</summary>
public class HiddenContentTests
{
    /// <summary>Una hoja de 595 × 842. F1 es Helvetica; OC1, una capa apagada; Im, una foto con ruido, y Liso, una de un solo color.</summary>
    private static byte[] Page(string content, string annots = "", string page = "") => MiniPdf.Build(
    [
        MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [6 0 R] /D << /OFF [6 0 R] /Order [6 0 R] >> >> >>"),
        MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
        MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> /Properties << /OC1 6 0 R >> " +
                    $"/XObject << /Im 7 0 R /Liso 8 0 R /Caja 9 0 R >> >> /Annots [{annots}] {page} >>"),
        MiniPdf.Stream("", content),
        MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
        MiniPdf.Obj("<< /Type /OCG /Name (Oculta) >>"),
        MiniPdf.Stream("/Type /XObject /Subtype /Image /Width 60 /Height 60 /ColorSpace /DeviceGray /BitsPerComponent 8", [.. Enumerable.Range(0, 3600).Select(i => (byte)(i * 7919 % 251))]),
        MiniPdf.Stream("/Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 8", [240, 240, 240, 240]),
        MiniPdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 300 30]", "0 g 0 0 300 30 re f"),
    ]);

    private static string Text(int x, int y, string text, int size = 14) => $"BT /F1 {size} Tf {x} {y} Td ({text}) Tj ET\n";

    private static string Annot(string subtype, string more) => $"<< /Type /Annot /Subtype /{subtype} /Rect [60 690 360 720] /F 4 {more} >>";

    private static HiddenContent Find(byte[] pdf)
    {
        using var engine = new PdfEngine();
        engine.Open(new OpenDocumentRequest(pdf, null));
        return MessageCodec.DecodeHiddenContent(MessageCodec.Encode(engine.FindHiddenContent(0)));
    }

    private static string Say(HiddenContent found) => string.Join(" | ", found.Items.Select(i => $"{i.Reason}: {i.Text}"));

    [Theory]
    [InlineData("rectángulo negro", HiddenReason.Covered, "{0}0 g 60 690 300 30 re f\n")]
    [InlineData("rectángulo blanco", HiddenReason.Covered, "{0}1 g 60 690 300 30 re f\n")]
    [InlineData("forma irregular", HiddenReason.Covered, "{0}0 g 60 690 m 360 690 l 380 730 l 200 760 l 50 730 l f\n")]
    [InlineData("rectángulo dentro de otro objeto", HiddenReason.Covered, "{0}q 1 0 0 1 60 690 cm /Caja Do Q\n")]
    [InlineData("foto encima", HiddenReason.Covered, "{0}q 300 0 0 30 60 690 cm /Liso Do Q\n")]
    [InlineData("del color del papel", HiddenReason.SameColor, "1 g\n{0}0 g\n")]
    [InlineData("negro sobre negro", HiddenReason.SameColor, "0 g 60 690 300 30 re f\n{0}")]
    [InlineData("capa apagada", HiddenReason.SameColor, "/OC /OC1 BDC\n{0}EMC\n")]
    [InlineData("transparente", HiddenReason.Invisible, "3 Tr\n{0}0 Tr\n")]
    [InlineData("recortado", HiddenReason.OffPage, "q 60 100 200 200 re W n\n{0}Q\n")]
    public void WhatWasOnlyCovered_IsFound(string how, HiddenReason reason, string content)
    {
        var found = Find(Page(Text(72, 500, "Visible") + string.Format(CultureInfo.InvariantCulture, content, Text(72, 700, "SECRETO 7731"))));
        Assert.True(found.Items.Length == 1 && found.Items[0].Reason == reason && found.Items[0].Text == "SECRETO 7731" && !found.Items[0].ByComment, $"{how}: {Say(found)}");
        var item = found.Items[0];
        // Su lugar: de 72 pt desde la izquierda, a la altura del renglón.
        Assert.InRange(item.X1, 70 / 595f, 76 / 595f);
        Assert.InRange(item.Y1, 125 / 842f, 143 / 842f);
        Assert.InRange(item.Y2, 141 / 842f, 148 / 842f);
        Assert.False(found.Truncated);
    }

    [Theory]
    [InlineData("Highlight", "/C [0 0 0] /QuadPoints [60 720 360 720 60 690 360 690]", HiddenReason.Covered)]
    [InlineData("Square", "/C [0 0 0] /IC [0 0 0]", HiddenReason.Covered)]
    [InlineData("Stamp", "/AP << /N 9 0 R >>", HiddenReason.Covered)]
    [InlineData("Redact", "/IC [0 0 0]", HiddenReason.Unapplied)]
    public void ACommentThatCovers_IsFound(string subtype, string more, HiddenReason reason)
    {
        var found = Find(Page(Text(72, 500, "Visible") + Text(72, 700, "SECRETO 7731"), Annot(subtype, more)));
        Assert.True(found.Items is [{ Text: "SECRETO 7731" } item] && item.Reason == reason && item.ByComment, $"{subtype}: {Say(found)}");
    }

    [Theory]
    [InlineData("texto sobre un fondo", "0 g 60 690 300 30 re f 1 g\n{0}")]
    [InlineData("fondo claro", "0.9 g 60 690 300 30 re f 0 g\n{0}")]
    [InlineData("gris tenue", "0.85 g\n{0}")]
    [InlineData("sobre una foto", "q 300 0 0 30 60 690 cm /Liso Do Q\n{0}")]
    [InlineData("una marca de agua encima", "{0}0.8 g 60 690 100 2 re f\n")]
    public void WhatIsSeen_GivesNoAlarm(string how, string content)
    {
        var found = Find(Page(string.Format(CultureInfo.InvariantCulture, content, Text(72, 700, "Texto 7731"))));
        Assert.True(found.Items.Length == 0, $"{how}: {Say(found)}");
    }

    [Theory]
    [InlineData("Highlight", "/C [1 1 0] /QuadPoints [60 720 360 720 60 690 360 690]")]
    [InlineData("Square", "/C [1 0 0]")]
    public void AnOrdinaryComment_GivesNoAlarm(string subtype, string more)
    {
        var found = Find(Page(Text(72, 700, "Texto 7731"), Annot(subtype, more)));
        Assert.True(found.Items.Length == 0, Say(found));
    }

    /// <summary>Un escaneo con texto reconocido lleva letras transparentes en toda la hoja: es lo normal. Con un rectángulo encima, ya no.</summary>
    [Theory]
    [InlineData("antes de la foto", "{0}q 595 0 0 842 0 0 cm /Im Do Q\n")]
    [InlineData("después de la foto", "q 595 0 0 842 0 0 cm /Im Do Q\n{0}")]
    public void AScanWithItsText_AlarmsOnlyWhereItIsCovered(string how, string content)
    {
        string body = string.Format(CultureInfo.InvariantCulture, content, "3 Tr\n" + Text(72, 700, "SECRETO 7731") + Text(72, 500, "Lo que se lee") + "0 Tr\n");
        var clean = Find(Page(body));
        Assert.True(clean.Items.Length == 0, $"{how}: {Say(clean)}");
        Assert.True(clean.Recognized > 15);

        var covered = Find(Page(body + "0 g 60 690 300 30 re f\n"));
        Assert.True(covered.Items is [{ Reason: HiddenReason.Covered, Text: "SECRETO 7731" }], $"{how}: {Say(covered)}");
        var commented = Find(Page(body, Annot("Square", "/C [0 0 0] /IC [0 0 0]")));
        Assert.True(commented.Items is [{ Reason: HiddenReason.Covered, Text: "SECRETO 7731", ByComment: true }], $"{how}: {Say(commented)}");
    }

    [Theory]
    [InlineData("Im", "0 g 60 690 300 30 re f\n", true)]
    [InlineData("Im", "1 g 60 690 300 30 re f\n", true)]
    [InlineData("Im", "0 g 60 690 300 30 re f 1 g\nBT /F1 14 Tf 72 700 Td (Un rotulo) Tj ET\n", false)]
    [InlineData("Liso", "0 g 60 690 300 30 re f\n", false)]
    [InlineData("Im", "", false)]
    public void ACoveredPicture_IsFound(string picture, string over, bool expected)
    {
        var found = Find(Page($"q 595 0 0 842 0 0 cm /{picture} Do Q\n{over}"));
        Assert.True(expected ? found.Items is [{ Reason: HiddenReason.CoveredPicture }] : found.Items.Length == 0, Say(found));
        if (expected) Assert.InRange(found.Items[0].X2, 358 / 595f, 362 / 595f);
    }

    [Fact]
    public void EachLineIsOneFinding_AndARotatedPageKeepsItsPlaces()
    {
        string body = Text(72, 700, "Primera linea") + Text(72, 670, "Segunda linea") + "0 g 60 660 300 60 re f\n";
        var straight = Find(Page(body));
        Assert.Equal(["Primera linea", "Segunda linea"], straight.Items.Select(i => i.Text));
        var turned = Find(Page(body, page: "/Rotate 90"));
        Assert.Equal(["Primera linea", "Segunda linea"], turned.Items.Select(i => i.Text).Order());
        // Girada a la derecha, lo que estaba arriba queda a la derecha.
        var first = turned.Items.Single(i => i.Text == "Primera linea");
        Assert.InRange((first.X1 + first.X2) / 2, 1 - (842 - 700 + 5) / 842f, 1 - (842 - 720) / 842f);
        Assert.InRange(first.Y1, 70 / 595f, 76 / 595f);
    }

    /// <summary>Mirar no puede cambiar nada: apaga objetos para dibujar sin ellos y los vuelve a encender.</summary>
    [Fact]
    public void Looking_LeavesThePageAsItWas()
    {
        byte[] pdf = Page(Text(72, 500, "Visible") + "q 595 0 0 300 0 0 cm /Im Do Q\n" + Text(72, 700, "SECRETO") + "0 g 60 690 300 30 re f\n", Annot("Square", "/C [0 0 0] /IC [0 0 0]"));
        using var engine = new PdfEngine();
        engine.Open(new OpenDocumentRequest(pdf, null));
        var request = new RenderPageRequest(0, 595, 842, 0);
        byte[] before = engine.RenderToPayload(request);
        engine.FindHiddenContent(0);
        Assert.Equal(before, engine.RenderToPayload(request));
        byte[] saved = engine.SaveWithChanges();
        engine.Open(new OpenDocumentRequest(pdf, null));
        engine.RenderToPayload(request);
        // Lo único distinto es el identificador, que se sortea en cada guardado.
        static string Fixed(byte[] file) => System.Text.RegularExpressions.Regex.Replace(System.Text.Encoding.Latin1.GetString(file), @"/ID ?\[[^\]]*\]", "/ID");
        Assert.Equal(Fixed(engine.SaveWithChanges()), Fixed(saved));
    }

    /// <summary>Limpiar, ocultar, volver a mirar y proteger, cada paso con lo que dejó el anterior, como lo hace la ventana.</summary>
    [Fact]
    public void TheWholeWay_LeavesNothingOfWhatWasFound()
    {
        static T With<T>(byte[] pdf, string? password, Func<PdfEngine, T> work)
        {
            using var engine = new PdfEngine();
            engine.Open(new OpenDocumentRequest(pdf, password));
            return work(engine);
        }

        byte[] original = MiniPdf.ToShare();
        var (found, report) = With(original, null, e => (Enumerable.Range(0, 2).SelectMany(p => e.FindHiddenContent(p).Items.Select(i => new Core.Sharing.HiddenFinding(p, i))).ToList(), e.InspectHidden()));
        Assert.Equal([(0, HiddenReason.Covered, MiniPdf.CoveredSecret, false), (0, HiddenReason.Covered, MiniPdf.CommentSecret, true), (0, HiddenReason.SameColor, MiniPdf.LayerSecret, false),
            (1, HiddenReason.SameColor, "Texto blanco", false)], found.Select(f => (f.Page, f.Item.Reason, f.Item.Text, f.Item.ByComment)));
        Assert.Equal((1, 1), (report.Attachments, report.HiddenLayers));
        Assert.Contains(report.InfoFields, f => f.Contains(MiniPdf.AuthorSecret, StringComparison.Ordinal));

        byte[] clean = With(original, null, e => e.Sanitize(new SanitizeRequest(RemoveComments: true, KeepOutline: true, RasterizeLayerPages: true))).Pdf;
        var redacted = With(clean, null, e => e.Redact(new RedactRequest([.. found.Select(Core.Sharing.ShareReview.AreaOf)])));
        Assert.NotEqual(Verification.Failed, redacted.Verification);
        byte[] locked = With(redacted.Pdf, null, e => e.Protect(new ProtectRequest("clave-ficticia", "", true, true, true, true, true, true)));
        With(locked, "clave-ficticia", e =>
        {
            Assert.All(Enumerable.Range(0, 2), p => Assert.Empty(e.FindHiddenContent(p).Items));
            var left = e.InspectHidden();
            Assert.Equal((0, 0, 0), (left.Attachments, left.HiddenLayers, left.Comments));
            Assert.DoesNotContain(left.InfoFields, f => f.Contains(MiniPdf.AuthorSecret, StringComparison.Ordinal));
            return 0;
        });
        string plain = System.Text.Encoding.Latin1.GetString(redacted.Pdf);
        foreach (string secret in new[] { MiniPdf.CoveredSecret, MiniPdf.CommentSecret, MiniPdf.LayerSecret, MiniPdf.AttachmentSecret, MiniPdf.AuthorSecret }) Assert.DoesNotContain(secret, plain, StringComparison.Ordinal);
    }

    /// <summary>El recorrido completo: con lo encontrado se oculta de verdad y ya no queda.</summary>
    [Fact]
    public void WhatWasFound_CanBeRemoved()
    {
        byte[] pdf = Page(Text(72, 500, "Visible") + Text(72, 700, "SECRETO 7731") + "0 g 60 690 300 30 re f\n");
        ProcessedDocument done;
        using (var engine = new PdfEngine())
        {
            engine.Open(new OpenDocumentRequest(pdf, null));
            var item = Assert.Single(engine.FindHiddenContent(0).Items);
            done = engine.Redact(new RedactRequest([new RedactArea(0, item.X1, item.Y1, item.X2, item.Y2)]));
        }
        Assert.NotEqual(Verification.Failed, done.Verification);
        Assert.Empty(Find(done.Pdf).Items);
    }
}
