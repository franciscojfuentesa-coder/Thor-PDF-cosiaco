using System.Buffers.Binary;
using System.Text;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Pdf;
using ThorPdf.Worker;
using Xunit;

namespace ThorPdf.Engine.Tests;

/// <summary>Los PDF que THOR escribe desde cero para sus informes: bien formados para un lector estricto, con el texto tal como se escribió y a la vista donde corresponde.</summary>
public class TextPdfTests
{
    /// <summary>Lo mínimo de una fuente TrueType para elegir letras y saber cuánto avanzan. En THOR lo hace WPF.</summary>
    private sealed class Face
    {
        private readonly byte[] _data;
        private readonly Dictionary<string, int> _tables = [];
        private readonly int _map, _long, _unit;

        public Face(byte[] data)
        {
            _data = data;
            for (int i = 0; i < U16(4); i++) _tables[Encoding.ASCII.GetString(data, 12 + i * 16, 4)] = (int)U32(12 + i * 16 + 8);
            _unit = U16(_tables["head"] + 18);
            _long = U16(_tables["hhea"] + 34);
            int cmap = _tables["cmap"];
            for (int i = 0; i < U16(cmap + 2); i++) if (U16(cmap + 4 + i * 8) == 3 && U16(cmap + 6 + i * 8) == 1) _map = cmap + (int)U32(cmap + 8 + i * 8);
            Pdf = new PdfFont("Prueba Sans", _ => data, Width, 905, -212, 716, false, false);
        }

        public PdfFont Pdf { get; }

        private int U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(at));

        private uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(at));

        public int Width(ushort glyph) => (int)Math.Round(U16(_tables["hmtx"] + Math.Min(glyph, _long - 1) * 4) * 1000.0 / _unit);

        public ushort Glyph(char letter)
        {
            int count = U16(_map + 6) / 2, ends = _map + 14, starts = ends + count * 2 + 2, deltas = starts + count * 2, offsets = deltas + count * 2;
            for (int i = 0; i < count; i++)
            {
                if (U16(ends + i * 2) < letter) continue;
                if (U16(starts + i * 2) > letter) return 0;
                int offset = U16(offsets + i * 2);
                if (offset == 0) return (ushort)(letter + U16(deltas + i * 2));
                int glyph = U16(offsets + i * 2 + offset + (letter - U16(starts + i * 2)) * 2);
                return glyph == 0 ? (ushort)0 : (ushort)(glyph + U16(deltas + i * 2));
            }
            return 0;
        }

        public List<PdfGlyph> Write(string text, double size, double extra = 0) => [.. text.Select(c => new PdfGlyph(Glyph(c), c.ToString(), Width(Glyph(c)) * size / 1000 + extra))];
    }

    private static Face Load() => new(File.ReadAllBytes(new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf"), "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf" }.First(File.Exists)));

    private static string TextOf(PdfEngine e, int page) => string.Concat(e.ExtractText(new ExtractTextRequest(page)).Text.Where(c => c != '\r'));

    [Fact]
    public void WhatIsWritten_IsWhatIsReadAndCopied()
    {
        var face = Load();
        var pdf = new TextPdf(794, 1123, "Informe de «prueba»", "es-CL");
        string[] lines = ["Título: áéíóú ÑÜ ¿sí? ¡no!", "=cmd|' /C calc'!A0 «comillas» y “otras” — € 1.500", "espacio\u00a0duro y espacio común", "(paréntesis) \\ <ángulos> [corchetes]"];
        for (int page = 0; page < 3; page++)
        {
            pdf.NewPage();
            for (int i = 0; i < lines.Length; i++) pdf.Text(face.Pdf, 16, 56, 80 + i * 30, face.Write(lines[i], 16, extra: i * 0.3));
            pdf.Text(face.Pdf, 12, 56, 1080, face.Write($"Hoja {page + 1}", 12), 0x1F4FD8);
        }
        byte[] made = pdf.Build();
        _ = QpdfDump.Uncompressed(made, null, strict: true);

        using var e = new PdfEngine();
        Assert.Equal(3, e.Open(new OpenDocumentRequest(made, null)).Pages.Length);
        for (int page = 0; page < 3; page++)
        {
            string text = TextOf(e, page);
            foreach (string line in lines) Assert.Contains(line, text, StringComparison.Ordinal);
            Assert.Contains($"Hoja {page + 1}", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void EverythingIsWhereItWasPut()
    {
        var face = Load();
        var pdf = new TextPdf(600, 800, "Lugares", "es");
        pdf.NewPage();
        pdf.Fill(100, 200, 50, 20, 0xFF0000);
        pdf.Text(face.Pdf, 40, 300, 440, face.Write("HHHH", 40), 0x0000FF);
        pdf.Shape([('m', [400, 600]), ('l', [450, 600]), ('l', [450, 650]), ('l', [400, 650]), ('h', [])], 0x00FF00, evenOdd: false);
        using var e = new PdfEngine();
        var size = e.Open(new OpenDocumentRequest(pdf.Build(), null)).Pages[0];
        Assert.Equal((450.0, 600.0), (Math.Round(size.WidthPt), Math.Round(size.HeightPt)));
        byte[] shown = e.RenderToPayload(new RenderPageRequest(0, 600, 800, 0));
        var red = Area(2);
        var blue = Area(0);
        var green = Area(1);
        Near((100, 200, 149, 219), red);
        Near((400, 600, 449, 649), green);
        Assert.InRange(blue.Bottom, 437, 441);
        Assert.InRange(blue.Top, 409, 414); // la altura de una mayúscula
        Assert.InRange(blue.Left, 300, 306);

        (int Left, int Top, int Right, int Bottom) Area(int channel)
        {
            var found = (Left: int.MaxValue, Top: int.MaxValue, Right: 0, Bottom: 0);
            for (int i = 0; i < 600 * 800; i++)
            {
                int at = MessageCodec.PageBitmapHeaderSize + i * 4;
                if (shown[at + channel] < 200 || Enumerable.Range(0, 3).Any(c => c != channel && shown[at + c] > 60)) continue;
                found = (Math.Min(found.Left, i % 600), Math.Min(found.Top, i / 600), Math.Max(found.Right, i % 600), Math.Max(found.Bottom, i / 600));
            }
            return found;
        }
        static void Near((int, int, int, int) expected, (int, int, int, int) actual) =>
            Assert.True(Math.Abs(expected.Item1 - actual.Item1) < 2 && Math.Abs(expected.Item2 - actual.Item2) < 2 && Math.Abs(expected.Item3 - actual.Item3) < 2 && Math.Abs(expected.Item4 - actual.Item4) < 2, $"{expected} ≠ {actual}");
    }

    /// <summary>Varias letras en un solo dibujo, y un dibujo que no es ninguna letra: el texto sigue completo y sin nada de más.</summary>
    [Fact]
    public void JoinedLetters_AreCopiedAsLetters()
    {
        var face = Load();
        var pdf = new TextPdf(600, 800, "Unidas", "es");
        pdf.NewPage();
        var glyphs = face.Write("o", 20);
        glyphs.Add(new PdfGlyph(face.Glyph('f'), "fi", face.Width(face.Glyph('f')) * 20 / 1000.0));
        glyphs.AddRange(face.Write("cina", 20));
        glyphs.Add(new PdfGlyph(face.Glyph('e'), "e\u0301", face.Width(face.Glyph('e')) * 20 / 1000.0));
        glyphs.Add(new PdfGlyph(face.Glyph('´'), "", 0, Dx: -9, Dy: 2));
        pdf.Text(face.Pdf, 20, 50, 100, glyphs);
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf.Build(), null));
        Assert.Equal("oficinae\u0301", TextOf(e, 0).Replace("\u200B", "", StringComparison.Ordinal).Trim());
    }

    [Fact]
    public void WithoutSheets_ThereIsNoDocument() => Assert.Throws<InvalidOperationException>(() => new TextPdf(600, 800, "", "es").Build());
}
