using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;

namespace ThorPdf.Engine.Tests;

/// <summary>Con mucho zoom se dibuja solo la zona que se ve. Tiene que ser la misma que saldría de la página entera: si no, se notarían las uniones.</summary>
public sealed class PartRenderTests
{
    private const int W = 595 * 4 + 1, H = 842 * 4 - 1; // sin múltiplos exactos, como en la pantalla

    private static readonly byte[] s_document;

    static PartRenderTests() => s_document = Prepare(); // antes de abrir otro motor: dos a la vez en un proceso hacen caer a PDFium

    /// <summary>Texto, dos fotos, un escaneo, un campo con un comentario encima y una conversación resuelta.</summary>
    private static byte[] Prepare()
    {
        byte[] pdf;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(ReadingModeTests.Document(), null));
            pdf = e.AddFormFields(new AddFormFieldsRequest([new FormFieldProposal(FormFieldKind.Text, 0.1f, 0.75f, 0.5f, 0.04f, "campo", Page: 0)]));
        }
        using var again = new PdfEngine();
        again.Open(new OpenDocumentRequest(pdf, null));
        var field = again.ListFormFields().Items[0];
        again.SetFormField(new SetFormFieldRequest(0, field.Index, FormFieldAction.SetText, "Valor ficticio", false, 0));
        again.AddFreeText(new AddFreeTextRequest(0, 0.2f, 0.74f, 0.3f, 14, 0x0055AA, "Encima del campo"));
        again.AddNote(new AddNoteRequest(0, 0.6f, 0.4f, 0xFFD400, "Nota ficticia", "Ana", "n"));
        var note = again.ListPageAnnotations(0).Items.First(a => a.Subtype == 1);
        again.AddReply(new AddReplyRequest(0, note.Index, 1, note.Check, "Completado", "Completed", new AnnotationMark("Luis", "", "s")));
        return again.SaveWithChanges();
    }

    public static TheoryData<int, ReadingMode> Views
    {
        get
        {
            var all = new TheoryData<int, ReadingMode>();
            foreach (int rotation in new[] { 0, 1, 2, 3 }) foreach (var mode in Enum.GetValues<ReadingMode>()) all.Add(rotation, mode);
            return all;
        }
    }

    [Theory]
    [MemberData(nameof(Views))]
    public void APart_IsTheSameAsInTheWholePage(int rotation, ReadingMode mode)
    {
        // PDFium redondea en el borde de algunas letras según dónde empieza el dibujo: un nivel de 255, que no se ve. El modo oscuro invierte la claridad y lo multiplica.
        int most = mode == ReadingMode.Dark ? 3 : 1;
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(s_document, null));
        for (int page = 0; page < 2; page++)
        {
            var whole = new RenderPageRequest(page, W, H, rotation, mode, CommentView.Threads);
            var (width, height) = whole.Turned;
            byte[] all = [.. e.RenderToPayload(whole)];
            Assert.Equal((width, height), Size(all));
            const int Across = 700, Down = 900;
            for (int top = 0; top < height; top += Down)
            {
                for (int left = 0; left < width; left += Across)
                {
                    var part = new PixelArea(left, top, Math.Min(Across, width - left), Math.Min(Down, height - top));
                    byte[] seen = e.RenderToPayload(whole with { Part = part });
                    Assert.Equal((part.Width, part.Height), Size(seen));
                    int off = 0;
                    for (int y = 0; y < part.Height; y++)
                    {
                        var expected = all.AsSpan(MessageCodec.PageBitmapHeaderSize + ((part.Top + y) * width + part.Left) * 4, part.Width * 4);
                        var actual = seen.AsSpan(MessageCodec.PageBitmapHeaderSize + y * part.Width * 4, part.Width * 4);
                        if (expected.SequenceEqual(actual)) continue;
                        for (int i = 0; i < expected.Length; i++)
                        {
                            int difference = Math.Abs(expected[i] - actual[i]);
                            if (difference > most) Assert.Fail($"Página {page + 1}, zona {part}: {difference} de diferencia en el renglón {y}, columna {i / 4}.");
                            if (difference > 0) off++;
                        }
                    }
                    Assert.True(off < part.Width * part.Height / 1000 + 1, $"Página {page + 1}, zona {part}: {off} valores distintos.");
                }
            }
        }
    }

    /// <summary>Si la página entera todavía no se dibujó en modo oscuro, se decide igual cuáles son sus fotos.</summary>
    [Fact]
    public void Dark_WithoutHavingDrawnTheWholePage_IsTheSame()
    {
        var part = new PixelArea(300, 900, 900, 700); // parte de una foto y papel
        byte[] after, before;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(s_document, null));
            before = [.. e.RenderToPayload(new RenderPageRequest(0, W, H, 0, ReadingMode.Dark, Part: part))];
            _ = e.RenderToPayload(new RenderPageRequest(0, 60, 80, 0, ReadingMode.Dark)); // una miniatura no cambia lo decidido
            _ = e.RenderToPayload(new RenderPageRequest(0, W, H, 0, ReadingMode.Dark));
            after = [.. e.RenderToPayload(new RenderPageRequest(0, W, H, 0, ReadingMode.Dark, Part: part))];
        }
        Assert.Equal(after, before);
    }

    /// <summary>Al 800 % en una pantalla al 200 % la página tiene más píxeles de los que el motor entrega de una vez: la zona se dibuja igual. Y no hace falta permiso de copiar, porque es solo mirar.</summary>
    [Fact]
    public void AHugeZoom_AndADocumentThatForbidsCopying_AreDrawn()
    {
        byte[] locked;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(s_document, null));
            locked = e.Protect(new ProtectRequest("", "dueño", false, false, false, false, false, false));
        }
        using var again = new PdfEngine();
        again.Open(new OpenDocumentRequest(locked, null));
        const int Zoom = 21;
        var request = new RenderPageRequest(0, 595 * Zoom, 842 * Zoom, 0, Part: new PixelArea(90 * Zoom, 110 * Zoom, 800, 200));
        Assert.True((long)request.PixelWidth * request.PixelHeight > ThorPdf.Core.Limits.MaxBitmapPixels);
        byte[] seen = again.RenderToPayload(MessageCodec.DecodeRenderPage(MessageCodec.Encode(request)));
        Assert.Equal(0, seen[MessageCodec.PageBitmapHeaderSize + (100 * 800 + 400) * 4]); // dentro del rectángulo negro
    }

    private static (int, int) Size(byte[] payload) => (BitConverter.ToInt32(payload), BitConverter.ToInt32(payload, 4));
}
