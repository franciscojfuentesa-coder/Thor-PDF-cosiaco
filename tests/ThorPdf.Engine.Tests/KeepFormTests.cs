using System.Text;
using System.Text.RegularExpressions;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Pages;
using ThorPdf.Worker;
using Xunit;
using static ThorPdf.Engine.Tests.MiniPdf;

namespace ThorPdf.Engine.Tests;

/// <summary>
/// Un documento armado con páginas de otros conserva su formulario: se reconoce, se puede rellenar y no pierde lo escrito. Antes quedaban los recuadros a la vista, pero ningún programa los
/// tomaba por campos (INC-001: insertar un PDF con formulario dentro de otro).
/// </summary>
public sealed class KeepFormTests
{
    private const string Letter = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";
    private const string Typewriter = "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>";

    /// <summary>
    /// Dos páginas con de todo: «persona.nombre» y «persona.rut» comparten su padre, «firma.fecha» tiene un recuadro en cada página, opciones, casilla, lista y un campo escrito dentro de la
    /// lista de anotaciones. La letra /F1 es la que se pida.
    /// </summary>
    internal static byte[] Rich(string value = "Ana Ficticia", string font = Letter, string form = "", string extra = "") => Build(
    [
        Obj($"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [10 0 R 13 0 R 16 0 R 19 0 R 20 0 R] /DA (/F1 11 Tf 0 0 1 rg) /DR << /Font << /F1 5 0 R >> >> {form} >> >>"),
        Obj("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>"),
        Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 6 0 R /Annots [11 0 R 12 0 R 14 0 R 17 0 R 18 0 R 19 0 R 20 0 R] >>"),
        Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 7 0 R /Annots [15 0 R] >>"),
        Obj(font),
        Stream("", "BT /F1 12 Tf 72 780 Td (Ficha) Tj ET"),
        Stream("", "BT /F1 12 Tf 72 780 Td (Ficha, segunda hoja) Tj ET"),
        Stream("/Type /XObject /Subtype /Form /BBox [0 0 14 14]", "0 0 14 14 re S 2 2 10 10 re f"),
        Stream("/Type /XObject /Subtype /Form /BBox [0 0 14 14]", "0 0 14 14 re S"),
        Obj("<< /T (persona) /Kids [11 0 R 12 0 R] /FT /Tx >>"),
        Obj($"<< /Type /Annot /Subtype /Widget /Parent 10 0 R /T (nombre) /TU (Nombre completo) /Ff 2 /MaxLen 60 /V ({value}) /Rect [72 700 300 720] /F 4 /P 3 0 R /AA << /K << /S /JavaScript /JS (AFSpecial_Keystroke\\(0\\)) >> >> >>"),
        Obj("<< /Type /Annot /Subtype /Widget /Parent 10 0 R /T (rut) /Q 1 /DA (/F1 9 Tf 1 0 0 rg) /V (1-9) /Rect [72 670 200 690] /F 4 /P 3 0 R >>"),
        Obj("<< /T (fecha) /FT /Tx /V (3 de marzo) /Kids [14 0 R 15 0 R] >>"),
        Obj("<< /Type /Annot /Subtype /Widget /Parent 13 0 R /Rect [72 640 200 660] /F 4 /P 3 0 R >>"),
        Obj("<< /Type /Annot /Subtype /Widget /Parent 13 0 R /Rect [72 640 200 660] /F 4 /P 4 0 R >>"),
        Obj("<< /T (color) /FT /Btn /Ff 49152 /V /Azul /Kids [17 0 R 18 0 R] >>"),
        Obj("<< /Type /Annot /Subtype /Widget /Parent 16 0 R /AS /Off /Rect [72 600 86 614] /F 4 /AP << /N << /Rojo 8 0 R /Off 9 0 R >> >> >>"),
        Obj("<< /Type /Annot /Subtype /Widget /Parent 16 0 R /AS /Azul /Rect [92 600 106 614] /F 4 /AP << /N << /Azul 8 0 R /Off 9 0 R >> >> >>"),
        Obj("<< /Type /Annot /Subtype /Widget /T (acepta) /FT /Btn /V /Si /AS /Si /Rect [72 570 86 584] /F 4 /AP << /N << /Si 8 0 R /Off 9 0 R >> >> >>"),
        Obj("<< /Type /Annot /Subtype /Widget /T (region) /FT /Ch /Ff 131072 /Opt [(Norte) (Centro) (Sur)] /V (Centro) /Rect [72 540 200 560] /F 4 >>"),
        .. extra.Length > 0 ? new[] { Obj(extra) } : [],
    ]);

    private static byte[] Text(int pages) => Core.Pdf.TestDocument.Build(pages);

    private static byte[] Join(byte[] open, byte[][] others, Func<int[], PagePick[]> picks, Action<PdfEngine>? before = null)
    {
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(open, null));
        before?.Invoke(e);
        int[] sources = [.. others.Select(o => e.LoadSource(new OpenDocumentRequest(o, null)).SourceId)];
        return e.BuildDocument(new BuildDocumentRequest(picks(sources)));
    }

    private static Dictionary<string, FormFieldInfo[]> Fields(byte[] pdf, FormKind kind = FormKind.AcroForm)
    {
        using var e = new PdfEngine();
        Assert.Equal(kind, e.Open(new OpenDocumentRequest(pdf, null)).Form);
        return e.ListFormFields().Items.GroupBy(f => f.Name).ToDictionary(g => g.Key, g => g.ToArray());
    }

    private static string Plain(byte[] pdf) => Encoding.Latin1.GetString(QpdfDump.Uncompressed(pdf, strict: true)); // qpdf no tiene nada que reparar

    /// <summary>El caso de Francisco: un documento corriente, y un formulario insertado en medio.</summary>
    [Fact]
    public void AFormInsertedIntoAnotherDocument_IsStillAForm()
    {
        byte[] joined = Join(Text(2), [Rich()], s => [new(0, 0, 0), new(s[0], 0, 0), new(s[0], 1, 0), new(0, 1, 0)]);
        var fields = Fields(joined);
        Assert.Equal(["acepta", "color", "fecha", "persona.nombre", "persona.rut", "region"], fields.Keys.Order(StringComparer.Ordinal));
        var name = fields["persona.nombre"].Single();
        Assert.Equal((1, "Ana Ficticia", "Nombre completo", 2, FormFieldType.Text), (name.PageIndex, name.Value, name.Label, name.Flags, name.Type));
        Assert.Equal("1-9", fields["persona.rut"].Single().Value);
        Assert.Equal([1, 2], fields["fecha"].Select(f => f.PageIndex)); // el mismo campo en las dos páginas
        Assert.All(fields["fecha"], f => Assert.Equal("3 de marzo", f.Value));
        Assert.Equal([("Rojo", false), ("Azul", true)], fields["color"].Select(f => (f.ExportValue, f.IsChecked)));
        Assert.True(fields["acepta"].Single().IsChecked);
        Assert.Equal(["Norte", "Centro", "Sur"], fields["region"].Single().Options);
        Assert.Equal("Centro", fields["region"].Single().Value);
        string text = Plain(joined);
        Assert.Contains("/MaxLen 60", text, StringComparison.Ordinal);
        Assert.Contains("AFSpecial_Keystroke", text, StringComparison.Ordinal); // las reglas del campo siguen: THOR no las ejecuta, otros programas sí
        Assert.Contains("(/F1 11 Tf 0 0 1 rg)", text, StringComparison.Ordinal);
    }

    /// <summary>No basta con que aparezcan: se rellenan, se guardan y vuelven, también en el que tiene un recuadro en dos páginas.</summary>
    [Fact]
    public void TheFieldsOfTheNewDocument_CanBeFilledAndSaved()
    {
        byte[] joined = Join(Text(1), [Rich()], s => [new(s[0], 0, 0), new(0, 0, 0), new(s[0], 1, 0)]);
        byte[] saved;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(joined, null));
            FormFieldInfo Field(string name, int at = 0) => e.ListFormFields().Items.Where(f => f.Name == name).ElementAt(at);
            void Write(FormFieldInfo f, string text) => e.SetFormField(new SetFormFieldRequest(f.PageIndex, f.Index, FormFieldAction.SetText, text, false, 0));
            Write(Field("persona.nombre"), "Benito Inventado");
            Write(Field("fecha", 1), "9 de abril");
            Assert.All(e.ListFormFields().Items.Where(f => f.Name == "fecha"), f => Assert.Equal("9 de abril", f.Value));
            saved = e.SaveWithChanges(new SaveDocumentRequest(false, 0));
        }
        var fields = Fields(saved);
        Assert.Equal("Benito Inventado", fields["persona.nombre"].Single().Value);
        Assert.All(fields["fecha"], f => Assert.Equal("9 de abril", f.Value));
        Assert.Equal("1-9", fields["persona.rut"].Single().Value);
    }

    /// <summary>Lo escrito y todavía sin guardar va en la copia, también cuando el valor lo comparten varios recuadros.</summary>
    [Fact]
    public void UnsavedValues_GoWithThePages()
    {
        byte[] made = Join(Rich(), [], _ => [new(0, 1, 0), new(0, 0, 1)], e =>
        {
            foreach (var (name, text) in new[] { ("fecha", "sin guardar"), ("persona.nombre", "Carla") })
            {
                var f = e.ListFormFields().Items.First(x => x.Name == name);
                e.SetFormField(new SetFormFieldRequest(f.PageIndex, f.Index, FormFieldAction.SetText, text, false, 0));
            }
        });
        var fields = Fields(made);
        Assert.Equal(["sin guardar", "sin guardar"], fields["fecha"].Select(f => f.Value));
        Assert.Equal("Carla", fields["persona.nombre"].Single().Value);
        Assert.Equal([0, 1], fields["fecha"].Select(f => f.PageIndex));
    }

    /// <summary>Dos fichas iguales con datos distintos: si los campos quedaran con el mismo nombre, serían uno solo y una perdería los suyos.</summary>
    [Fact]
    public void TwoFormsWithTheSameNames_KeepTheirOwnValues()
    {
        byte[] joined = Join(Rich("Ana"), [Rich("Berta"), Rich("Celia")], s => [new(s[1], 0, 0), new(0, 0, 0), new(0, 1, 0), new(s[0], 0, 0), new(s[0], 1, 0)]);
        var fields = Fields(joined);
        Assert.Equal((1, "Ana"), (fields["persona.nombre"].Single().PageIndex, fields["persona.nombre"].Single().Value)); // el documento abierto conserva sus nombres
        Assert.Equal((3, "Berta"), (fields["persona_2.nombre"].Single().PageIndex, fields["persona_2.nombre"].Single().Value));
        Assert.Equal((0, "Celia"), (fields["persona_3.nombre"].Single().PageIndex, fields["persona_3.nombre"].Single().Value));
        Assert.Equal([1, 2], fields["fecha"].Select(f => f.PageIndex));
        Assert.Equal([3, 4], fields["fecha_2"].Select(f => f.PageIndex));
        Assert.Equal(6 * 3, fields.Count);

        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(joined, null));
        var second = fields["fecha_2"][0];
        e.SetFormField(new SetFormFieldRequest(second.PageIndex, second.Index, FormFieldAction.SetText, "otra", false, 0));
        Assert.Equal(["3 de marzo", "otra", "3 de marzo"], new[] { "fecha", "fecha_2", "fecha_3" }.Select(n => e.ListFormFields().Items.First(f => f.Name == n).Value));
    }

    [Fact]
    public void ADuplicatedPage_CanBeFilledDifferently()
    {
        byte[] made = Join(Rich(), [], _ => [new(0, 0, 0), new(0, 0, 0), new(0, 1, 0)]);
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(made, null));
        var copy = e.ListFormFields().Items.Single(f => f.Name == "persona_2.nombre");
        Assert.Equal((1, "Ana Ficticia"), (copy.PageIndex, copy.Value));
        e.SetFormField(new SetFormFieldRequest(copy.PageIndex, copy.Index, FormFieldAction.SetText, "Diego", false, 0));
        Assert.Equal(["Ana Ficticia", "Diego"], e.ListFormFields().Items.Where(f => f.Name.EndsWith(".nombre", StringComparison.Ordinal)).Select(f => f.Value));
        Plain(made);
    }

    /// <summary>«F1» es Helvetica en uno y Courier en el otro: cada campo sigue usando la suya, también el que no dice su letra y tomaba la del formulario.</summary>
    [Fact]
    public void EachFieldKeepsItsOwnFont()
    {
        string text = Plain(Join(Rich(), [Rich(font: Typewriter, form: "/Q 2")], s => [new(0, 0, 0), new(s[0], 0, 0)]));
        Assert.Contains("(/F1_2 9 Tf 1 0 0 rg)", text, StringComparison.Ordinal);
        Assert.Contains("(/F1 9 Tf 1 0 0 rg)", text, StringComparison.Ordinal);
        Assert.Contains("(/F1_2 11 Tf 0 0 1 rg)", text, StringComparison.Ordinal); // la del formulario, escrita ahora en sus campos
        Assert.Contains("/Q 2", text, StringComparison.Ordinal);
        string fonts = Regex.Match(text, @"/DR <<\s*/Font <<(.*?)>>", RegexOptions.Singleline).Groups[1].Value;
        string Named(string name) => Regex.Match(text, $@"\n{Regex.Match(fonts, name + @" (\d+) 0 R").Groups[1].Value} 0 obj\n<<(.*?)>>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Contains("/Helvetica", Named("/F1"), StringComparison.Ordinal);
        Assert.Contains("/Courier", Named("/F1_2"), StringComparison.Ordinal);
        // Con la misma letra no hace falta cambiar nada.
        Assert.DoesNotContain("F1_2", Plain(Join(Rich(), [Rich()], s => [new(0, 0, 0), new(s[0], 0, 0)])), StringComparison.Ordinal);
    }

    /// <summary>Solo van los campos de las páginas elegidas: lo escrito en las demás no puede quedar escondido en la copia.</summary>
    [Fact]
    public void WhatIsOnOtherPages_IsNotLeftInside()
    {
        byte[] second = Join(Rich("DATO-DE-LA-PRIMERA"), [], _ => [new(0, 1, 0)]);
        Assert.Equal(["fecha"], Fields(second).Keys);
        QpdfDump.AssertAbsent(second, "DATO-DE-LA-PRIMERA");
        Assert.DoesNotContain("persona", Plain(second), StringComparison.Ordinal);
        // Sin campos en las páginas elegidas no hay formulario.
        byte[] none = Join(Rich("OTRO-DATO"), [Text(1)], s => [new(s[0], 0, 0)]);
        Assert.Empty(Fields(none, FormKind.None));
        QpdfDump.AssertAbsent(none, "OTRO-DATO");
    }

    /// <summary>Una firma no vale en un documento nuevo. Queda su dibujo, y nada que otro programa pueda presentar como firma; el recuadro para firmar, sin firma, sí sigue.</summary>
    [Fact]
    public void ASignature_StaysOnlyAsADrawing()
    {
        byte[] Signed(string value) => Build(
        [
            Obj("<< /Type /Catalog /Pages 2 0 R /AcroForm << /SigFlags 3 /Fields [5 0 R 7 0 R] >> >>"),
            Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Annots [5 0 R 7 0 R] >>"),
            Stream("", "0 0 10 10 re f"),
            Obj($"<< /Type /Annot /Subtype /Widget /FT /Sig /T (firma) {value} /Rect [72 700 300 720] /F 4 /AP << /N 6 0 R >> >>"),
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 228 20]", "0 0 228 20 re S"),
            Obj("<< /Type /Annot /Subtype /Widget /FT /Tx /T (cargo) /V (Jefa) /Rect [72 600 300 620] /F 4 /DA (/Helv 0 Tf 0 g) >>"),
        ]);
        string signed = Plain(Join(Text(1), [Signed("/V << /Type /Sig /Filter /Adobe.PPKLite /ByteRange [0 1 2 3] /Contents <00> >>")], s => [new(s[0], 0, 0)]));
        Assert.DoesNotContain("/Sig", signed, StringComparison.Ordinal);
        Assert.DoesNotContain("/ByteRange", signed, StringComparison.Ordinal);
        Assert.Contains("0 0 228 20 re S", signed, StringComparison.Ordinal);
        Assert.Contains("(cargo)", signed, StringComparison.Ordinal);
        Assert.Contains("/FT /Sig", Plain(Join(Text(1), [Signed("")], s => [new(s[0], 0, 0)])), StringComparison.Ordinal);
    }

    /// <summary>De un XFA quedan sus campos corrientes, que se pueden rellenar; la parte XFA no, y se avisa. El orden de cálculo se mantiene.</summary>
    [Fact]
    public void XfaAndCalculationOrder()
    {
        byte[] xfa = Rich(form: "/XFA 21 0 R /CO [20 0 R 11 0 R]", extra: "(plantilla-xfa)");
        byte[] joined = Join(Text(1), [xfa], s => [new(0, 0, 0), new(s[0], 0, 0)]);
        Assert.Equal(6, Fields(joined).Count);
        string text = Plain(joined);
        Assert.DoesNotContain("/XFA", text, StringComparison.Ordinal);
        Assert.Matches(@"/CO \[\s*\d+ 0 R\s+\d+ 0 R\s*\]", text);
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(Text(1), null));
        int source = e.LoadSource(new OpenDocumentRequest(xfa, null)).SourceId, plain = e.LoadSource(new OpenDocumentRequest(Rich(), null)).SourceId;
        Assert.True(e.InspectLosses(new BuildDocumentRequest([new(source, 0, 0)])).Form);
        Assert.Equal(new DocumentLosses(), e.InspectLosses(new BuildDocumentRequest([new(plain, 0, 0), new(plain, 1, 0)])));
    }

    /// <summary>Cambiar el tamaño de la hoja mueve los recuadros con el contenido, y siguen siendo campos.</summary>
    [Fact]
    public void ResizedAndBlankPages_KeepTheFieldsInPlace()
    {
        byte[] made = Join(Rich(), [], _ => [PagePick.Blank(300, 300), new(0, 0, 0) { Shape = new PageShape(0, 0, 0, 0, 297.5f, 421, Scale: true) }]);
        var name = Fields(made)["persona.nombre"].Single();
        var before = Fields(Rich())["persona.nombre"].Single();
        Assert.Equal((1, "Ana Ficticia"), (name.PageIndex, name.Value));
        Assert.Equal(before.Bounds.X, name.Bounds.X, 0.01f);
        Assert.Equal(before.Bounds.Y, name.Bounds.Y, 0.01f);
        Plain(made);
    }

    /// <summary>Los recuadros pueden ir escritos dentro de la página, sin objeto propio, y el padre repetir la vuelta sin fin.</summary>
    [Fact]
    public void UnusualForms_AreKeptOrRefused_ButNeverHang()
    {
        byte[] inside = Build(
        [
            Obj("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] /DR << /Font << /Helv 6 0 R >> >> /DA (/Helv 0 Tf 0 g) >> >>"),
            Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Annots [ << /Type /Annot /Subtype /Widget /Parent 5 0 R /Rect [72 700 300 720] /F 4 >> ] >>"),
            Stream("", "0 0 10 10 re f"),
            Obj("<< /T (suelto) /FT /Tx /V (dentro) /Parent 5 0 R >>"),
            Obj(Letter),
        ]);
        byte[] joined = Join(Text(1), [inside], s => [new(s[0], 0, 0), new(0, 0, 0)]);
        Assert.Equal("dentro", Fields(joined)["suelto"].Single().Value);
        Plain(joined);
    }

    /// <summary>Comprimir también arma el documento de nuevo.</summary>
    [Fact]
    public void Compressing_KeepsTheForm()
    {
        byte[] small;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(Rich(), null));
            small = e.Compress(new CompressRequest(150, 70)).Pdf;
        }
        Assert.Equal(6, Fields(small).Count);
        Plain(small);
    }

    /// <summary>Al dividir, cada parte tiene los suyos; volver a juntarlas no deja campos de más ni sin nombre.</summary>
    [Fact]
    public void SplitAndJoinedAgain()
    {
        byte[] first = Join(Rich(), [], _ => [new(0, 0, 0)]), second = Join(Rich(), [], _ => [new(0, 1, 0)]);
        Assert.Equal("3 de marzo", Fields(first)["fecha"].Single().Value);
        Assert.Equal("3 de marzo", Fields(second)["fecha"].Single().Value);
        var again = Fields(Join(first, [second], s => [new(0, 0, 0), new(s[0], 0, 0)]));
        Assert.Equal(7, again.Count);
        Assert.Equal("3 de marzo", again["fecha_2"].Single().Value);
    }
}
