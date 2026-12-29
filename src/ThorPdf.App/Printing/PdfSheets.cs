using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using ThorPdf.Core.Pdf;

namespace ThorPdf.App.Printing;

/// <summary>
/// Guarda en un PDF las mismas hojas que se imprimirían. WPF ya eligió las letras, con fuentes de respaldo para los alfabetos que Segoe UI no tiene; aquí se llevan tal cual, con las partes de cada
/// fuente que se usaron. El texto queda como texto: se busca y se copia.
/// </summary>
internal static class PdfSheets
{
    public static byte[] Write(IReadOnlyList<Drawing> sheets, Size paper, string title, CancellationToken ct = default)
    {
        var pdf = new TextPdf(paper.Width, paper.Height, title, CultureInfo.CurrentUICulture.Name);
        var fonts = new Dictionary<GlyphTypeface, PdfFont?>();
        foreach (var sheet in sheets)
        {
            ct.ThrowIfCancellationRequested();
            pdf.NewPage();
            Put(sheet, Matrix.Identity);
        }
        ct.ThrowIfCancellationRequested();
        return pdf.Build();

        void Put(Drawing drawing, Matrix at)
        {
            switch (drawing)
            {
                case DrawingGroup group:
                    if (group.Transform is { } moved) at = Matrix.Multiply(moved.Value, at);
                    foreach (var child in group.Children) Put(child, at);
                    break;
                case GlyphRunDrawing { GlyphRun: { } run } text:
                    Text(run, at, ColorOf(text.ForegroundBrush));
                    break;
                default:
                    throw new NotSupportedException(drawing.GetType().Name); // las hojas de texto no llevan otra cosa: antes que perderla, no se guarda
            }
        }

        void Text(GlyphRun run, Matrix at, int rgb)
        {
            if (!fonts.TryGetValue(run.GlyphTypeface, out var font)) fonts[run.GlyphTypeface] = font = FontOf(run.GlyphTypeface);
            var origin = at.Transform(run.BaselineOrigin);
            if (font is null || run.IsSideways)
            {
                // Su autor no deja incrustarla, o no es TrueType: se dibuja la forma de cada letra. Se ve igual, pero ese trozo no se puede buscar.
                var shape = PathGeometry.CreateFromGeometry(run.BuildGeometry());
                pdf.Shape(shape.Figures.SelectMany(f => Steps(f, Matrix.Multiply(shape.Transform?.Value ?? Matrix.Identity, at))), rgb, shape.FillRule == FillRule.EvenOdd);
                return;
            }
            var (glyphs, start) = Glyphs(run, at.M11);
            pdf.Text(font, run.FontRenderingEmSize * at.M11, origin.X + start, origin.Y, glyphs, rgb);
        }
    }

    /// <summary>Las letras de izquierda a derecha y dónde empieza la primera. El árabe y el hebreo avanzan al revés desde su origen.</summary>
    private static (List<PdfGlyph> Glyphs, double Start) Glyphs(GlyphRun run, double scale)
    {
        int count = run.GlyphIndices.Count;
        string[] texts = TextOfEach(run);
        var glyphs = new List<PdfGlyph>(count);
        for (int i = 0; i < count; i++)
        {
            var offset = run.GlyphOffsets is { Count: > 0 } offsets ? offsets[i] : default;
            glyphs.Add(new PdfGlyph(run.GlyphIndices[i], texts[i], run.AdvanceWidths[i] * scale, offset.X * scale, offset.Y * scale));
        }
        if (run.BidiLevel % 2 == 0) return (glyphs, 0);
        glyphs.Reverse();
        for (int i = 0; i < count; i++) glyphs[i] = glyphs[i] with { Dx = -glyphs[i].Dx };
        return (glyphs, -glyphs.Sum(g => g.Advance));
    }

    /// <summary>Qué letras representa cada dibujo: varias si se unen en uno solo; vacío, los que completan al anterior.</summary>
    private static string[] TextOfEach(GlyphRun run)
    {
        int count = run.GlyphIndices.Count;
        string[] texts = [.. Enumerable.Repeat("", count)];
        if (run.Characters is not { Count: > 0 } letters) return texts;
        for (int c = 0; c < letters.Count;)
        {
            int glyph = run.ClusterMap is { Count: > 0 } map ? map[c] : c, next = c + 1;
            while (next < letters.Count && run.ClusterMap is { Count: > 0 } same && same[next] == glyph) next++;
            if (glyph < count) texts[glyph] += string.Concat(letters.Skip(c).Take(next - c));
            c = next;
        }
        return texts;
    }

    private static PdfFont? FontOf(GlyphTypeface face)
    {
        try
        {
            if (face.EmbeddingRights is not (FontEmbeddingRight.Installable or FontEmbeddingRight.InstallableButNoSubsetting or FontEmbeddingRight.Editable or FontEmbeddingRight.EditableButNoSubsetting
                or FontEmbeddingRight.PreviewAndPrint or FontEmbeddingRight.PreviewAndPrintButNoSubsetting)) return null;
            bool part = face.EmbeddingRights is FontEmbeddingRight.Installable or FontEmbeddingRight.Editable or FontEmbeddingRight.PreviewAndPrint;
            if (!part || !IsTrueType(face.ComputeSubset([0]))) return null;
        }
        catch (Exception ex) when (ex is IOException or FileFormatException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
        string name = face.FamilyNames.Values.FirstOrDefault() ?? "Fuente";
        bool bold = face.Weight >= FontWeights.SemiBold;
        return new PdfFont(name + (bold ? "Bold" : ""), used => face.ComputeSubset([.. used, 0]), glyph => face.AdvanceWidths.TryGetValue(glyph, out double w) ? (int)Math.Round(w * 1000) : 0,
            (int)Math.Round(face.Baseline * 1000), -(int)Math.Round(Math.Max(0, face.Height - face.Baseline) * 1000), (int)Math.Round(face.CapsHeight * 1000), bold, face.Style != FontStyles.Normal);
    }

    private static bool IsTrueType(byte[] font) => font.Length > 12 && (font is [0, 1, 0, 0, ..] or [(byte)'t', (byte)'r', (byte)'u', (byte)'e', ..]);

    private static int ColorOf(Brush? brush) => brush is SolidColorBrush { Color: var c } ? c.R << 16 | c.G << 8 | c.B : 0;

    private static IEnumerable<(char, double[])> Steps(PathFigure figure, Matrix at)
    {
        var last = figure.StartPoint;
        yield return ('m', At(last));
        foreach (var segment in figure.Segments)
        {
            IList<Point> points = segment switch
            {
                LineSegment s => [s.Point],
                PolyLineSegment s => s.Points,
                BezierSegment s => [s.Point1, s.Point2, s.Point3],
                PolyBezierSegment s => s.Points,
                QuadraticBezierSegment s => [s.Point1, s.Point2],
                PolyQuadraticBezierSegment s => s.Points,
                _ => throw new NotSupportedException(segment.GetType().Name),
            };
            int each = segment is LineSegment or PolyLineSegment ? 1 : segment is BezierSegment or PolyBezierSegment ? 3 : 2;
            for (int i = 0; i + each <= points.Count; i += each)
            {
                var end = points[i + each - 1];
                yield return each switch
                {
                    1 => ('l', At(end)),
                    3 => ('c', At(points[i], points[i + 1], end)),
                    _ => ('c', At(last + (points[i] - last) * 2 / 3, end + (points[i] - end) * 2 / 3, end)),
                };
                last = end;
            }
        }
        yield return ('h', []);

        double[] At(params Point[] points) => [.. points.Select(at.Transform).SelectMany(p => new[] { p.X, p.Y })];
    }
}
