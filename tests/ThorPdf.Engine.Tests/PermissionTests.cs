using ThorPdf.Core.Ipc;
using ThorPdf.Core.Pages;
using ThorPdf.Worker;
using Xunit;

namespace ThorPdf.Engine.Tests;

/// <summary>
/// Las seis restricciones que se pueden poner al proteger: que el archivo las declare bien, para que otros programas las respeten, y que THOR las cumpla en cada
/// operación del motor, una por una y en todas sus combinaciones. La interfaz avisa antes; aquí se comprueba que tampoco se puede saltándosela.
/// </summary>
public class PermissionTests
{
    private const string Open = "Abrir-Prueba-2026", Owner = "Permisos-Prueba-2026";

    [Flags]
    public enum Right
    {
        None = 0, Print = 1, Copy = 2, Fill = 4, Annotate = 8, Modify = 16, Assemble = 32,
        /// <summary>Lo que cambia o quita la protección, u oculta información: hace falta poder todo.</summary>
        All = 63,
        /// <summary>THOR no edita el contenido de ningún PDF protegido, tampoco con todo permitido: hay que quitar antes la protección.</summary>
        Unprotected = 64,
    }

    /// <summary>Dos páginas con texto, una imagen y un campo de formulario.</summary>
    internal static byte[] Document() => MiniPdf.Build(
    [
        MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 5 0 R >> >> >> >>"),
        MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R 8 0 R] /Count 2 >>"),
        MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> /XObject << /Im 6 0 R >> >> /Contents 4 0 R /Annots [7 0 R] >>"),
        MiniPdf.Stream("", "BT /F1 18 Tf 72 700 Td (Informe ficticio) Tj ET q 200 0 0 150 72 400 cm /Im Do Q"),
        MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
        MiniPdf.Stream("/Type /XObject /Subtype /Image /Width 40 /Height 30 /ColorSpace /DeviceGray /BitsPerComponent 8", [.. Enumerable.Range(0, 1200).Select(i => (byte)(i * 7))]),
        MiniPdf.Obj("<< /Type /Annot /Subtype /Widget /FT /Tx /T (nombre) /V (Nadie) /Rect [72 300 300 320] /P 3 0 R /F 4 /DA (/Helv 12 Tf 0 g) >>"),
        MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 9 0 R >>"),
        MiniPdf.Stream("", "BT /F1 18 Tf 72 700 Td (Segunda hoja) Tj ET"),
    ]);

    private static byte[] Another() => MiniPdf.Build(
    [
        MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"), MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"), MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] >>"),
    ]);

    private static byte[] Pixel()
    {
        using var packed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true)) zlib.Write([10, 20, 30, 255]);
        return packed.ToArray();
    }

    private static void Some(string text) => Assert.NotEmpty(text); // sin permiso puede fallar o entregar vacío: ninguna de las dos es copiar

    /// <summary>Las operaciones que entregan un documento nuevo. Cada una depende de su permiso, y la copia lleva la protección del original.</summary>
    internal static readonly (string Name, Right Needs, Func<PdfEngine, byte[]> Make)[] Copies =
    [
        ("extraer páginas a un documento nuevo", Right.Assemble, e => e.BuildDocument(new BuildDocumentRequest([new(0, 0, 0)]))),
        ("reordenar en un documento nuevo", Right.Assemble, e => e.BuildDocument(new BuildDocumentRequest([new(0, 1, 0), new(0, 0, 0)]))),
        ("combinar con otro documento", Right.Assemble, e =>
        {
            var other = e.LoadSource(new OpenDocumentRequest(Another(), null));
            return e.BuildDocument(new BuildDocumentRequest([new(0, 0, 0), new(other.SourceId, 0, 0), PagePick.Blank(300, 400)]));
        }),
        ("recortar páginas", Right.Assemble | Right.Modify, e => e.BuildDocument(new BuildDocumentRequest([new(0, 0, 0, new PageShape(0.1f, 0.1f, 0.1f, 0.1f))]))),
        ("comprimir", Right.Modify, e => e.Compress(new CompressRequest(150, 75)).Pdf),
        ("limpiar datos ocultos", Right.Modify, e => e.Sanitize(new SanitizeRequest(false, true)).Pdf.ToArray()),
        ("limpiar y quitar los comentarios", Right.Modify | Right.Annotate, e => e.Sanitize(new SanitizeRequest(true, true)).Pdf.ToArray()),
        ("limpiar y fijar el formulario", Right.Modify | Right.Annotate, e => e.Sanitize(new SanitizeRequest(false, true, FormCleanup.Flatten)).Pdf.ToArray()),
        ("limpiar y quitar las capas ocultas", Right.Modify | Right.Annotate, e => e.Sanitize(new SanitizeRequest(false, true, RasterizeLayerPages: true)).Pdf.ToArray()),
        ("limpiar y vaciar el formulario", Right.Modify | Right.Fill, e => e.Sanitize(new SanitizeRequest(false, true, FormCleanup.ClearValues)).Pdf.ToArray()),
    ];

    /// <summary>Todo lo que el motor hace y que alguna restricción debe impedir.</summary>
    internal static readonly (string Name, Right Needs, Action<PdfEngine> Run)[] Operations =
    [
        .. Copies.Select(c => (c.Name, c.Needs, (Action<PdfEngine>)(e => c.Make(e)))),
        ("copiar el texto de la página", Right.Copy, e => Some(e.ExtractText(new ExtractTextRequest(0)).Text)),
        ("copiar el texto seleccionado", Right.Copy, e => Some(e.SelectText(new SelectTextRequest(0, 0.01f, 0.01f, 0.99f, 0.99f)).Text)),
        ("leer la página para convertirla", Right.Copy, e => e.GetPageContent(new ExtractTextRequest(0))),
        ("leer la distribución de la página", Right.Copy, e => e.GetPageLayout(new ExtractTextRequest(0))),
        ("dibujar una parte para convertirla", Right.Copy, e => e.RenderPart(new RenderPartRequest(0, 0.1f, 0.3f, 0.4f, 0.5f, 100, 75, WithText: true))),
        ("copiar una imagen", Right.Copy, e => e.GetImageContent(0, e.GetImages(0)[0])),
        ("guardar un documento sin protección", Right.All, e => e.RemoveProtection()),
        ("cambiar la protección", Right.All, e => e.Protect(new ProtectRequest("", "otra", true, true, true, true, true, true))),
        ("ocultar información", Right.All, e => e.Redact(new RedactRequest([new(0, 0.05f, 0.12f, 0.95f, 0.18f)]))),
        ("rellenar un campo", Right.Fill, e => { var f = e.ListFormFields().Items[0]; e.SetFormField(new SetFormFieldRequest(f.PageIndex, f.Index, FormFieldAction.SetText, "Alguien", false, -1)); }),
        ("poner una nota", Right.Annotate, e => e.AddNote(new AddNoteRequest(1, 0.5f, 0.5f, 0, "nota"))),
        ("resaltar", Right.Annotate, e => e.AddMarkup(new AddMarkupRequest(0, MarkupKind.Highlight, 0xFFE600, 0.01f, 0.01f, 0.99f, 0.99f))),
        ("cuadro de texto", Right.Annotate, e => e.AddFreeText(new AddFreeTextRequest(1, 0.3f, 0.3f, 0.3f, 12, 0, "texto"))),
        ("sello", Right.Annotate, e => e.AddStamp(new AddStampRequest(1, StampKind.Approved, 0, 0.5f, 0.7f))),
        ("editar texto", Right.Unprotected, e => { var b = e.GetTextBlocks(1)[0]; e.ReplaceTextBlock(new ReplaceTextRequest(1, b.Id, b.Text, "Otra hoja")); }),
        ("mover texto", Right.Unprotected, e => { var b = e.GetTextBlocks(0)[0]; e.MoveTextBlock(new MoveTextRequest(0, b.Id, b.Text, 0.2f, 0.3f)); }),
        ("agregar texto", Right.Unprotected, e => e.AddText(new AddTextRequest(0, 0.3f, 0.7f, 0.3f, "Informe", 12, 0, e.GetTextBlocks(0)[0].Id))),
        ("mover una imagen", Right.Unprotected, e => { var i = e.GetImages(0)[0]; e.MoveImage(new MoveImageRequest(0, i.Id, i, 0.1f, 0.5f, 0.3f, 0.2f)); }),
        ("girar una imagen", Right.Unprotected, e => e.AdjustImage(new AdjustImageRequest(0, e.GetImages(0)[0], Turn: 90))),
        ("eliminar una imagen", Right.Unprotected, e => Assert.True(e.DeleteImage(0, e.GetImages(0)[0]))),
        ("pegar una imagen", Right.Unprotected, e => e.PasteImage(new PasteImageRequest(1, 0.5f, 0.5f, new ImageContent(false, 1, 1, Pixel(), 50, 0, 0, 50, 1)))),
        ("crear campos", Right.Unprotected, e => e.AddFormFields(new AddFormFieldsRequest([]))),
        ("girar una página", Right.Assemble, e => e.RotatePage(new RotatePageRequest(1, 1))),
        ("guardar con todas las páginas giradas", Right.Assemble, e => e.SaveWithChanges(new SaveDocumentRequest(QuarterTurns: 1))),
    ];

    internal static List<string> Differences(PdfEngine engine, Right allowed, string label)
    {
        var wrong = new List<string>();
        foreach (var (name, needs, run) in Operations)
        {
            bool expected = (allowed & needs) == needs, done;
            string how = "";
            try
            {
                run(engine);
                done = true;
            }
            catch (EngineException ex)
            {
                (done, how) = (false, ex.Message);
                // Que falle por otra cosa no es respetar la restricción.
                if (!expected && !how.Contains("no permite", StringComparison.Ordinal) && !how.Contains("contraseña de permisos", StringComparison.Ordinal) &&
                    !how.Contains("Quite primero la protección", StringComparison.Ordinal)) wrong.Add($"{label}: {name} falló sin explicar la restricción: {how}");
            }
            catch (Exception ex) when (ex is IndexOutOfRangeException)
            {
                (done, how) = (false, "Index was out of range: el documento no tiene eso.");
            }
            catch (Xunit.Sdk.NotEmptyException)
            {
                done = false;
            }
            if (done != expected) wrong.Add($"{label}: {name} {(done ? "se pudo y no debía" : "no se pudo y debía: " + how)}");
        }
        return wrong;
    }

    private static void Honored(PdfEngine engine, Right allowed, string label)
    {
        var wrong = Differences(engine, allowed, label);
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    private static ProtectRequest Request(Right r, string open = Open) => new(open, Owner, r.HasFlag(Right.Print), r.HasFlag(Right.Copy), r.HasFlag(Right.Modify), r.HasFlag(Right.Annotate),
        r.HasFlag(Right.Assemble), r.HasFlag(Right.Fill));

    private static byte[] Protected(Right rights, string open = Open)
    {
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(Document(), null));
        return e.Protect(Request(rights, open));
    }

    /// <summary>Quien puede comentar puede rellenar: así lo define el estándar, y la ventana lo marca junto.</summary>
    private static Right Effective(Right rights) => rights.HasFlag(Right.Annotate) ? rights | Right.Fill : rights;

    public static TheoryData<Right> Combinations => [.. Enumerable.Range(0, 64).Select(i => (Right)i)];

    /// <summary>Las 64 combinaciones de las seis restricciones, con la contraseña para abrir.</summary>
    [Theory]
    [MemberData(nameof(Combinations))]
    public void EveryRestriction_IsHonored_AloneAndCombined(Right rights)
    {
        byte[] pdf = Protected(rights); // antes: dos motores a la vez no pueden convivir en un proceso
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf, Open));
        Honored(e, Effective(rights), $"[{rights}]");
    }

    /// <summary>Lo que se declara es lo que la ventana usa para apagar herramientas y avisar.</summary>
    [Theory]
    [MemberData(nameof(Combinations))]
    public void WhatIsAllowed_IsDeclaredToTheWindow(Right rights)
    {
        byte[] pdf = Protected(rights);
        Assert.Equal(Effective(rights), Declared(Info(pdf, Open)));
        Assert.Equal(Right.All, Declared(Info(pdf, Owner))); // con la contraseña de permisos, todo
        Assert.Equal(Effective(rights) == Right.All, Info(pdf, Open).HasFullAccess);
        Assert.True(Info(pdf, Owner).HasFullAccess);
    }

    private static DocumentInfo Info(byte[] pdf, string? password)
    {
        using var e = new PdfEngine();
        return e.Open(new OpenDocumentRequest(pdf, password));
    }

    private static Right Declared(DocumentInfo i) => (i.CanPrint ? Right.Print : 0) | (i.CanCopy ? Right.Copy : 0) | (i.CanFillForms ? Right.Fill : 0) | (i.CanAnnotate ? Right.Annotate : 0) |
        (i.CanModify ? Right.Modify : 0) | (i.CanAssemble ? Right.Assemble : 0);

    /// <summary>Los permisos que quedan escritos en el archivo, leídos sin THOR ni PDFium: es lo que ven los demás programas (ISO 32000-2, tabla 22).</summary>
    [Theory]
    [MemberData(nameof(Combinations))]
    public void ThePermissions_AreWrittenForOtherPrograms(Right rights)
    {
        string raw = System.Text.Encoding.Latin1.GetString(Protected(rights));
        int p = int.Parse(System.Text.RegularExpressions.Regex.Match(raw, @"/P (-\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        bool Bit(int number) => (p & (1 << (number - 1))) != 0;
        Right written = (Bit(3) ? Right.Print : 0) | (Bit(4) ? Right.Modify : 0) | (Bit(5) ? Right.Copy : 0) | (Bit(6) ? Right.Annotate : 0) | (Bit(9) ? Right.Fill : 0) | (Bit(11) ? Right.Assemble : 0);
        Assert.Equal(Effective(rights), written);
        Assert.Equal(Bit(3), Bit(12)); // en alta calidad o nada
        Assert.True(Bit(10)); // los lectores de pantalla, siempre
        Assert.True(p < 0 && !Bit(1) && !Bit(2) && Bit(7) && Bit(8)); // reservados
    }

    /// <summary>Con la contraseña de permisos se puede todo lo que THOR hace con un PDF protegido; sin protección, todo.</summary>
    [Fact]
    public void TheAuthor_AndAnUnprotectedDocument_HaveNoLimits()
    {
        byte[] pdf = Protected(Right.None);
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(pdf, Owner));
            Honored(e, Right.All, "[contraseña de permisos]");
        }
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(Document(), null));
            var wrong = Differences(e, Right.All | Right.Unprotected, "[sin protección]").Where(w => !w.Contains("Este documento no está protegido", StringComparison.Ordinal)).ToList();
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }
    }

    /// <summary>Se abre sin contraseña, pero restringido: es lo más común en los PDF que se reciben.</summary>
    [Fact]
    public void WithoutAnOpenPassword_TheRestrictionsStillApply()
    {
        byte[] pdf = Protected(Right.Print, open: "");
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf, null));
        Honored(e, Right.Print, "[sin contraseña para abrir]");
    }

    /// <summary>Escribir la contraseña de permisos con el documento ya abierto habilita cambiar la protección y crear documentos. La de abrir no sirve para eso.</summary>
    [Fact]
    public void ThePermissionsPassword_CanBeGivenLater_ButNotTheOneToOpen()
    {
        byte[] pdf = Protected(Right.Assemble);
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf, Open));
        foreach (string wrong in new[] { Open, "otra" })
        {
            Assert.Equal(WorkerErrorCode.PasswordRequired, Assert.Throws<EngineException>(() => e.UnlockOwner(wrong)).Code);
            Assert.Equal(WorkerErrorCode.AssemblyNotAllowed, Assert.Throws<EngineException>(() => e.RemoveProtection()).Code);
            Assert.Equal(WorkerErrorCode.AssemblyNotAllowed, Assert.Throws<EngineException>(() => e.Compress(new CompressRequest(150, 75))).Code);
        }
        e.UnlockOwner(Owner);
        byte[] made = e.Compress(new CompressRequest(150, 75)).Pdf, free = e.RemoveProtection();
        // Ahora se puede, pero la copia sigue protegida: quitar la protección es otra herramienta, que lo dice.
        e.Dispose();
        Assert.Equal(Right.Assemble, Declared(Info(made, Open)));
        Assert.Equal(Right.All, Declared(Info(free, null)));
    }

    /// <summary>Leer no es copiar: buscar, ver, seleccionar para resaltar y traducir en pantalla siguen sirviendo con todo restringido.</summary>
    [Fact]
    public void ReadingSearchingAndTranslating_StillWork()
    {
        byte[] pdf = Protected(Right.None);
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf, Open));
        Assert.Equal(1, e.Search(new SearchPageRequest(0, "informe", false, false)).MatchCount);
        Assert.NotEmpty(e.RenderToPayload(new RenderPageRequest(0, 100, 141, 0)));
        var selection = new SelectTextRequest(0, 0.01f, 0.01f, 0.99f, 0.99f);
        Assert.NotEmpty(e.SelectText(selection).Rects);
        Assert.Contains("Informe", e.SelectText(selection with { Reading = true }).Text, StringComparison.Ordinal);
        Assert.Contains("Informe", e.ExtractText(new ExtractTextRequest(0, Reading: true)).Text, StringComparison.Ordinal);
        Assert.NotEmpty(e.GetPageContent(new ExtractTextRequest(0, Reading: true)).Words);
        Assert.Equal("Nadie", e.ListFormFields().Items[0].Value);
        string declared = e.GetProperties().Entries.Single(p => p.Name == "Restricciones declaradas").Value;
        Assert.StartsWith("Imprimir: no · Copiar: no · Rellenar: no · Comentar: no · Modificar: no · Reorganizar: no", declared, StringComparison.Ordinal);
    }

    /// <summary>Un PDF restringido tampoco presta sus páginas a otro: saldrían sin restricciones.</summary>
    [Theory]
    [InlineData(Right.All & ~Right.Copy)]
    [InlineData(Right.All & ~Right.Print)]
    [InlineData(Right.Assemble | Right.Modify)]
    public void ARestrictedDocument_IsNotCombined(Right rights)
    {
        byte[] pdf = Protected(rights);
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(Document(), null));
        Assert.Equal(WorkerErrorCode.AssemblyNotAllowed, Assert.Throws<EngineException>(() => e.LoadSource(new OpenDocumentRequest(pdf, Open))).Code);
        Assert.Equal(1, e.LoadSource(new OpenDocumentRequest(pdf, Owner)).SourceId);
    }

    /// <summary>
    /// Ninguna copia afloja la protección, en ninguna combinación: se abre con las mismas contraseñas, permite lo mismo, y lo que comprueba cada contraseña (/O y /U) es idéntico. Se
    /// lee del archivo, sin preguntarle a THOR.
    /// </summary>
    [Theory]
    [MemberData(nameof(Combinations))]
    public void EveryCopy_KeepsTheSameProtection(Right rights)
    {
        byte[] pdf = Protected(rights);
        var made = MakeCopies(pdf, Open, Effective(rights));
        string original = Keys(pdf);
        foreach (var (name, copy) in made)
        {
            if (Effective(rights) == Right.All) { Assert.Equal(Right.All, Declared(Info(copy, null))); continue; } // sin restricciones que cuidar: como siempre, y la ventana lo avisa
            Assert.True(original == Keys(copy), name);
            Assert.Equal(Effective(rights), Declared(Info(copy, Open)));
            Assert.Equal(Right.All, Declared(Info(copy, Owner)));
            Assert.Equal(WorkerErrorCode.PasswordRequired, Assert.Throws<EngineException>(() => Info(copy, null)).Code);
        }

        static string Keys(byte[] file)
        {
            string raw = System.Text.Encoding.Latin1.GetString(file);
            string[] found = [.. new[] { "O", "U", "OE", "UE", "Perms", "P" }.Select(k => System.Text.RegularExpressions.Regex.Match(raw, $"/{k} (<[0-9a-f]+>|-\\d+)").Value)];
            Assert.All(found, f => Assert.NotEmpty(f));
            return string.Join('\n', found);
        }
    }

    private static List<(string Name, byte[] Pdf)> MakeCopies(byte[] pdf, string? password, Right allowed)
    {
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf, password));
        var made = new List<(string, byte[])>();
        foreach (var (name, needs, make) in Copies.Where(c => (allowed & c.Needs) == c.Needs)) made.Add((name, make(e)));
        return made;
    }

    /// <summary>La copia protegida no pierde nada de lo que tendría sin proteger: enlaces, marcadores, formulario, adjuntos e información.</summary>
    [Fact]
    public void AProtectedCopy_KeepsWhatTheDocumentHas()
    {
        byte[] document = MiniPdf.Build(
        [
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R /Lang (es-CL) /Outlines 9 0 R /AcroForm << /Fields [7 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 5 0 R >> >> >> >>"),
            MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R 8 0 R] /Count 2 /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Annots [6 0 R 7 0 R] >>"),
            MiniPdf.Stream("", "BT /F1 18 Tf 72 700 Td (Informe ficticio) Tj ET"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
            MiniPdf.Obj("<< /Type /Annot /Subtype /Link /Rect [72 690 200 720] /Dest [8 0 R /Fit] >>"),
            MiniPdf.Obj("<< /Type /Annot /Subtype /Widget /FT /Tx /T (nombre) /V (Nadie) /Rect [72 300 300 320] /P 3 0 R /F 4 /DA (/Helv 12 Tf 0 g) >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Rotate 90 >>"),
            MiniPdf.Obj("<< /Type /Outlines /First 10 0 R /Last 10 0 R /Count 1 >>"),
            MiniPdf.Obj("<< /Title (Segunda) /Parent 9 0 R /Dest [8 0 R /Fit] >>"),
        ]);
        byte[] pdf;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(document, null));
            pdf = e.Protect(Request(Right.Modify | Right.Print));
        }
        byte[] clean = MakeCopies(pdf, Open, Right.Modify).Single(c => c.Name == "limpiar datos ocultos").Pdf;
        using var copy = new PdfEngine();
        var info = copy.Open(new OpenDocumentRequest(clean, Open));
        Assert.Equal(1, copy.GetLinks(0).Links.Single().TargetPage);
        Assert.Equal(("Segunda", 1), copy.GetOutline().Items.Select(o => (o.Title, o.PageIndex)).Single());
        Assert.Equal("Nadie", copy.ListFormFields().Items.Single().Value);
        Assert.Equal(842, info.Pages[1].WidthPt, 0.5); // el giro y el tamaño heredados
        Assert.Contains("Informe", copy.ExtractText(new ExtractTextRequest(1, Reading: true)).Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// Una copia propia se puede volver a poner en el mismo documento (duplicar páginas, comparar antes de guardar), porque el resultado lleva sus mismas restricciones. En otro, no.
    /// </summary>
    [Fact]
    public void AProtectedCopy_GoesBackOnlyToItsOwnDocument()
    {
        byte[] pdf = Protected(Right.Assemble), copy;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(pdf, Open));
            copy = e.BuildDocument(new BuildDocumentRequest([new(0, 1, 0)], KeepSources: true));
            e.Seal(System.Security.Cryptography.SHA256.HashData(copy));
            var source = e.LoadSource(new OpenDocumentRequest(copy, null));
            Assert.Equal(1, source.PageCount);
            byte[] again = e.BuildDocument(new BuildDocumentRequest([new(0, 0, 0), new(source.SourceId, 0, 0)]));
            Assert.Equal(WorkerErrorCode.AssemblyNotAllowed, Assert.Throws<EngineException>(() => e.LoadSource(new OpenDocumentRequest(pdf, Open))).Code);
            copy = again;
        }
        Assert.Equal(Right.Assemble, Declared(Info(copy, Open)));
        using var other = new PdfEngine();
        other.Open(new OpenDocumentRequest(Document(), null));
        Assert.Equal(WorkerErrorCode.PasswordRequired, Assert.Throws<EngineException>(() => other.LoadSource(new OpenDocumentRequest(copy, null))).Code);
        Assert.Equal(WorkerErrorCode.AssemblyNotAllowed, Assert.Throws<EngineException>(() => other.LoadSource(new OpenDocumentRequest(copy, Open))).Code);
    }

    /// <summary>Con letras fuera del inglés, la contraseña se escribe de otra forma según el cifrado.</summary>
    [Fact]
    public void APasswordWithAccents_AlsoProtectsTheCopies()
    {
        const string accented = "contraseña-ñandú";
        byte[] pdf;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(Document(), null));
            pdf = e.Protect(Request(Right.Assemble, accented));
        }
        foreach (var (_, copy) in MakeCopies(pdf, accented, Right.Assemble)) Assert.Equal(Right.Assemble, Declared(Info(copy, accented)));
    }

    /// <summary>Lo permitido se guarda sin aflojar nada: la copia sigue cifrada y con las mismas restricciones.</summary>
    [Fact]
    public void SavingWhatIsAllowed_KeepsEveryRestriction()
    {
        const Right rights = Right.Annotate | Right.Fill | Right.Assemble;
        byte[] pdf = Protected(rights), noted, turned;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(pdf, Open));
            e.AddNote(new AddNoteRequest(1, 0.5f, 0.5f, 0, "nota"));
            e.RotatePage(new RotatePageRequest(1, 1));
            noted = e.SaveWithChanges();
            turned = e.SaveWithChanges(new SaveDocumentRequest(QuarterTurns: 1));
        }
        foreach (byte[] saved in new[] { noted, turned })
        {
            Assert.Equal(rights, Declared(Info(saved, Open)));
            Assert.Equal(Right.All, Declared(Info(saved, Owner)));
            Assert.Throws<EngineException>(() => Info(saved, null));
        }
    }

    [Fact]
    public void TheTextRecognized_IsNotAdded_WithoutPermissionToModify()
    {
        byte[] pdf = Protected(Right.All & ~Right.Modify);
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf, Open));
        Assert.Contains("no permite modificarlo", Assert.Throws<EngineException>(() => e.OcrPage(new OcrPageRequest(0, "spa", false))).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Protegidos con otros programas y en las cuatro revisiones del cifrado, abiertos con cada contraseña. La más antigua (qpdf de 40 bits) no tenía permisos propios para rellenar ni
    /// para reorganizar: valen los de comentar y modificar. Lo permitido se contrastó con «qpdf --show-encryption».
    /// </summary>
    [Theory]
    [InlineData("restringido-qpdf-40", Right.Print | Right.Copy)]
    [InlineData("restringido-reportlab", Right.Print | Right.Fill | Right.Assemble)]
    [InlineData("restringido-libreoffice", Right.Print | Right.Annotate | Right.Fill)]
    [InlineData("restringido-qpdf-128", Right.Print | Right.Modify)]
    [InlineData("restringido-pypdf", Right.Print | Right.Copy)]
    [InlineData("restringido-qpdf-256", Right.Copy | Right.Fill | Right.Assemble)]
    public void ProtectedByOtherPrograms_IsHonored(string name, Right rights)
    {
        byte[] pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Restringidos", name + ".pdf"));
        string? open = name.EndsWith("256", StringComparison.Ordinal) ? null : "abrir"; // este se abre sin contraseña
        foreach (var (password, allowed) in new[] { (open, rights), ("permisos", Right.All) })
        {
            using var e = new PdfEngine();
            Assert.Equal(allowed, Declared(e.Open(new OpenDocumentRequest(pdf, password))));
            Assert.Contains("Informe", e.ExtractText(new ExtractTextRequest(0, Reading: true)).Text, StringComparison.Ordinal);
            var wrong = Differences(e, allowed, $"[{name}, {password}]");
            if (name.EndsWith("libreoffice", StringComparison.Ordinal)) wrong.RemoveAll(w => w.Contains("Index was", StringComparison.Ordinal)); // no tiene imágenes ni campos
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }
        // Y sus copias, también las de los cifrados antiguos: mismas contraseñas y mismos permisos.
        foreach (var (copyName, copy) in MakeCopies(pdf, open, rights).Where(c => rights != Right.All))
        {
            Assert.True(rights == Declared(Info(copy, open)), copyName);
            Assert.Equal(Right.All, Declared(Info(copy, "permisos")));
            if (open is not null) Assert.Throws<EngineException>(() => Info(copy, null));
        }
    }
}
