using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;

namespace ThorPdf.Engine.Tests;

/// <summary>Sin memoria para una operación, el motor lo dice antes de empezar y sigue abierto, con el documento y sus cambios.</summary>
public class RoomTests
{
    private static readonly RedactArea Area = new(0, 0.1f, 0.1f, 0.4f, 0.2f);

    public static TheoryData<string> Jobs => ["guardar", "proteger", "limpiar", "revisar", "ocultar", "comprimir", "campos", "armar"];

    private static byte[]? Run(PdfEngine engine, string job)
    {
        switch (job)
        {
            case "guardar": return engine.SaveWithChanges();
            case "proteger": return engine.Protect(new ProtectRequest("ficticia", "", true, false, false, false, false, false));
            case "limpiar": return engine.Sanitize(new SanitizeRequest(RemoveComments: false, KeepOutline: true)).Pdf;
            case "revisar": engine.InspectHidden(); return null;
            case "ocultar": return engine.Redact(new RedactRequest([Area])).Pdf;
            case "comprimir": engine.StartCompression(new CompressRequest(72, 50)); engine.CancelCompression(); return null;
            case "campos": return engine.AddFormFields(new AddFormFieldsRequest([new FormFieldProposal(FormFieldKind.Text, 0.5f, 0.9f, 0.3f, 0.03f, "campo", Page: 0)]));
            default: return engine.BuildDocument(new BuildDocumentRequest([new PagePick(0, 0, 0), new PagePick(0, 1, 0)]));
        }
    }

    [Theory]
    [MemberData(nameof(Jobs))]
    public void WithoutRoom_ItSaysSo_AndNothingIsLost(string job)
    {
        using var engine = new PdfEngine();
        engine.Open(new OpenDocumentRequest(MiniPdf.SecretDocument(), null));
        engine.AddStamp(new AddStampRequest(0, StampKind.Approved, 0xE0322D, 0.5f, 0.5f));
        int comments = engine.ListAnnotations().Items.Length;
        long used = engine.MemoryLimit - (4 << 20);
        engine.Committed = () => used;

        var error = Assert.Throws<EngineException>(() => Run(engine, job));
        Assert.Equal(WorkerErrorCode.OutOfMemory, error.Code);
        Assert.Contains("No se empezó", error.Message, StringComparison.Ordinal);
        Assert.Equal(comments, engine.ListAnnotations().Items.Length);

        used = 0; // con lugar, el mismo motor la hace
        if (Run(engine, job) is { } made) Assert.NotEmpty(made);
        Assert.Equal(comments, engine.ListAnnotations().Items.Length);
    }

    /// <summary>El máximo que calcula el motor es el que Windows le impone: subir uno sin el otro no sirve, y ninguno se sube.</summary>
    [Fact]
    public void TheLimitIsTwoGigabytes()
    {
        using var engine = new PdfEngine();
        Assert.Equal(2L << 30, engine.MemoryLimit);
        Assert.True(engine.Committed() >= 0);
    }
}
