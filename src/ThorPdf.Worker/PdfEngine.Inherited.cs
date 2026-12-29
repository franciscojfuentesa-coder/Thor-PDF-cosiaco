using System.Runtime.InteropServices;
using System.Text;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Pdf;

namespace ThorPdf.Worker;

/// <summary>
/// Al fijar los campos de una página, PDFium solo mira lo que ella tiene escrito. Si las fuentes, las fotos o el tamaño de la hoja los hereda del documento (el PDF lo permite y muchos
/// programas lo hacen), le pone una lista vacía y tamaño carta: la página perdía su texto y sus fotos. Por eso antes se le escribe lo que hereda.
/// </summary>
internal sealed partial class PdfEngine
{
    private static readonly string[] s_inherited = ["/Resources", "/MediaBox", "/CropBox", "/Rotate"];

    /// <summary>
    /// El mismo documento con lo que heredan esas páginas escrito en cada una. Se agrega al final, sin copiarlo; si no se puede, se reescribe entero. Con otra copia, la que recibe queda
    /// suelta.
    /// </summary>
    private static unsafe NativeBuffer WithOwnAttributes(NativeBuffer pdf, IEnumerable<int> pages)
    {
        IntPtr q = QpdfNative.qpdf_init();
        try
        {
            QpdfNative.qpdf_silence_errors(q);
            Check(q, QpdfNative.qpdf_read_memory(q, Z("documento"), pdf.Pointer, pdf.Length, null), "leer el documento");
            var changed = new Dictionary<int, (int Number, int Generation, string Body)>();
            foreach (int index in pages)
            {
                uint page = QpdfNative.qpdf_get_page_n(q, (UIntPtr)index);
                var missing = new StringBuilder();
                foreach (string key in s_inherited)
                {
                    if (QpdfNative.qpdf_oh_has_key(q, page, Z(key)) == 0 && Inherited(page, key) is { } value) missing.Append(key).Append(' ').Append(value).Append(' ');
                }
                if (missing.Length > 0)
                {
                    string body = Text(QpdfNative.qpdf_oh_unparse_resolved(q, page));
                    int number = QpdfNative.qpdf_oh_get_object_id(q, page);
                    if (!body.EndsWith(">>", StringComparison.Ordinal)) throw new EngineException(WorkerErrorCode.FileCorrupt, "No se pudo preparar la copia: una página está dañada.");
                    changed[number] = (number, QpdfNative.qpdf_oh_get_generation(q, page), $"{body[..^2]}{missing}>>");
                }
                QpdfNative.qpdf_oh_release_all(q);
            }
            if (changed.Count == 0) return pdf;

            byte[]? tail = null;
            try
            {
                tail = ReplacedObjects.Tail(new ReadOnlySpan<byte>((void*)pdf.Pointer, checked((int)pdf.Length)), changed.Values);
            }
            catch (FormatException)
            {
                // Una estructura poco común: la reescribe qpdf.
            }
            if (tail is not null && pdf.Ensure((long)pdf.Length + tail.Length))
            {
                Marshal.Copy(tail, 0, (IntPtr)((byte*)pdf.Pointer + pdf.Length), tail.Length);
                pdf.Extend(pdf.Length + (nuint)tail.Length);
                return pdf;
            }
            NoteWholeCopy("escribir lo que heredan las páginas", tail is null ? "la tabla de referencias no es de las conocidas" : "no cabía");
            Check(q, QpdfNative.qpdf_push_inherited_attributes_to_page(q), "preparar las páginas");
            var whole = WriteWithQpdf(q, pdf.Rewritten, "escribir el documento");
            QpdfNative.qpdf_cleanup(ref q); // antes de soltar la memoria que está leyendo
            pdf.Wipe();
            return whole;
        }
        finally
        {
            if (q != IntPtr.Zero) QpdfNative.qpdf_cleanup(ref q);
        }

        string? Inherited(uint page, string key)
        {
            uint node = page;
            for (int depth = 0; depth < 64; depth++) // un documento dañado puede apuntarse a sí mismo
            {
                if (QpdfNative.qpdf_oh_has_key(q, node, Z("/Parent")) == 0) return null;
                node = QpdfNative.qpdf_oh_get_key(q, node, Z("/Parent"));
                if (QpdfNative.qpdf_oh_is_dictionary(q, node) == 0) return null;
                if (QpdfNative.qpdf_oh_has_key(q, node, Z(key)) != 0) return Text(QpdfNative.qpdf_oh_unparse(q, QpdfNative.qpdf_oh_get_key(q, node, Z(key))));
            }
            return null;
        }

        // Byte por byte: un texto con otra codificación cambiaría.
        static string Text(IntPtr text) => Encoding.Latin1.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)text));
    }
}
