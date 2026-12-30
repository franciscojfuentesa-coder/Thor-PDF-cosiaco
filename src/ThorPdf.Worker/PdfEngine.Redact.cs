using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ThorPdf.Core;
using ThorPdf.Core.Imaging;
using ThorPdf.Core.Ipc;
using static ThorPdf.Worker.PdfiumNative;

namespace ThorPdf.Worker;

/// <summary>
/// Ocultación permanente (redacción). Cada página con zonas marcadas se convierte en una imagen con las zonas en
/// negro y se le quita todo lo demás (texto, imágenes, dibujos, comentarios y campos). Así no queda nada debajo
/// del recuadro que se pueda copiar, buscar o recuperar. Lo escribe qpdf, que descarta todo objeto que ya no se
/// use: un guardado normal conservaría el contenido viejo dentro del archivo.
/// </summary>
internal sealed partial class PdfEngine
{
    /// <summary>Resolución de las páginas ocultadas: suficiente para leer e imprimir con nitidez.</summary>
    private const double RedactDpi = 200;
    private const long MaxRedactPixels = 40L * 1000 * 1000;

    /// <summary>Datos de fotos que PDFium puede ir guardando mientras se fijan los campos, antes de cerrar la copia y seguir con la siguiente parte.</summary>
    private const long MaxFlattenedBytes = 24L * 1024 * 1024;

    /// <summary>Para las pruebas: el motor envía <see cref="RedactNative"/> sin copiarlo.</summary>
    public ProcessedDocument Redact(RedactRequest request) => RedactNative(request).Whole();

    public ProcessedNative RedactNative(RedactRequest request)
    {
        RequireDocument();
        RequireFullPermissions();
        if (!QpdfNative.IsAvailable) throw new EngineException(WorkerErrorCode.Unknown, "No se encontró qpdf junto al motor.");
        foreach (var a in request.Areas) RequirePage(a.PageIndex);
        RequireRoom();
        ReleaseRead();
        // El texto que había bajo las zonas, para comprobar después que no quede en ninguna otra parte del archivo.
        var phrases = TextUnderAreas(request.Areas, out bool allText);

        var pages = request.Areas.GroupBy(a => a.PageIndex).ToDictionary(g => g.Key, g => g.ToList());
        var plain = SaveForRewriting(out _);
        NativeBuffer? result = null;
        try
        {
            if (AnnotatedPages(plain) is not { } annotated)
            {
                // qpdf tuvo que reparar algo: la copia entera de PDFium queda con una estructura nueva.
                plain.Wipe();
                NoteWholeCopy("ocultar", "qpdf tuvo que reparar algo");
                plain = SaveDecrypted();
                annotated = AnnotatedPages(plain, repaired: true)!;
            }
            // Los campos de las páginas ocultadas siguen enlazados desde el formulario del documento (con sus valores).
            // Se quita el formulario completo y, para no perder lo que ya se ve, los demás campos se fijan en la página.
            var contents = ContentsOf(plain);
            bool hadFields = pages.Keys.Any(HasFields);
            if (hadFields)
            {
                int[] others = [.. annotated.Where(i => !pages.ContainsKey(i))];
                plain = WithOwnAttributes(plain, others);
                plain = WithoutForms(() => Flattened(plain, others));
            }
            result = ReplacePages(plain, pages, hadFields);
            plain.Wipe(); // cada copia que ya no hace falta se suelta: con cientos de MB, juntas no caben en el motor
            RequireOnlyAnImage(result, pages.Keys);
            RequireSameContents(contents, ContentsOf(result), replaced: pages.ContainsKey);
            var done = VerifyRedaction(result, phrases, allText, hadFields);
            result = null; // ahora es de quien lo pidió
            return done;
        }
        finally
        {
            plain.Wipe();
            result?.Wipe();
        }
    }

    /// <summary>Las páginas con anotaciones o campos, sin que PDFium las cargue. Nulo si qpdf tuvo que reparar el archivo para leerlo.</summary>
    private List<int>? AnnotatedPages(NativeBuffer pdf, bool repaired = false)
    {
        IntPtr q = QpdfNative.qpdf_init();
        try
        {
            QpdfNative.qpdf_silence_errors(q);
            bool read = (QpdfNative.qpdf_read_memory(q, Z("documento"), pdf.Pointer, pdf.Length, null) & QpdfNative.QPDF_ERRORS) == 0;
            // Con otra cuenta de páginas se podría ocultar la que no es.
            if (!read || QpdfNative.qpdf_get_num_pages(q) != _pageCount || (!repaired && QpdfNative.qpdf_more_warnings(q) != 0))
            {
                return repaired ? throw new EngineException(WorkerErrorCode.FileCorrupt, "No se pudo preparar la copia para ocultar.") : null;
            }
            var found = new List<int>();
            for (int i = 0; i < _pageCount; i++)
            {
                uint page = QpdfNative.qpdf_get_page_n(q, (UIntPtr)i);
                if (QpdfNative.qpdf_oh_has_key(q, page, Z("/Annots")) != 0) found.Add(i);
                QpdfNative.qpdf_oh_release(q, page);
            }
            return found;
        }
        finally
        {
            QpdfNative.qpdf_cleanup(ref q);
        }
    }

    private bool HasFields(int index)
    {
        IntPtr page = FPDF_LoadPage(_document, index);
        if (page == IntPtr.Zero) throw new EngineException(WorkerErrorCode.PageError, $"No se pudo cargar la página {index + 1}.");
        try
        {
            for (int i = FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
            {
                IntPtr annot = FPDFPage_GetAnnot(page, i);
                if (annot == IntPtr.Zero) continue;
                int subtype = FPDFAnnot_GetSubtype(annot);
                FPDFPage_CloseAnnot(annot);
                if (subtype == FPDF_ANNOT_WIDGET) return true;
            }
            return false;
        }
        finally
        {
            FPDF_ClosePage(page);
        }
    }

    /// <summary>
    /// La copia con el formulario y los comentarios de esas páginas fijos en ellas. Por partes: PDFium guarda las fotos de cada página que abre hasta cerrar el documento, y con
    /// todas a la vez había otra copia entera en memoria.
    /// </summary>
    /// <param name="first">Lo que hay que hacer en cada página antes de fijarla.</param>
    internal static NativeBuffer Flattened(NativeBuffer pdf, IEnumerable<int> pages, Action<IntPtr>? first = null)
    {
        IntPtr temp = IntPtr.Zero, form = IntPtr.Zero, info = IntPtr.Zero;
        long loaded = 0;
        try
        {
            foreach (int index in pages)
            {
                if (temp == IntPtr.Zero)
                {
                    temp = FPDF_LoadMemDocument64(pdf.Pointer, pdf.Length, (byte[]?)null);
                    if (temp == IntPtr.Zero) throw new EngineException(WorkerErrorCode.FileCorrupt, "No se pudo preparar la copia para ocultar.");
                    (form, info) = StartForms(temp);
                }
                IntPtr page = FPDF_LoadPage(temp, index);
                if (page == IntPtr.Zero) continue;
                loaded += PictureBytes(page);
                Flatten(page, form, first);
                FPDF_ClosePage(page);
                if (loaded > Math.Min(MaxFlattenedBytes, (long)(pdf.Capacity - pdf.Length) / 2)) Save();
            }
            if (temp != IntPtr.Zero) Save();
            return pdf;
        }
        catch
        {
            // Primero el documento, que todavía lee de esa memoria.
            EndForms(ref form, ref info);
            if (temp != IntPtr.Zero) FPDF_CloseDocument(temp);
            pdf.Wipe();
            throw;
        }

        void Save()
        {
            // PDFium escribe también las fotos que leyó, y después se quitan: por eso va por partes y con sitio de sobra.
            NativeBuffer? whole = null;
            if (!AppendInPlace(temp, pdf))
            {
                NoteWholeCopy("fijar los campos");
                whole = SaveWhole(temp, pdf.Length);
            }
            EndForms(ref form, ref info);
            FPDF_CloseDocument(temp); // antes de soltar la memoria que está leyendo
            (temp, loaded) = (IntPtr.Zero, 0);
            if (whole is null) return;
            pdf.Wipe();
            pdf = whole;
        }
    }

    /// <summary>Lo que PDFium guarda de esa página hasta que se cierra el documento, aunque se cierre la página.</summary>
    private static long PictureBytes(IntPtr page)
    {
        long bytes = 0;
        for (int i = 0, n = FPDFPage_CountObjects(page); i < n; i++)
        {
            IntPtr obj = FPDFPage_GetObject(page, i);
            if (FPDFPageObj_GetType(obj) == FPDF_PAGEOBJ_IMAGE) bytes += FPDFImageObj_GetImageDataRaw(obj, IntPtr.Zero, 0);
        }
        return bytes;
    }

    /// <summary>Una página dibujada con las zonas en negro, y su lugar en la hoja.</summary>
    private sealed record PageImage(byte[] Jpeg, int Width, int Height, float Left, float Bottom, float W, float H);

    /// <summary>La página como se ve, con las zonas en negro.</summary>
    /// <param name="page">Para sus medidas: la del documento abierto o la de una copia.</param>
    private unsafe PageImage DrawPage(IntPtr page, int index, List<RedactArea> areas)
    {
        if (FPDF_GetPageBoundingBox(page, out var box) == 0) throw new EngineException(WorkerErrorCode.PageError, $"Página {index + 1} sin tamaño.");
        float bw = box.Right - box.Left, bh = box.Top - box.Bottom;
        if (!(bw > 0 && bh > 0)) throw new EngineException(WorkerErrorCode.PageError, $"Página {index + 1} sin tamaño.");

        double scale = RedactDpi / 72;
        if (bw * scale * bh * scale > MaxRedactPixels) scale = Math.Sqrt(MaxRedactPixels / (double)(bw * bh));
        int pw = Math.Max(1, (int)Math.Ceiling(bw * scale)), ph = Math.Max(1, (int)Math.Ceiling(bh * scale));
        // Ningún programa hace hojas de más de ocho metros: es un PDF dañado. Achicarla hasta que cupiera la dejaría ilegible.
        if (pw > JpegEncoder.MaxSide || ph > JpegEncoder.MaxSide) throw new EngineException(WorkerErrorCode.PageError, $"La página {index + 1} es demasiado grande para convertirla en imagen.");

        // Se dibuja la página sin su giro propio (/Rotate), para que la imagen ocupe la página tal cual está en
        // el archivo. Se usa el documento abierto, con su motor de formularios, para ver los valores actuales.
        int pageRotation = ((FPDFPage_GetRotation(page) % 4) + 4) % 4;
        int rot = (4 - pageRotation) % 4;
        bool odd = rot % 2 == 1;
        byte[] render = Render(_document, new RenderPageRequest(index, odd ? ph : pw, odd ? pw : ph, rot), _form);
        int offset = MessageCodec.PageBitmapHeaderSize;

        fixed (byte* raw = render)
        {
            uint* pixels = (uint*)(raw + offset);
            foreach (var a in areas)
            {
                // Zona (0..1 de la página tal como se ve) → coordenadas PDF → píxeles de la imagen sin girar.
                FPDF_DeviceToPage(page, 0, 0, NormScale, NormScale, 0, (int)Math.Round(a.X1 * NormScale), (int)Math.Round(a.Y1 * NormScale), out double x1, out double y1);
                FPDF_DeviceToPage(page, 0, 0, NormScale, NormScale, 0, (int)Math.Round(a.X2 * NormScale), (int)Math.Round(a.Y2 * NormScale), out double x2, out double y2);
                FPDF_PageToDevice(page, 0, 0, pw, ph, rot, x1, y1, out int dx1, out int dy1);
                FPDF_PageToDevice(page, 0, 0, pw, ph, rot, x2, y2, out int dx2, out int dy2);
                int l = Math.Clamp(Math.Min(dx1, dx2) - 1, 0, pw), r = Math.Clamp(Math.Max(dx1, dx2) + 1, 0, pw);
                int t = Math.Clamp(Math.Min(dy1, dy2) - 1, 0, ph), b = Math.Clamp(Math.Max(dy1, dy2) + 1, 0, ph);
                for (int y = t; y < b; y++)
                {
                    new Span<uint>(pixels + (long)y * pw + l, r - l).Fill(0xFF000000);
                }
            }
        }

        var rgb = new byte[pw * ph * 3];
        for (int i = 0, o = 0, s = offset; i < pw * ph; i++, s += 4)
        {
            rgb[o++] = render[s + 2];
            rgb[o++] = render[s + 1];
            rgb[o++] = render[s];
        }
        CryptographicOperations.ZeroMemory(render);
        byte[] jpeg = JpegEncoder.Encode(rgb, pw, ph, 3, 90);
        CryptographicOperations.ZeroMemory(rgb);
        return new PageImage(jpeg, pw, ph, box.Left, box.Bottom, bw, bh);
    }

    /// <summary>Convierte una página en imagen con las zonas en negro. Devuelve si tenía campos de formulario.</summary>
    private unsafe bool RasterizePage(IntPtr temp, int index, List<RedactArea> areas)
    {
        IntPtr page = FPDF_LoadPage(temp, index);
        if (page == IntPtr.Zero) throw new EngineException(WorkerErrorCode.PageError, $"No se pudo cargar la página {index + 1}.");
        try
        {
            var (jpeg, _, _, left, bottom, bw, bh) = DrawPage(page, index, areas);

            // Fuera todo lo que había en la página: objetos de contenido y anotaciones (también los campos).
            bool hadFields = false;
            for (int i = FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
            {
                IntPtr annot = FPDFPage_GetAnnot(page, i);
                if (annot != IntPtr.Zero)
                {
                    hadFields |= FPDFAnnot_GetSubtype(annot) == FPDF_ANNOT_WIDGET;
                    FPDFPage_CloseAnnot(annot);
                }
                if (FPDFPage_RemoveAnnot(page, i) == 0) throw new EngineException(WorkerErrorCode.PageError, $"No se pudo limpiar la página {index + 1}.");
            }
            for (int i = FPDFPage_CountObjects(page) - 1; i >= 0; i--)
            {
                IntPtr obj = FPDFPage_GetObject(page, i);
                if (obj == IntPtr.Zero || FPDFPage_RemoveObject(page, obj) == 0)
                {
                    throw new EngineException(WorkerErrorCode.PageError, $"No se pudo limpiar la página {index + 1}.");
                }
                FPDFPageObj_Destroy(obj);
            }

            IntPtr image = FPDFPageObj_NewImageObj(temp);
            if (image == IntPtr.Zero) throw new EngineException(WorkerErrorCode.OutOfMemory, "No se pudo crear la imagen de la página.");
            s_jpeg = jpeg;
            try
            {
                var access = new FPDF_FILEACCESS { FileLength = (uint)jpeg.Length, GetBlock = &ReadJpegBlock, Param = null };
                IntPtr p = page;
                if (FPDFImageObj_LoadJpegFileInline(&p, 1, image, &access) == 0)
                {
                    FPDFPageObj_Destroy(image);
                    throw new EngineException(WorkerErrorCode.PageError, $"No se pudo poner la imagen en la página {index + 1}.");
                }
            }
            finally
            {
                s_jpeg = null;
            }
            _ = FPDFImageObj_SetMatrix(image, bw, 0, 0, bh, left, bottom);
            FPDFPage_InsertObject(page, image);
            if (FPDFPage_GenerateContent(page) == 0) throw new EngineException(WorkerErrorCode.PageError, $"No se pudo escribir la página {index + 1}.");
            return hadFields;
        }
        finally
        {
            FPDF_ClosePage(page);
        }
    }

    /// <summary>Lo único que se conserva de una página ocultada: su tamaño, su giro y cómo se presenta.</summary>
    private static readonly HashSet<string> KeptPageKeys = ["/Type", "/Parent", "/MediaBox", "/CropBox", "/BleedBox", "/TrimBox", "/ArtBox", "/Rotate", "/UserUnit", "/Trans", "/Dur"];

    /// <summary>
    /// Pone una imagen en lugar de cada página ocultada y reescribe el documento solo con los objetos que se usan: el contenido viejo queda fuera. También quita lo que podría
    /// repetir el texto ocultado: estructura de accesibilidad, miniaturas y, si hacía falta, el formulario. Con PDFium había que cargar el documento entero otra vez.
    /// </summary>
    private NativeBuffer ReplacePages(NativeBuffer pdf, Dictionary<int, List<RedactArea>> redacted, bool removeForm)
    {
        IntPtr q = QpdfNative.qpdf_init();
        try
        {
            QpdfNative.qpdf_silence_errors(q);
            Check(q, QpdfNative.qpdf_read_memory(q, Z("documento"), pdf.Pointer, pdf.Length, null), "leer el documento");
            uint root = QpdfNative.qpdf_get_root(q);
            // La información del documento y los metadatos XMP pueden repetir lo ocultado (por ejemplo, en el título).
            uint trailer = QpdfNative.qpdf_get_trailer(q);
            if (QpdfNative.qpdf_oh_has_key(q, trailer, Z("/Info")) != 0) QpdfNative.qpdf_oh_remove_key(q, trailer, Z("/Info"));
            var rootKeys = new List<string> { "/StructTreeRoot", "/MarkInfo", "/Metadata", "/PieceInfo" };
            if (removeForm) rootKeys.Add("/AcroForm");
            foreach (string key in rootKeys)
            {
                if (QpdfNative.qpdf_oh_has_key(q, root, Z(key)) != 0) QpdfNative.qpdf_oh_remove_key(q, root, Z(key));
            }
            // Los recursos heredados quedarían en el árbol de páginas aunque la ocultada ya no los use.
            Check(q, QpdfNative.qpdf_push_inherited_attributes_to_page(q), "preparar las páginas");
            foreach (var (index, areas) in redacted)
            {
                IntPtr shown = FPDF_LoadPage(_document, index);
                if (shown == IntPtr.Zero) throw new EngineException(WorkerErrorCode.PageError, $"No se pudo cargar la página {index + 1}.");
                PageImage image;
                try
                {
                    image = DrawPage(shown, index, areas);
                }
                finally
                {
                    FPDF_ClosePage(shown);
                }
                uint page = QpdfNative.qpdf_get_page_n(q, (UIntPtr)index);
                foreach (string key in Keys(q, page).Where(k => !KeptPageKeys.Contains(k))) QpdfNative.qpdf_oh_remove_key(q, page, Z(key));

                uint picture = Stream(image.Jpeg, QpdfNative.qpdf_oh_new_name(q, Z("/DCTDecode"))), info = QpdfNative.qpdf_oh_get_dict(q, picture);
                Set(info, "/Type", QpdfNative.qpdf_oh_new_name(q, Z("/XObject")));
                Set(info, "/Subtype", QpdfNative.qpdf_oh_new_name(q, Z("/Image")));
                Set(info, "/Width", QpdfNative.qpdf_oh_new_integer(q, image.Width));
                Set(info, "/Height", QpdfNative.qpdf_oh_new_integer(q, image.Height));
                Set(info, "/ColorSpace", QpdfNative.qpdf_oh_new_name(q, Z("/DeviceRGB")));
                Set(info, "/BitsPerComponent", QpdfNative.qpdf_oh_new_integer(q, 8));
                uint pictures = QpdfNative.qpdf_oh_new_dictionary(q), resources = QpdfNative.qpdf_oh_new_dictionary(q);
                Set(pictures, "/Im0", picture);
                Set(resources, "/XObject", pictures);
                Set(page, "/Resources", resources);
                string drawing = FormattableString.Invariant($"q {image.W:0.####} 0 0 {image.H:0.####} {image.Left:0.####} {image.Bottom:0.####} cm /Im0 Do Q");
                Set(page, "/Contents", Stream(Encoding.ASCII.GetBytes(drawing), QpdfNative.qpdf_oh_new_null(q)));
            }
            if (QpdfNative.qpdf_has_error(q) != 0) Check(q, QpdfNative.QPDF_ERRORS, "poner las páginas ocultadas");
            return WriteWithQpdf(q, pdf.Rewritten, "escribir el documento");
        }
        finally
        {
            QpdfNative.qpdf_cleanup(ref q);
        }

        void Set(uint dictionary, string key, uint value) => QpdfNative.qpdf_oh_replace_key(q, dictionary, Z(key), value);

        uint Stream(byte[] data, uint filter)
        {
            uint stream = QpdfNative.qpdf_oh_new_stream(q);
            QpdfNative.qpdf_oh_replace_stream_data(q, stream, data, (UIntPtr)data.Length, filter, QpdfNative.qpdf_oh_new_null(q));
            return stream;
        }
    }

    /// <summary>
    /// Se mira el resultado con PDFium, que no lo escribió: cada página ocultada debe tener una imagen y nada más. Si no, no se entrega.
    /// </summary>
    private void RequireOnlyAnImage(NativeBuffer result, IEnumerable<int> redacted)
    {
        IntPtr copy = FPDF_LoadMemDocument64(result.Pointer, result.Length, (byte[]?)null);
        try
        {
            bool right = copy != IntPtr.Zero && FPDF_GetPageCount(copy) == _pageCount && redacted.All(index =>
            {
                IntPtr page = FPDF_LoadPage(copy, index);
                if (page == IntPtr.Zero) return false;
                bool alone = FPDFPage_CountObjects(page) == 1 && FPDFPageObj_GetType(FPDFPage_GetObject(page, 0)) == FPDF_PAGEOBJ_IMAGE && FPDFPage_GetAnnotCount(page) == 0;
                FPDF_ClosePage(page);
                return alone;
            });
            if (!right) throw new EngineException(WorkerErrorCode.VerificationFailed, "No se pudo comprobar que lo ocultado haya desaparecido, así que no se guardó. El original no cambió.");
        }
        finally
        {
            if (copy != IntPtr.Zero) FPDF_CloseDocument(copy);
        }
    }

    private const int MaxPhrases = 200;
    private const int MaxAreaChars = 100_000;
    private static readonly char[] LineBreaks = ['\r', '\n'];
    private const int MaxPhraseChars = 120;

    /// <summary>Texto (por líneas) bajo las zonas marcadas, en el documento abierto.</summary>
    /// <param name="complete">Falso si no se pudo leer una página o había más texto del que se busca.</param>
    private unsafe List<string> TextUnderAreas(RedactArea[] areas, out bool complete)
    {
        complete = true;
        var phrases = new List<string>();
        foreach (var group in areas.GroupBy(a => a.PageIndex))
        {
            IntPtr page = FPDF_LoadPage(_document, group.Key);
            if (page == IntPtr.Zero) { complete = false; continue; }
            IntPtr text = IntPtr.Zero;
            try
            {
                text = FPDFText_LoadPage(page);
                if (text == IntPtr.Zero) { complete = false; continue; }
                foreach (var a in group)
                {
                    FPDF_DeviceToPage(page, 0, 0, NormScale, NormScale, 0, (int)Math.Round(a.X1 * NormScale), (int)Math.Round(a.Y1 * NormScale), out double x1, out double y1);
                    FPDF_DeviceToPage(page, 0, 0, NormScale, NormScale, 0, (int)Math.Round(a.X2 * NormScale), (int)Math.Round(a.Y2 * NormScale), out double x2, out double y2);
                    double left = Math.Min(x1, x2), right = Math.Max(x1, x2), top = Math.Max(y1, y2), bottom = Math.Min(y1, y2);
                    int needed = FPDFText_GetBoundedText(text, left, top, right, bottom, null, 0);
                    if (needed <= 0) continue;
                    if (needed > MaxAreaChars) complete = false;
                    needed = Math.Min(needed, MaxAreaChars);
                    var buffer = new char[needed + 1];
                    int written;
                    fixed (char* b = buffer) written = FPDFText_GetBoundedText(text, left, top, right, bottom, b, needed);
                    string found = new(buffer, 0, Math.Clamp(written, 0, needed));
                    Array.Clear(buffer);
                    foreach (string line in found.Split(LineBreaks, StringSplitOptions.RemoveEmptyEntries))
                    {
                        foreach (string phrase in SearchFragments(NormalizeForSearch(line)))
                        {
                            if (phrases.Contains(phrase)) continue;
                            if (phrases.Count >= MaxPhrases) { complete = false; return phrases; }
                            phrases.Add(phrase);
                        }
                    }
                }
            }
            finally
            {
                if (text != IntPtr.Zero) FPDFText_ClosePage(text);
                FPDF_ClosePage(page);
            }
        }
        return phrases;
    }

    /// <summary>
    /// Qué buscar de una línea ocultada: la línea completa, el valor que sigue a un rótulo («Nombre: Ana Rojas» →
    /// «ana rojas», que puede repetirse con otro rótulo) y cada fragmento con cifras (RUT, cuentas, teléfonos).
    /// Las palabras sueltas sin cifras no se buscan: darían avisos falsos con palabras comunes.
    /// </summary>
    internal static IEnumerable<string> SearchFragments(string line)
    {
        static bool Enough(string s) => s.Count(char.IsLetterOrDigit) >= 3;
        static string Cut(string s) => s.Length > MaxPhraseChars ? s[..MaxPhraseChars] : s;
        if (!Enough(line)) yield break; // demasiado corto: daría avisos falsos
        yield return Cut(line);
        int colon = line.LastIndexOf(':');
        if (colon >= 0 && colon < line.Length - 1)
        {
            string value = line[(colon + 1)..].Trim();
            if (Enough(value) && value != line) yield return Cut(value);
        }
        foreach (string token in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string t = token.Trim('.', ',', ';', ':', '(', ')', '[', ']', '"', '\'');
            if (t.Length >= 4 && t.Any(char.IsDigit) && t != line) yield return Cut(t);
        }
    }

    /// <summary>Minúsculas y espacios simples, para comparar texto sin importar saltos de línea ni mayúsculas.</summary>
    private static string NormalizeForSearch(string s) =>
        string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    /// <summary>
    /// Abre el resultado y busca cada fragmento ocultado en el texto de todas las páginas, los comentarios, el índice y
    /// la información del documento. Devuelve las notas para el usuario.
    /// </summary>
    private unsafe ProcessedNative VerifyRedaction(NativeBuffer result, List<string> phrases, bool complete, bool formRemoved)
    {
        var notes = new ReportNotes();
        notes.Add(NoteSection.Removed,
            "Se quitaron la información del documento (título, autor, etc.), los metadatos XMP y la estructura de accesibilidad, " +
            "que podían repetir lo ocultado. Las páginas ocultadas se convirtieron en imagen: tampoco queda su capa de texto OCR.");
        if (formRemoved) notes.Add(NoteSection.Kept, "Una página ocultada tenía campos de formulario: el formulario quedó fijo en todas las páginas.");
        if (!complete) notes.Add(NoteSection.NotReviewed, "No se pudo leer todo el texto que había en las zonas marcadas.");
        complete &= AddWhatRedactionKeeps(notes, result, ScanLimit);
        ProcessedNative Partial()
        {
            notes.Add(NoteSection.Attention, phrases.Count == 0
                ? "No se pudo confirmar que lo ocultado no se repita en otra parte de la copia. Lea «No se revisó» antes de compartirla."
                : $"Verificación parcial: se buscó el texto ocultado ({phrases.Count} fragmento(s)) y no apareció donde se pudo buscar, pero puede repetirse en lo que no se revisó. Lea «No se revisó» antes de compartir la copia.");
            return notes.With(result, Verification.Partial);
        }
        if (phrases.Count == 0)
        {
            notes.Add(NoteSection.NotReviewed, "Las zonas marcadas no tenían texto seleccionable (por ejemplo, una imagen o un escaneo sin OCR): no hay texto " +
                      "que buscar en el resto del documento. Revise a la vista que no se repita en otras páginas.");
            return Partial();
        }

        IntPtr doc = IntPtr.Zero;
        var found = new Dictionary<string, string>();
        var unread = new List<int>();
        bool outline = true;
        try
        {
            doc = FPDF_LoadMemDocument64(result.Pointer, result.Length, (byte[]?)null);
            if (doc == IntPtr.Zero)
            {
                notes.Add(NoteSection.Attention, "No se pudo abrir el resultado para verificarlo: revíselo antes de compartirlo.");
                return notes.With(result, Verification.Failed);
            }
            void Look(string haystack, string where)
            {
                if (haystack.Length == 0) return;
                string normalized = NormalizeForSearch(haystack);
                foreach (string p in phrases)
                {
                    if (!found.ContainsKey(p) && normalized.Contains(p, StringComparison.Ordinal)) found[p] = where;
                }
            }

            int pages = FPDF_GetPageCount(doc);
            long loaded = 0;
            for (int i = 0; i < pages && found.Count < phrases.Count; i++)
            {
                if (loaded > MaxFlattenedBytes)
                {
                    // Se revisa todo igual, pero sin juntar en memoria las fotos de todas las páginas.
                    FPDF_CloseDocument(doc);
                    loaded = 0;
                    doc = FPDF_LoadMemDocument64(result.Pointer, result.Length, (byte[]?)null);
                    if (doc == IntPtr.Zero) throw new EngineException(WorkerErrorCode.OutOfMemory, "No hay memoria suficiente para generar el documento.");
                }
                IntPtr page = FPDF_LoadPage(doc, i);
                if (page == IntPtr.Zero) { unread.Add(i + 1); continue; }
                loaded += PictureBytes(page);
                IntPtr text = IntPtr.Zero;
                try
                {
                    text = FPDFText_LoadPage(page);
                    if (text == IntPtr.Zero) unread.Add(i + 1);
                    else
                    {
                        int total = FPDFText_CountChars(text), n = Math.Min(total, Limits.MaxPageTextChars);
                        if (total < 0 || total > n) unread.Add(i + 1);
                        if (n > 0)
                        {
                            var chars = new char[n + 1];
                            int written;
                            fixed (char* c = chars) written = FPDFText_GetText(text, 0, n, c);
                            Look(new string(chars, 0, Math.Clamp(written - 1, 0, n)), $"en el texto de la página {i + 1}");
                        }
                    }
                    for (int k = 0; k < FPDFPage_GetAnnotCount(page); k++)
                    {
                        IntPtr annot = FPDFPage_GetAnnot(page, k);
                        if (annot == IntPtr.Zero) continue;
                        try
                        {
                            Look(ReadUtf16((b, len) => FPDFAnnot_GetStringValue(annot, "Contents", b, len)), $"en un comentario de la página {i + 1}");
                            Look(ReadUtf16((b, len) => FPDFAnnot_GetStringValue(annot, "V", b, len)), $"en un campo de la página {i + 1}");
                        }
                        finally
                        {
                            FPDFPage_CloseAnnot(annot);
                        }
                    }
                }
                finally
                {
                    if (text != IntPtr.Zero) FPDFText_ClosePage(text);
                    FPDF_ClosePage(page);
                }
            }

            // Índice (marcadores), con límite de elementos y protección contra ciclos.
            var seen = new HashSet<IntPtr>();
            var stack = new Stack<IntPtr>();
            stack.Push(FPDFBookmark_GetFirstChild(doc, IntPtr.Zero));
            while (stack.Count > 0 && seen.Count < Limits.MaxOutlineItems)
            {
                IntPtr b = stack.Pop();
                if (b == IntPtr.Zero || !seen.Add(b)) continue;
                Look(ReadUtf16((buf, len) => FPDFBookmark_GetTitle(b, buf, len)), "en el índice (marcadores)");
                stack.Push(FPDFBookmark_GetNextSibling(doc, b));
                stack.Push(FPDFBookmark_GetFirstChild(doc, b));
            }
            outline = !stack.Any(b => b != IntPtr.Zero && !seen.Contains(b));
        }
        finally
        {
            if (doc != IntPtr.Zero) FPDF_CloseDocument(doc);
        }

        if (unread.Count > 0) notes.Add(NoteSection.NotReviewed, $"No se pudo revisar todo el texto de {unread.Count} página(s). La primera es la {unread[0]}.");
        if (!outline) notes.Add(NoteSection.NotReviewed, "El índice es demasiado largo: no se revisó entero.");
        notes.Add(NoteSection.NotReviewed, "Las imágenes de otras páginas no se revisan: si el dato aparece en una foto o escaneo, ocúltelo también.");
        if (found.Count > 0)
        {
            foreach (var (phrase, where) in found.Take(10))
            {
                string shown = phrase.Length > 40 ? phrase[..40] + "…" : phrase;
                notes.Add(NoteSection.Attention, $"ATENCIÓN: «{shown}» todavía aparece {where}. Márquelo también y vuelva a ocultar sobre esta copia.");
            }
            if (found.Count > 10) notes.Add(NoteSection.Attention, $"…y {found.Count - 10} fragmento(s) más siguen apareciendo.");
            return notes.With(result, Verification.Failed);
        }
        if (!complete || unread.Count > 0 || !outline) return Partial();
        notes.Add(NoteSection.Checked, $"Verificación: el texto ocultado ({phrases.Count} fragmento(s)) no se encontró en el texto de las páginas, los comentarios, los campos ni el índice.");
        return notes.With(result, Verification.Complete);
    }

    /// <summary>
    /// Ocultar no toca los adjuntos, las capas ni los metadatos de cada imagen, y el dato puede estar también ahí. No se quitan sin
    /// preguntar: se dice que quedan y cómo quitarlos.
    /// </summary>
    /// <returns>Falso si queda algo donde no se buscó.</returns>
    private static bool AddWhatRedactionKeeps(ReportNotes notes, NativeBuffer result, int maxObjects)
    {
        StructureReport s;
        try
        {
            s = InspectStructure(result, maxObjects);
        }
        catch (EngineException)
        {
            notes.Add(NoteSection.NotReviewed, "No se pudo revisar si la copia lleva adjuntos, capas o metadatos.");
            return false;
        }
        const string Clean = " Si el dato puede estar ahí, use después Limpiar datos ocultos sobre esta copia.";
        if (s.Objects.EmbeddedFiles > 0) notes.Add(NoteSection.NotReviewed, $"La copia conserva sus archivos adjuntos ({s.Objects.EmbeddedFiles}) y THOR no busca dentro de ellos." + Clean);
        if (s.HiddenLayers > 0) notes.Add(NoteSection.NotReviewed, "La copia conserva capas ocultas: se buscó en su texto, pero no en sus imágenes." + Clean);
        if (s.Objects.Metadata > 0) notes.Add(NoteSection.NotReviewed, "Algunas imágenes u otras partes del archivo conservan metadatos propios, que no se revisan." + Clean);
        if (!s.Objects.Complete) notes.Add(NoteSection.NotReviewed, "El archivo tiene demasiados objetos: no se revisaron todos.");
        return s.Objects.Complete && s.Warnings == 0 && s.Objects.EmbeddedFiles == 0 && s.HiddenLayers == 0 && s.Objects.Metadata == 0;
    }
}
