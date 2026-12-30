using System.Reflection;
using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;

namespace ThorPdf.Engine.Tests;

/// <summary>Volver a abrir el documento para soltar lo que PDFium fue leyendo: solo si nada cambió, y sin que se note.</summary>
public sealed class ReleaseTests
{
    private static byte[] Document(int pages = 6)
    {
        var objects = new List<byte[]>
        {
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"),
            MiniPdf.Obj($"<< /Type /Pages /Count {pages} /Kids [{string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{4 + 2 * i} 0 R"))}] /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> >>"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
        };
        for (int i = 0; i < pages; i++)
        {
            objects.Add(MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /Contents {5 + 2 * i} 0 R >>"));
            objects.Add(MiniPdf.Stream("", $"BT /F1 14 Tf 72 760 Td (Hoja ficticia {i + 1}) Tj ET"));
        }
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(MiniPdf.Build(objects), null));
        return e.AddFormFields(new AddFormFieldsRequest([.. Enumerable.Range(0, pages).Select(i => new FormFieldProposal(FormFieldKind.Text, 0.1f, 0.8f, 0.3f, 0.03f, $"campo{i}", Page: i))]));
    }

    private static readonly Dictionary<string, Action<PdfEngine>> Changes = new()
    {
        ["nota"] = e => e.AddNote(new AddNoteRequest(0, 0.5f, 0.5f, 0xFFE600, "Nota ficticia")),
        ["nota deshecha"] = e => { e.AddNote(new AddNoteRequest(0, 0.5f, 0.5f, 0xFFE600, "Nota ficticia")); e.UndoAnnotation(); },
        ["figura"] = e => e.AddShape(new AddShapeRequest(0, ShapeKind.Rectangle, 0xFF0000, 2, 0.1f, 0.1f, 0.3f, 0.3f)),
        ["cuadro de texto"] = e => e.AddFreeText(new AddFreeTextRequest(0, 0.2f, 0.2f, 0.4f, 12, 0, "Cuadro")),
        ["campo"] = e => { var f = e.ListFormFields().Items[0]; e.SetFormField(new SetFormFieldRequest(f.PageIndex, f.Index, FormFieldAction.SetText, "Otro valor", false, 0)); },
        ["giro"] = e => e.RotatePage(new RotatePageRequest(1, 1)),
        ["párrafo"] = e => { var b = e.GetTextBlocks(0)[0]; e.MoveTextBlock(new MoveTextRequest(0, b.Id, b.Text, b.X, b.Y + 0.1f)); },
        ["párrafo deshecho"] = e => { var b = e.GetTextBlocks(0)[0]; e.MoveTextBlock(new MoveTextRequest(0, b.Id, b.Text, b.X, b.Y + 0.1f)); e.UndoTextEdit(); },
    };

    public static TheoryData<string> Names => [.. Changes.Keys];

    /// <summary>Con un cambio, aunque se haya deshecho, no se vuelve a abrir: se perdería.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    public void WithAnyChange_NothingIsReleased(string change)
    {
        byte[] pdf = Document(); // antes: dos motores a la vez en un proceso hacen caer a PDFium
        using var e = new PdfEngine { WorthReleasing = 0 };
        e.Open(new OpenDocumentRequest(pdf, null));
        Assert.True(e.Untouched);
        Changes[change](e);
        Assert.False(e.Untouched);
        int before = e.Released;
        byte[] seen = See(e);
        _ = e.InspectHidden();
        _ = e.Protect(new ProtectRequest("clave", "", true, true, true, true, true, true));
        _ = e.Sanitize(new SanitizeRequest(RemoveComments: true, KeepOutline: true));
        _ = e.BuildDocument(new BuildDocumentRequest([new PagePick(0, 0, 0), new PagePick(0, 1, 0)]));
        Assert.Equal(before, e.Released);
        Assert.Equal(seen, See(e));

        static byte[] See(PdfEngine e) => [.. e.RenderToPayload(new RenderPageRequest(0, 200, 280, 0)), .. e.RenderToPayload(new RenderPageRequest(1, 200, 280, 0))];
    }

    /// <summary>
    /// Todo lo público del motor, repartido entre lo que cambia el documento y lo que no. Al agregar algo hay que decidirlo aquí y, si lo cambia, anotar su página en <c>_changedPages</c>:
    /// si el motor no lo supiera, soltar lo leído perdería el cambio.
    /// </summary>
    [Fact]
    public void EveryPublicOperation_IsKnownToChangeTheDocumentOrNot()
    {
        string[] change = ["AddMarkup", "AddNote", "AddInk", "AddShape", "AddStamp", "AddSignature", "MoveAnnotation", "UndoAnnotation", "EditAnnotation", "RecolorAnnotation", "DeleteAnnotation", "PurgeAnnotations",
            "AddReply", "SetStates", "AddFreeText", "EditFreeText", "SetFormField", "RotatePage", "OcrPage", "AdjustImage", "PasteImage", "MoveImage", "DeleteImage", "ReplaceImage", "AddImage",
            "MoveTextBlock", "AddText", "ReplaceTextBlock", "UndoTextEdit"];
        string[] dont = ["Open", "OpenFile", "CloseDocument", "Dispose", "RenderToPayload", "RenderSourcePage", "RenderPart", "Recycle", "ExtractText", "GetOutline", "GetProperties", "Search", "SelectText", "GetLinks",
            "ListAttachments", "GetAttachment", "RequireWholeSource", "LoadSource", "BuildDocument", "BuildDocumentNative", "ReleaseSources", "GetImageContent", "GetImages", "ListAnnotations", "ListPageAnnotations",
            "Compress", "StartCompression", "ContinueCompression", "CancelCompression", "EstimateCompression", "GetPageContent", "GetPageLayout", "DetectFormFields", "AddFormFields", "AddFormFieldsNative",
            "ListFormFields", "InspectLosses", "InspectHidden", "FindHiddenContent", "UnlockOwner", "RemoveProtection", "RemoveProtectionNative", "Protect", "ProtectNative", "Redact", "RedactNative", "Sanitize", "SanitizeNative",
            "ExpectSameProtection", "ExpectCopy", "Seal", "VerifyFile", "SaveWithChanges", "SaveNativeWithChanges", "GetTextBlocks", "CheckLetters", "CreatePdfFromImages", "PagesNeedingOcr"];
        var all = typeof(PdfEngine).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(m => !m.IsSpecialName).Select(m => m.Name).Distinct().ToList();
        Assert.Empty(all.Except(change).Except(dont));
        Assert.Empty(change.Except(all));
    }

    /// <summary>Sin cambios, recorrer el documento lo suelta una y otra vez, y todo sigue igual: páginas, campos, comentarios, búsqueda y las copias que se entregan.</summary>
    [Fact]
    public void WithoutChanges_ReleasingIsNotNoticed()
    {
        byte[] pdf = Document();
        var seen = new List<string>[2];
        foreach (bool release in new[] { false, true })
        {
            using var e = new PdfEngine();
            if (release) e.WorthReleasing = 0;
            e.Open(new OpenDocumentRequest(pdf, null));
            var found = seen[release ? 1 : 0] = [];
            for (int round = 0; round < 2; round++)
            {
                found.Add(string.Join('|', e.ListFormFields().Items.Select(f => $"{f.PageIndex}.{f.Index} {f.Name} {f.Value}")));
                found.Add($"{e.ListAnnotations().Items.Length} {e.GetOutline().Items.Length} {e.Search(new SearchPageRequest(2, "ficticia", false, false)).MatchCount}");
                for (int i = 0; i < 6; i++) found.Add(e.ExtractText(new ExtractTextRequest(i)).Text + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(e.RenderToPayload(new RenderPageRequest(i, 200, 280, 0)))));
                found.Add(string.Join('|', e.Sanitize(new SanitizeRequest(RemoveComments: true, KeepOutline: true)).Notes));
                found.Add(e.Redact(new RedactRequest([new RedactArea(0, 0.05f, 0.05f, 0.9f, 0.3f)])).Verification.ToString());
                found.Add(e.SaveWithChanges().AsSpan().SequenceEqual(pdf) ? "igual" : "distinto");
            }
            Assert.Equal(release, e.Released > 0);
        }
        Assert.Equal(seen[0], seen[1]);
    }

    /// <summary>Con contraseña no se vuelve a abrir, porque habría que tenerla guardada.</summary>
    [Fact]
    public void AProtectedDocument_StaysOpen()
    {
        byte[] pdf = Document(), locked;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(pdf, null));
            locked = e.Protect(new ProtectRequest("clave", "", true, true, true, true, true, true));
        }
        using var again = new PdfEngine { WorthReleasing = 0 };
        again.Open(new OpenDocumentRequest(locked, "clave"));
        Assert.Equal(6, again.ListFormFields().Items.Length);
        _ = again.InspectHidden();
        Assert.Equal(0, again.Released);
    }
}
