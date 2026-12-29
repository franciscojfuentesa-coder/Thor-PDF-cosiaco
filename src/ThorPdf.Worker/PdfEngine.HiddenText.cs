using System.Text;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;
using static ThorPdf.Worker.PdfiumNative;

namespace ThorPdf.Worker;

/// <summary>
/// Lo que una página tiene y no muestra: texto bajo un rectángulo o un resaltado negro, del color del fondo, transparente o fuera de la hoja, y fotos tapadas. Es lo que se filtra cuando alguien cree
/// haber ocultado algo. Nada se decide solo por la forma de los objetos: se mira la página dibujada con ellos y sin ellos.
/// </summary>
internal sealed partial class PdfEngine
{
    private const int AnnotRedact = 28;

    /// <summary>Comentarios que pueden tapar lo que hay debajo: cuadro de texto, línea, figuras, resaltado, sello, dibujo y zonas de otro programa que quedaron sin aplicar.</summary>
    private static bool MayCover(int subtype) => subtype is FPDF_ANNOT_FREETEXT or 4 or FPDF_ANNOT_SQUARE or FPDF_ANNOT_CIRCLE or 7 or 8 or FPDF_ANNOT_HIGHLIGHT or 10 or 12 or FPDF_ANNOT_STAMP or FPDF_ANNOT_INK or AnnotRedact;

    /// <summary>La página dibujada varias veces, con unas cosas u otras.</summary>
    private sealed class Drawings
    {
        private const double MaxPixels = 2_500_000;
        private readonly IntPtr _page;
        private readonly int _width, _height;
        private readonly float _scale;

        public Drawings(IntPtr page, float width, float height)
        {
            _page = page;
            _scale = (float)Math.Min(1.5, Math.Sqrt(MaxPixels / ((double)width * height)));
            (_width, _height) = (Math.Max(1, (int)(width * _scale)), Math.Max(1, (int)(height * _scale)));
        }

        public unsafe uint[] Draw(bool comments)
        {
            var pixels = new uint[_width * _height];
            Array.Fill(pixels, 0xFFFFFFFF);
            fixed (uint* p = pixels)
            {
                IntPtr bitmap = FPDFBitmap_CreateEx(_width, _height, FPDFBitmap_BGRx, (IntPtr)p, _width * 4);
                if (bitmap == IntPtr.Zero) throw new EngineException(WorkerErrorCode.OutOfMemory, "Memoria insuficiente para renderizar la página.");
                FPDF_RenderPageBitmap(bitmap, _page, 0, 0, _width, _height, 0, comments ? FPDF_ANNOT : 0);
                FPDFBitmap_Destroy(bitmap);
            }
            return pixels;
        }

        public bool IsSharp(float size) => size * _scale >= 6;

        private (int X0, int Y0, int X1, int Y1) Pixels(Zone box, int around) =>
            (Math.Clamp((int)MathF.Floor(box.X0 * _scale) - around, 0, _width), Math.Clamp((int)MathF.Floor(box.Y0 * _scale) - around, 0, _height),
             Math.Clamp((int)MathF.Ceiling(box.X1 * _scale) + around, 0, _width), Math.Clamp((int)MathF.Ceiling(box.Y1 * _scale) + around, 0, _height));

        public bool Differ(uint[] a, uint[] b, Zone box)
        {
            var (x0, y0, x1, y1) = Pixels(box, 0);
            for (int y = y0; y < y1 && x1 > x0; y++)
            {
                if (!a.AsSpan(y * _width + x0, x1 - x0).SequenceEqual(b.AsSpan(y * _width + x0, x1 - x0))) return true;
            }
            return false;
        }

        /// <summary>Un solo color, sin contar los bordes, que se mezclan con lo de afuera. Se admite el ruido de una foto comprimida.</summary>
        public bool IsPlain(uint[] pixels, Zone box, out uint color)
        {
            var (x0, y0, x1, y1) = Pixels(box, -2);
            color = 0;
            if (x1 <= x0 || y1 <= y0) return false;
            color = pixels[(y0 + y1) / 2 * _width + (x0 + x1) / 2];
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    uint at = pixels[y * _width + x];
                    for (int shift = 0; shift < 24; shift += 8)
                    {
                        if (Math.Abs((int)(at >> shift & 255) - (int)(color >> shift & 255)) > 24) return false;
                    }
                }
            }
            return true;
        }
    }

    private static bool IsDark(uint rgb) => (rgb >> 16 & 255) < 70 && (rgb >> 8 & 255) < 70 && (rgb & 255) < 70;

    /// <summary>Muestra u oculta los objetos que se digan, también los que están dentro de otros.</summary>
    private static void SetActive(IntPtr page, bool active, Func<int, IntPtr, bool> which)
    {
        int seen = 0;
        for (int i = 0, n = FPDFPage_CountObjects(page); i < n; i++) Set(FPDFPage_GetObject(page, i), 0);

        void Set(IntPtr obj, int depth)
        {
            if (obj == IntPtr.Zero || depth > 12 || seen++ > 500_000) return;
            int type = FPDFPageObj_GetType(obj);
            if (type != FPDF_PAGEOBJ_FORM)
            {
                if (which(type, obj)) _ = FPDFPageObj_SetIsActive(obj, active ? 1 : 0);
                return;
            }
            for (int i = 0, n = FPDFFormObj_CountObjects(obj); i < n; i++) Set(FPDFFormObj_GetObject(obj, (uint)i), depth + 1);
        }
    }

    public HiddenContent FindHiddenContent(int index)
    {
        RequireDocument();
        RequirePage(index);
        if (!_ownerUnlocked) RequireCopyAllowed(); // se muestra texto que en la página no se ve
        if (FPDF_GetPageSizeByIndex(_document, index, out double pageWidth, out double pageHeight) == 0 || pageWidth < 1 || pageHeight < 1)
        {
            throw new EngineException(WorkerErrorCode.PageError, $"No se pudo leer el tamaño de la página {index + 1}.");
        }
        float width = (float)pageWidth, height = (float)pageHeight;
        IntPtr page = FPDF_LoadPage(_document, index);
        if (page == IntPtr.Zero) throw new EngineException(WorkerErrorCode.PageError, $"No se pudo cargar la página {index + 1}.");
        IntPtr text = IntPtr.Zero;
        try
        {
            CountRead(page);
            var view = new PageView(page, width, height);
            var paper = new Zone(0, 0, width, height);
            var reader = new ContentReader(view, paper);
            reader.Read(page);
            var above = Covering(page, view, paper);
            text = FPDFText_LoadPage(page);
            var found = new HiddenFinder(text, view, paper, reader, above, new Drawings(page, width, height), page);
            found.Look();
            return new HiddenContent([.. found.Items], found.Recognized, found.Truncated || text == IntPtr.Zero || reader.Covers.Count >= 5_000);
        }
        finally
        {
            if (text != IntPtr.Zero) FPDFText_ClosePage(text);
            FPDF_ClosePage(page);
            ReleaseBetweenPages(); // la ventana recorre el documento entero
        }
    }

    private static List<(Zone Box, bool Unapplied)> Covering(IntPtr page, PageView view, Zone paper)
    {
        var above = new List<(Zone, bool)>();
        int count = Math.Min(FPDFPage_GetAnnotCount(page), Limits.MaxListedAnnotations);
        for (int i = 0; i < count; i++)
        {
            IntPtr annot = FPDFPage_GetAnnot(page, i);
            if (annot == IntPtr.Zero) continue;
            const int Hidden = 2, NoView = 32;
            int subtype = FPDFAnnot_GetSubtype(annot);
            if (MayCover(subtype) && (FPDFAnnot_GetFlags(annot) & (Hidden | NoView)) == 0 && FPDFAnnot_GetRect(annot, out var rc) != 0)
            {
                var box = view.Box(rc.Left, rc.Bottom, rc.Right, rc.Top).Cut(paper);
                if (!box.IsEmpty) above.Add((box, subtype == AnnotRedact));
            }
            FPDFPage_CloseAnnot(annot);
        }
        return above;
    }

    private sealed class HiddenFinder(IntPtr text, PageView view, Zone paper, ContentReader reader, List<(Zone Box, bool Unapplied)> above, Drawings drawings, IntPtr page)
    {
        public readonly List<HiddenItem> Items = [];
        public int Recognized;
        public bool Truncated;
        private uint[] _shown = [];

        private readonly StringBuilder _phrase = new();
        private HiddenReason _reason;
        private bool _byComment;
        private Zone _box;
        private float _baseline, _end, _size;

        private bool IsScan(Zone picture) => picture.Width * picture.Height > 0.5f * paper.Width * paper.Height;

        /// <summary>Algo opaco dibujado después, sin contar la foto de una página escaneada: su texto reconocido va detrás a propósito.</summary>
        private bool IsUnder(int order, float x, float y) => reader.Covers.Exists(c => c.Order > order && c.Box.Has(x, y) && !(c.IsImage && IsScan(c.Box)));

        public void Look()
        {
            int n = text == IntPtr.Zero ? 0 : FPDFText_CountChars(text);
            if (n > Limits.MaxPageTextChars) (n, Truncated) = (Limits.MaxPageTextChars, true);
            bool pictures = reader.Pictures.Count > 0 && (reader.Boxes.Count > 0 || above.Count > 0);
            if (n <= 0 && !pictures) return;

            var plain = drawings.Draw(comments: false);
            _shown = above.Count > 0 ? drawings.Draw(comments: true) : plain;
            if (n > 0) LookText(n, plain);
            if (pictures) LookPictures();
        }

        private void LookText(int n, uint[] plain)
        {
            // Lo que se escribió encima de un rectángulo no debe confundirse con lo que quedó debajo: esto último se apaga aparte.
            var under = new HashSet<IntPtr>();
            var places = new (IntPtr Obj, Zone Box, float X, float Y, bool Under)[n];
            for (int i = 0; i < n; i++)
            {
                if (IsBlank(FPDFText_GetUnicode(text, i)) || FPDFText_GetCharBox(text, i, out double l, out double r, out double b, out double t) == 0) continue;
                var box = view.Box(l, b, r, t);
                IntPtr obj = FPDFText_GetTextObject(text, i);
                float x = (box.X0 + box.X1) / 2, y = (box.Y0 + box.Y1) / 2;
                bool covered = obj != IntPtr.Zero && reader.Texts.TryGetValue(obj, out var at) && IsUnder(at.Order, x, y);
                if (covered) under.Add(obj);
                places[i] = (obj, box, x, y, covered);
            }
            SetActive(page, false, (type, _) => type == FPDF_PAGEOBJ_TEXT);
            var without = drawings.Draw(comments: false);
            var shownWithout = above.Count > 0 ? drawings.Draw(comments: true) : without;
            var withoutUnder = without;
            if (under.Count > 0)
            {
                SetActive(page, true, (type, obj) => type == FPDF_PAGEOBJ_TEXT && !under.Contains(obj));
                withoutUnder = drawings.Draw(comments: false);
            }
            SetActive(page, true, (type, _) => type == FPDF_PAGEOBJ_TEXT);

            for (int i = 0; i < n; i++)
            {
                uint cp = FPDFText_GetUnicode(text, i);
                var (obj, box, x, y, covered) = places[i];
                if (obj == IntPtr.Zero || IsBlank(cp))
                {
                    if (_phrase.Length > 0 && _phrase[^1] != ' ') _phrase.Append(' ');
                    continue;
                }
                float size = VisibleFontSize(text, i);
                if (size <= 0) size = Math.Max(box.Height, 1);
                var (baseline, start, end) = Along(i);
                if (ReasonOf(i, obj, box, x, y, covered, size, plain, without, withoutUnder, shownWithout) is not (var reason, var byComment))
                {
                    Flush();
                    continue;
                }
                if (_phrase.Length > 0 && (reason != _reason || byComment != _byComment || Math.Abs(baseline - _baseline) > 0.5f * Math.Max(size, _size) || Math.Abs(start - _end) > 4 * size || _phrase.Length >= Limits.MaxHiddenTextChars - 2)) Flush();
                if (_phrase.Length == 0) (_reason, _byComment, _box, _baseline, _size) = (reason, byComment, box, baseline, size);
                else _box = new Zone(Math.Min(_box.X0, box.X0), Math.Min(_box.Y0, box.Y0), Math.Max(_box.X1, box.X1), Math.Max(_box.Y1, box.Y1));
                _end = end;
                if (cp is >= 0xD800 and <= 0xDFFF) _phrase.Append((char)cp);
                else _phrase.Append(char.ConvertFromUtf32((int)cp));
            }
            Flush();
        }

        /// <summary>El renglón de una letra, y dónde empieza y termina en él, en el sentido en que se escribe: también en hojas y textos girados.</summary>
        private (float Baseline, float Start, float End) Along(int i)
        {
            var (dx, dy) = (1.0, 0.0);
            if (FPDFText_GetMatrix(text, i, out var m) != 0 && Math.Sqrt((double)m.A * m.A + (double)m.B * m.B) is > 1e-6 and var length) (dx, dy) = (m.A / length, m.B / length);
            _ = FPDFText_GetCharBox(text, i, out double l, out double r, out double b, out double t);
            if (FPDFText_GetCharOrigin(text, i, out double ox, out double oy) == 0) (ox, oy) = (l, b);
            double[] ends = [l * dx + b * dy, r * dx + b * dy, l * dx + t * dy, r * dx + t * dy];
            return ((float)(oy * dx - ox * dy), (float)ends.Min(), (float)ends.Max());
        }

        private static bool IsBlank(uint cp) => cp < 0x20 || cp is 0xFFFE or 0xFFFF or 0xAD || cp > 0x10FFFF || (cp <= 0xFFFF && char.IsWhiteSpace((char)cp));

        private (HiddenReason Reason, bool ByComment)? ReasonOf(int i, IntPtr obj, Zone box, float x, float y, bool covered, float size, uint[] plain, uint[] without, uint[] withoutUnder, uint[] shownWithout)
        {
            var (_, clip) = reader.Texts.GetValueOrDefault(obj, (int.MaxValue, paper));
            if (!paper.Has(x, y) || !clip.Has(x, y)) return (HiddenReason.OffPage, false);
            if (above.Exists(a => a.Unapplied && a.Box.Has(x, y))) return (HiddenReason.Unapplied, !covered);
            bool commented = above.Exists(a => a.Box.Has(x, y));
            bool perhaps = reader.Texts.TryGetValue(obj, out var mine) && reader.Irregular.Exists(c => c.Order > mine.Order && c.Box.Has(x, y));
            int mode = FPDFTextObj_GetTextRenderMode(obj);
            uint alpha = 255;
            if (mode == 1) _ = FPDFText_GetStrokeColor(text, i, out _, out _, out _, out alpha);
            else _ = FPDFText_GetFillColor(text, i, out _, out _, out _, out alpha);
            if (mode is 3 or 7 || alpha == 0)
            {
                // Texto transparente: lo normal es que sea el que se reconoció en un escaneo, y entonces lo que importa es si se sigue viendo la foto.
                if ((covered || commented || perhaps) && drawings.IsPlain(_shown, box, out _)) return (HiddenReason.Covered, !covered && !perhaps);
                if (!reader.Pictures.Exists(p => p.Box.Has(x, y))) return (HiddenReason.Invisible, false);
                Recognized++;
                return null;
            }
            if (!drawings.IsSharp(size)) return covered ? (HiddenReason.Covered, false) : null; // muy pequeño para juzgarlo mirando
            if (covered) return drawings.Differ(plain, withoutUnder, box) ? null : (HiddenReason.Covered, false);
            if (!drawings.Differ(plain, without, box)) return (perhaps ? HiddenReason.Covered : HiddenReason.SameColor, false);
            return commented && !drawings.Differ(_shown, shownWithout, box) ? (HiddenReason.Covered, true) : null;
        }

        private void Flush()
        {
            string said = _phrase.ToString().Trim();
            _phrase.Clear();
            // Un punto o una letra suelta que no se ve no dice nada, salvo que alguien la haya tapado.
            if (said.Count(char.IsLetterOrDigit) < (_reason is HiddenReason.Covered or HiddenReason.Unapplied ? 1 : 2)) return;
            Add(_reason, said, _box, _byComment);
        }

        private void Add(HiddenReason reason, string said, Zone box, bool byComment)
        {
            if (Items.Count >= Limits.MaxHiddenItems)
            {
                Truncated = true;
                return;
            }
            const float Least = 0.002f; // lo que cae fuera de la hoja se señala en su borde
            float x0 = Math.Clamp(box.X0 / paper.Width, 0, 1 - Least), y0 = Math.Clamp(box.Y0 / paper.Height, 0, 1 - Least);
            Items.Add(new HiddenItem(reason, said, x0, y0, Math.Clamp(box.X1 / paper.Width, x0 + Least, 1), Math.Clamp(box.Y1 / paper.Height, y0 + Least, 1), byComment));
        }

        /// <summary>Un recuadro de un solo color sobre una foto que ahí tiene algo.</summary>
        private void LookPictures()
        {
            uint[]? alone = null;
            foreach (var (order, box, comment) in reader.Boxes.Select(b => (b.Order, b.Box, false)).Concat(above.Where(a => !a.Unapplied).Select(a => (int.MaxValue, a.Box, true))))
            {
                if (box.Width < 8 || box.Height < 6 || box.Width * box.Height > 0.9f * paper.Width * paper.Height) continue;
                var picture = reader.Pictures.Find(p => p.Order < order && p.Box.Cut(box) is { IsEmpty: false } shared && shared.Width * shared.Height > 0.8f * box.Width * box.Height).Box;
                if (picture.IsEmpty || !drawings.IsPlain(_shown, box, out uint color)) continue;
                // Sobre una foto corriente, un recuadro claro suele ser parte del diseño; sobre una página escaneada, no.
                if (!IsDark(color) && !IsScan(picture)) continue;
                if (alone is null)
                {
                    SetActive(page, false, (type, _) => type != FPDF_PAGEOBJ_IMAGE);
                    alone = drawings.Draw(comments: false);
                    SetActive(page, true, (type, _) => type != FPDF_PAGEOBJ_IMAGE);
                }
                if (drawings.IsPlain(alone, box, out _)) continue; // en la foto no había nada
                var (w, h) = (paper.Width, paper.Height);
                if (Items.Exists(i => box.Has((i.X1 + i.X2) / 2 * w, (i.Y1 + i.Y2) / 2 * h))) continue; // ya se dijo, con el texto que hay ahí
                Add(HiddenReason.CoveredPicture, "", box, comment);
            }
        }
    }
}
