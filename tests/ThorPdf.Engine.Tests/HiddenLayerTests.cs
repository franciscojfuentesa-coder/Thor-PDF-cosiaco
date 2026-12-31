using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;
using Xunit.Abstractions;

namespace ThorPdf.Engine.Tests;

/// <summary>
/// Limpiar nunca se da por bueno si queda algo que se pidió quitar. Las capas ocultas se encuentran donde estén, también si la página hereda sus recursos del documento,
/// y lo quitado se busca otra vez en la copia terminada.
/// </summary>
public sealed class HiddenLayerTests(ITestOutputHelper output)
{
    private const string Hidden = "OCULTO-FICTICIO-8841", Seen = "VISIBLE-FICTICIO";

    private const string Everything = "/OCProperties << /OCGs [9 0 R] /D << /OFF [9 0 R] >> >>";

    private static string Text(string text) => $"BT /F1 18 Tf 60 700 Td ({text}) Tj ET";

    /// <summary>Dos páginas; la segunda no usa capas. Del 6 en adelante: fuente, contenido oculto, libre, capa y los extras desde el 10.</summary>
    private static byte[] Document(string pageResources, string inherited, string content, string page = "", string catalog = "", params byte[][] extra) => MiniPdf.Build(
    [
        MiniPdf.Obj($"<< /Type /Catalog /Pages 2 0 R {Everything} {catalog} >>"),
        MiniPdf.Obj($"<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 {inherited} >>"),
        MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] {pageResources} /Contents 5 0 R {page} >>"),
        MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 6 0 R >> >> /Contents 8 0 R >>"),
        MiniPdf.Stream("", content),
        MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
        MiniPdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << /Font << /F1 6 0 R >> >> /OC 9 0 R", Text(Hidden)),
        MiniPdf.Stream("", Text("Otra pagina")),
        MiniPdf.Obj("<< /Type /OCG /Name (Capa) >>"),
        .. extra,
    ]);

    private static readonly string Marked = $"BT /F1 18 Tf 60 700 Td ({Seen}) Tj ET /OC /Capa BDC BT /F1 18 Tf 60 600 Td ({Hidden}) Tj ET EMC";
    private const string InForm = "/Fm Do";
    private const string Fonts = "/Font << /F1 6 0 R >>";

    /// <summary>Cada lugar donde puede esconderse una capa.</summary>
    public static TheoryData<string> Places => new()
    {
        "propios", "heredados", "un dibujo", "un dibujo heredado", "un dibujo dentro de cinco", "una trama", "una máscara", "una letra dibujada",
        "una anotación", "el dibujo de una anotación", "un grupo de capas", "una capa sin tipo", "una imagen alternativa",
    };

    private static byte[] With(string place)
    {
        string layer = $"{Fonts} /Properties << /Capa 9 0 R >>", form = $"{Fonts} /XObject << /Fm 7 0 R >>";
        static byte[] Box(string resources, string content) => MiniPdf.Stream($"/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << {resources} >>", content);
        return place switch
        {
            "propios" => Document($"/Resources << {layer} >>", "", Marked),
            "heredados" => Document("", $"/Resources << {layer} >>", Marked),
            "un dibujo" => Document($"/Resources << {form} >>", "", InForm),
            "un dibujo heredado" => Document("", $"/Resources << {form} >>", InForm),
            "un dibujo dentro de cinco" => Document("/Resources << /XObject << /Fm 10 0 R >> >>", "", InForm, extra:
                [Box("/XObject << /Fm 11 0 R >>", InForm), Box("/XObject << /Fm 12 0 R >>", InForm), Box("/XObject << /Fm 13 0 R >>", InForm), Box("/XObject << /Fm 14 0 R >>", InForm), Box("/XObject << /Fm 7 0 R >>", InForm)]),
            "una trama" => Document("/Resources << /Pattern << /P 10 0 R >> >>", "", "/Pattern cs /P scn 0 0 500 500 re f", extra:
                [MiniPdf.Stream($"/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 595 842] /XStep 595 /YStep 842 /Resources << {layer} >>", Marked)]),
            "una máscara" => Document("/Resources << /ExtGState << /G 10 0 R >> >>", "", "/G gs 0 0 500 500 re f", extra:
                [MiniPdf.Obj("<< /Type /ExtGState /SMask << /S /Luminosity /G 11 0 R >> >>"), MiniPdf.Stream($"/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Group << /S /Transparency /CS /DeviceGray >> /Resources << {layer} >>", Marked)]),
            "una letra dibujada" => Document("/Resources << /Font << /F1 10 0 R >> >>", "", "BT /F1 18 Tf 60 700 Td (a) Tj ET", extra:
                [MiniPdf.Obj($"<< /Type /Font /Subtype /Type3 /FontBBox [0 0 595 842] /FontMatrix [0.001 0 0 0.001 0 0] /FirstChar 97 /LastChar 97 /Widths [600] /Encoding << /Type /Encoding /Differences [97 /a] >> /CharProcs << /a 11 0 R >> /Resources << {layer} >> >>"),
                 MiniPdf.Stream("", "600 0 d0 " + Marked)]),
            "una anotación" => Document($"/Resources << {Fonts} >>", "", $"BT /F1 18 Tf 60 700 Td ({Seen}) Tj ET", "/Annots [10 0 R]", extra:
                [MiniPdf.Obj($"<< /Type /Annot /Subtype /Square /Rect [60 60 200 200] /Contents ({Hidden}) /OC 9 0 R >>")]),
            "el dibujo de una anotación" => Document($"/Resources << {Fonts} >>", "", $"BT /F1 18 Tf 60 700 Td ({Seen}) Tj ET", "/Annots [10 0 R]", extra:
                [MiniPdf.Obj("<< /Type /Annot /Subtype /Stamp /Rect [60 60 200 200] /AP << /N 7 0 R >> >>")]),
            "un grupo de capas" => Document($"/Resources << {Fonts} /Properties << /Capa 10 0 R >> >>", "", Marked, extra: [MiniPdf.Obj("<< /Type /OCMD /OCGs [9 0 R] >>")]),
            "una capa sin tipo" => MiniPdf.Build(
            [
                MiniPdf.Obj($"<< /Type /Catalog /Pages 2 0 R {Everything} >>"), MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << {layer} >> /Contents 5 0 R >>"), MiniPdf.Obj("null"), MiniPdf.Stream("", Marked),
                MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"), MiniPdf.Obj("null"), MiniPdf.Obj("null"), MiniPdf.Obj("<< /Name (Capa) >>"),
            ]),
            "una imagen alternativa" => Document("/Resources << /XObject << /Im 10 0 R >> >>", "", "q 100 0 0 100 60 600 cm /Im Do Q", extra:
                [MiniPdf.Stream("/Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Alternates [<< /Image 11 0 R /OC 9 0 R >>]", "a"),
                 MiniPdf.Stream("/Type /XObject /Subtype /Image /Width 20 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray", Hidden)]),
            _ => throw new ArgumentException(place),
        };
    }

    private static ProcessedDocument Clean(byte[] pdf, bool layers = true, bool comments = false, bool outline = true, FormCleanup form = FormCleanup.Keep)
    {
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf, null));
        return e.Sanitize(new SanitizeRequest(comments, outline, form, layers));
    }

    private static string[] In(ProcessedDocument d, NoteSection section) => [.. d.Notes.Where((_, i) => d.Sections[i] == section)];

    [Theory]
    [MemberData(nameof(Places))]
    public void EveryPlace_IsFound_AndTheHiddenTextIsNowhereInTheCopy(string place)
    {
        byte[] pdf = With(place);
        Assert.True(QpdfDump.Contains(pdf, Hidden), "El documento de prueba debe tener el texto oculto.");
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(pdf, null));
            var report = e.InspectHidden();
            Assert.Equal((1, 1, false), (report.Layers, report.HiddenLayers, report.Incomplete));
            Assert.Equal([0], report.LayerPages); // y ninguna de más
            Assert.True(e.InspectLosses(new BuildDocumentRequest([new PagePick(0, 0, 0)])).HiddenLayers);
        }
        var clean = Clean(pdf);
        QpdfDump.AssertAbsent(clean.Pdf, Hidden);
        Assert.Equal(Verification.Complete, clean.Verification);
        Assert.NotEmpty(In(clean, NoteSection.Checked));
        Assert.Empty(In(clean, NoteSection.Attention));
        if (place != "una capa sin tipo") Assert.True(QpdfDump.Contains(clean.Pdf, "Otra pagina"));
    }

    /// <summary>Muchas páginas con los mismos recursos: se detectan todas, y no solo la primera que los mira.</summary>
    [Fact]
    public void SharedResources_AreFoundInEveryPage()
    {
        byte[] pdf = MiniPdf.Build(
        [
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [9 0 R] /D << /BaseState /OFF >> >> >>"),
            MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R 10 0 R] /Count 4 /Resources 6 0 R >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>"), MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /A 7 0 R >> >> >>"),
            MiniPdf.Obj("<< /XObject << /A 7 0 R >> >>"),
            MiniPdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /XObject << /A 7 0 R /B 8 0 R >> >>", ""), // se nombra a sí mismo
            MiniPdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 9 9] /OC 9 0 R", ""),
            MiniPdf.Obj("<< /Type /OCG /Name (Capa) >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << >> >>"),
        ]);
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf, null));
        Assert.Equal([0, 1, 2], e.InspectHidden().LayerPages);
    }

    [Fact]
    public void KeptOnPurpose_IsSaid()
    {
        var clean = Clean(With("heredados"), layers: false);
        Assert.True(QpdfDump.Contains(clean.Pdf, Hidden));
        Assert.Contains(In(clean, NoteSection.Kept), n => n.Contains("su contenido sigue en el archivo", StringComparison.Ordinal));
    }

    /// <summary>Lo que se pidió quitar no puede quedar dibujado en la imagen que reemplaza a la página.</summary>
    [Fact]
    public void WhatWasRemoved_IsNotDrawnInTheImage()
    {
        byte[] pdf = Document($"/Resources << {Fonts} /Properties << /Capa 9 0 R >> >>", "", "/OC /Capa BDC 1 0 0 rg 0 0 50 50 re f EMC", "/Annots [10 0 R 11 0 R]", "/AcroForm << /Fields [11 0 R] /DA (/F1 0 Tf 0 g) >>", extra:
        [
            MiniPdf.Obj("<< /Type /Annot /Subtype /Square /Rect [100 100 300 300] /AP << /N 12 0 R >> >>"),
            MiniPdf.Obj("<< /Type /Annot /Subtype /Widget /FT /Tx /T (Uno) /V (Dato) /Rect [100 400 300 600] /AP << /N 12 0 R >> >>"),
            MiniPdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 200 200]", "0 0 200 200 re f"),
        ]);
        Assert.Equal(0, Ink(pdf, 25, 25)); // la capa está apagada
        Assert.True(Ink(pdf, 200, 200) > 200);
        Assert.True(Ink(pdf, 200, 500) > 200);

        var clean = Clean(pdf, comments: true, form: FormCleanup.ClearValues);
        Assert.Equal(Verification.Complete, clean.Verification);
        Assert.InRange(Ink(clean.Pdf, 200, 200), 0, 3);
        Assert.InRange(Ink(clean.Pdf, 200, 500), 0, 3);
        Assert.InRange(Ink(clean.Pdf, 25, 25), 0, 3);

        var kept = Clean(pdf); // y sin pedirlo, se conservan
        Assert.True(Ink(kept.Pdf, 200, 200) > 200);
        Assert.True(Ink(kept.Pdf, 200, 500) > 200);
        Assert.InRange(Ink(kept.Pdf, 25, 25), 0, 3);
    }

    /// <summary>Cuánto se aparta del blanco un punto de la primera página, en puntos PDF desde abajo a la izquierda.</summary>
    private static int Ink(byte[] pdf, int x, int y)
    {
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf, null));
        byte[] page = e.RenderToPayload(new RenderPageRequest(0, 595, 842, 0));
        return 255 - page[MessageCodec.PageBitmapHeaderSize + ((842 - y) * 595 + x) * 4];
    }

    private const string Lines = "0.9 g 0 0 595 90 re f 0 g BT /F1 9 Tf 40 780 Td 12 TL (Primer renglon ficticio de la pagina) ' (Segundo renglon, con numeros 1234567890) ' (Tercero) ' ET 0.3 w 40 500 m 555 500 l S 40 300 200 100 re S";

    /// <summary>Páginas de todo tipo: la imagen que las reemplaza muestra lo mismo, y ninguna queda en blanco. El motor lo comprueba y aquí se mira por fuera.</summary>
    [Theory]
    [InlineData("texto y líneas", Lines, "")]
    [InlineData("girada", Lines, "/Rotate 90")]
    [InlineData("al revés", Lines, "/Rotate 180")]
    [InlineData("girada y recortada", Lines, "/Rotate 270 /CropBox [20 40 575 800]")]
    [InlineData("hoja corrida", Lines, "/CropBox [20 250 575 810]")]
    [InlineData("una palabra", "BT /F1 8 Tf 40 780 Td (Uno) Tj ET", "")]
    [InlineData("un pelo", "0.05 w 40 500 m 300 500 l S", "")]
    [InlineData("gris casi blanco", "0.985 g 100 100 300 300 re f", "")]
    [InlineData("negra", "0 g 0 0 595 842 re f", "")]
    [InlineData("rayas finas", "0.5 w 0 0 m 595 842 l S 0 842 m 595 0 l S [1 1] 0 d 0 400 m 595 400 l S", "")]
    [InlineData("letra de colores vivos", "1 0 0 rg BT /F1 7 Tf 40 780 Td 8 TL (Rojo sobre blanco, letra chica) ' 0 0 1 rg (Azul sobre blanco, letra chica) ' ET 0 0 1 rg 40 300 300 200 re f 1 0 0 rg BT /F1 7 Tf 50 400 Td (Rojo sobre azul) Tj ET", "")]
    [InlineData("foto con ruido", "RUIDO", "")]
    [InlineData("hoja muy chica", "0 g 3 3 10 10 re f", "/CropBox [0 0 20 30]")]
    [InlineData("tarjeta", "0 g BT /F1 5 Tf 10 70 Td (Tarjeta ficticia) Tj ET 0.2 w 5 5 90 60 re S", "/CropBox [0 0 100 80]")]
    [InlineData("plano grande", Lines, "/CropBox [0 0 595 842] /UserUnit 4")]
    public void TheImage_ShowsWhatThePageShowed(string kind, string content, string page)
    {
        if (content == "RUIDO")
        {
            var noise = new Random(3);
            content = "q 500 0 0 500 40 200 cm BI /W 60 /H 60 /BPC 8 /CS /RGB /F /AHx ID " + string.Concat(Enumerable.Range(0, 60 * 60 * 3).Select(_ => noise.Next(256).ToString("X2"))) + "> EI Q";
        }
        byte[] pdf = Document($"/Resources << {Fonts} /Properties << /Capa 9 0 R >> >>", "", content + " " + Marked.Replace(Seen, "", StringComparison.Ordinal), page);
        var clean = Clean(pdf);
        Assert.Equal(Verification.Complete, clean.Verification);
        Assert.DoesNotContain(In(clean, NoteSection.Removed), n => n.Contains("en blanco", StringComparison.Ordinal));
        QpdfDump.AssertAbsent(clean.Pdf, Hidden);
        for (int i = 0; i < 2; i++) // la segunda no tiene capas: queda como estaba
        {
            var (had, has) = (Look(pdf, i), Look(clean.Pdf, i));
            Assert.False(had.Blank);
            Assert.False(has.Blank);
            Assert.True(had.SameAs(has), $"{kind}, página {i + 1}: una parte cambió {Change(had, has):0.000} de 255.");
        }
        output.WriteLine($"[MEDICION] Imagen de la página, {kind}: la parte que más cambia, {Change(Look(pdf, 0), Look(clean.Pdf, 0)):0.000} de 255");
    }

    private static double Change(PdfEngine.PageLook a, PdfEngine.PageLook b) => a.Ink.Zip(b.Ink, (x, y) => Math.Abs(x - y)).Max();

    private static PdfEngine.PageLook Look(byte[] pdf, int page)
    {
        using var e = new PdfEngine();
        var size = e.Open(new OpenDocumentRequest(pdf, null)).Pages[page];
        // Con los puntos que tiene la imagen, 200 por pulgada: con otros, las líneas finas se ven distintas.
        int width = (int)Math.Ceiling(size.WidthPt * 200 / 72), height = (int)Math.Ceiling(size.HeightPt * 200 / 72);
        return PdfEngine.LookOf(e.RenderToPayload(new RenderPageRequest(page, width, height, 0)), width, height, 0);
    }

    /// <summary>Una imagen a la que le falta algo no se acepta: ni en blanco, ni con un renglón menos, ni corrida, ni con otro dibujo.</summary>
    [Fact]
    public void AnImageThatLostSomething_IsNotAccepted()
    {
        static PdfEngine.PageLook Of(string content) => Look(Document($"/Resources << {Fonts} >>", "", content), 0);
        static string Rows(int skip = -1, int down = 0) => string.Concat(Enumerable.Range(0, 5).Where(i => i != skip).Select(i => $"BT /F1 11 Tf 60 {700 - 15 * i - down} Td (Renglon ficticio numero {i} de la pagina) Tj ET "));
        Assert.True(Of(Rows()).SameAs(Of(Rows())));
        Assert.False(Of(Rows()).SameAs(Of("")));
        for (int i = 0; i < 5; i++) Assert.False(Of(Rows()).SameAs(Of(Rows(skip: i))), $"Falta el renglón {i}.");
        Assert.False(Of(Rows()).SameAs(Of(Rows(down: 40))));
        Assert.False(Of("BT /F1 8 Tf 40 780 Td (Uno) Tj ET").SameAs(Of("")));
        Assert.False(Of("0 g 0 0 595 842 re f").SameAs(Of("")));
        Assert.False(Of("").SameAs(Of(Rows())));
        Assert.True(Of("").Blank);
    }

    /// <summary>Una página que solo tenía lo oculto queda en blanco, y se dice.</summary>
    [Fact]
    public void APageLeftBlank_IsSaid()
    {
        var clean = Clean(Document($"/Resources << {Fonts} /Properties << /Capa 9 0 R >> >>", "", $"/OC /Capa BDC BT /F1 18 Tf 60 600 Td ({Hidden}) Tj ET EMC"));
        Assert.Equal(Verification.Complete, clean.Verification);
        QpdfDump.AssertAbsent(clean.Pdf, Hidden);
        Assert.Contains(In(clean, NoteSection.Removed), n => n.StartsWith("1 página(s) con capas quedaron en blanco", StringComparison.Ordinal) && n.EndsWith("es la 1.", StringComparison.Ordinal));
        Assert.False(Look(clean.Pdf, 1).Blank);
    }

    /// <summary>La estructura de accesibilidad puede repetir lo que decía la capa.</summary>
    [Fact]
    public void WhatTheStructureRepeats_IsRemovedToo()
    {
        var clean = Clean(Document($"/Resources << {Fonts} /Properties << /Capa 9 0 R >> >>", "", Marked, catalog: "/MarkInfo << /Marked true >> /StructTreeRoot 10 0 R", extra:
            [MiniPdf.Obj("<< /Type /StructTreeRoot /K 11 0 R >>"), MiniPdf.Obj($"<< /Type /StructElem /S /P /P 10 0 R /Pg 3 0 R /ActualText ({Hidden}) >>")]));
        QpdfDump.AssertAbsent(clean.Pdf, Hidden);
        Assert.Equal(Verification.Complete, clean.Verification);
        Assert.Contains(In(clean, NoteSection.Removed), n => n.Contains("accesibilidad", StringComparison.Ordinal));
    }

    /// <summary>Una capa que ninguna página usa, pero sigue en el archivo con su contenido, no es una limpieza terminada.</summary>
    [Fact]
    public void ALayerStillInTheFile_IsNeverASuccess()
    {
        var clean = Clean(Document($"/Resources << {Fonts} /Properties << /Capa 9 0 R >> >>", "", Marked, catalog: "/ViewerPreferences 10 0 R", extra: [MiniPdf.Obj("<< /Guardado 7 0 R >>")]));
        Assert.True(QpdfDump.Contains(clean.Pdf, Hidden));
        Assert.Equal(Verification.Failed, clean.Verification);
        Assert.Empty(In(clean, NoteSection.Checked));
        Assert.Contains(In(clean, NoteSection.Attention), n => n.Contains("capas", StringComparison.Ordinal));
    }

    /// <summary>Un comentario quitado puede seguir en el archivo si algo más lo nombra.</summary>
    [Fact]
    public void RemovedComments_LeaveNothingBehind()
    {
        byte[] pdf = Document($"/Resources << {Fonts} >>", "", Seen, "/Annots [10 0 R 11 0 R 12 0 R]", "/StructTreeRoot 13 0 R", extra:
        [
            MiniPdf.Obj($"<< /Type /Annot /Subtype /Text /Rect [0 0 9 9] /Contents ({Hidden}) /T ({Hidden}) /Popup 11 0 R >>"),
            MiniPdf.Obj("<< /Type /Annot /Subtype /Popup /Rect [0 0 9 9] /Parent 10 0 R >>"),
            MiniPdf.Obj("<< /Type /Annot /Subtype /Link /Rect [0 0 9 9] /A << /S /URI /URI (https://example.org) >> >>"),
            MiniPdf.Obj("<< /Type /StructTreeRoot /K << /Type /StructElem /S /Annot /P 13 0 R /K [<< /Type /OBJR /Obj 10 0 R >> << /Type /OBJR /Obj 14 0 R >>] >> >>"),
            MiniPdf.Obj($"<< /Type /Annot /Subtype /FreeText /Rect [0 0 9 9] /Contents ({Hidden}) /IRT 10 0 R >>"), // una respuesta que ninguna página muestra
        ]);
        var clean = Clean(pdf, layers: false, comments: true);
        QpdfDump.AssertAbsent(clean.Pdf, Hidden);
        Assert.Equal(Verification.Complete, clean.Verification);
        Assert.True(QpdfDump.Contains(clean.Pdf, "https://example.org"));
        Assert.True(QpdfDump.Contains(clean.Pdf, "/StructTreeRoot"));
    }

    /// <summary>Un campo que el formulario no nombra también se vacía, y una casilla no pierde su dibujo.</summary>
    [Fact]
    public void ClearedValues_IncludeFieldsTheFormDoesNotList()
    {
        byte[] pdf = Document($"/Resources << {Fonts} >>", "", Seen, "/Annots [10 0 R 11 0 R 12 0 R]", "/AcroForm << /Fields [10 0 R] /DA (/Helv 0 Tf 0 g) >>", extra:
        [
            MiniPdf.Obj($"<< /Type /Annot /Subtype /Widget /FT /Tx /T (Uno) /V ({Hidden}) /Rect [0 0 90 20] >>"),
            MiniPdf.Obj($"<< /Type /Annot /Subtype /Widget /FT /Tx /T (Dos) /V ({Hidden}) /Rect [0 30 90 50] /AP << /N 7 0 R >> >>"),
            MiniPdf.Obj("<< /Type /Annot /Subtype /Widget /Parent 13 0 R /V /Si /AS /Si /Rect [0 60 20 80] /AP << /N << /Si 14 0 R /Off 14 0 R >> >> >>"),
            MiniPdf.Obj("<< /FT /Btn /T (Tres) /Kids [12 0 R] >>"),
            MiniPdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 20 20]", "0 0 20 20 re S"),
        ]);
        var clean = Clean(pdf, layers: false, form: FormCleanup.ClearValues);
        QpdfDump.AssertAbsent(clean.Pdf, Hidden);
        Assert.Equal(Verification.Complete, clean.Verification);
        Assert.True(QpdfDump.Contains(clean.Pdf, "0 0 20 20 re"));
        Assert.True(QpdfDump.Contains(clean.Pdf, "/AS /Off"));
    }

    /// <summary>El índice que se pidió quitar no queda, y si se conserva se dice.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheOutline_FollowsTheChoice(bool keep)
    {
        var clean = Clean(Document($"/Resources << {Fonts} >>", "", Seen, catalog: "/Outlines 10 0 R", extra:
            [MiniPdf.Obj("<< /Type /Outlines /First 11 0 R /Last 11 0 R /Count 1 >>"), MiniPdf.Obj($"<< /Title ({Hidden}) /Parent 10 0 R >>")]), layers: false, outline: keep);
        Assert.Equal(keep, QpdfDump.Contains(clean.Pdf, Hidden));
        Assert.Equal(Verification.Complete, clean.Verification);
        Assert.Contains("El índice (marcadores).", In(clean, keep ? NoteSection.Kept : NoteSection.Removed));
    }
}
