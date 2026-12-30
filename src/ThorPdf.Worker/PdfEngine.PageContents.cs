using System.Text;
using ThorPdf.Core.Ipc;
using static ThorPdf.Worker.PdfiumNative;

namespace ThorPdf.Worker;

/// <summary>
/// Ninguna copia se entrega si alguna de sus páginas quedó con menos que la original. En la 1.3.9, ocultar o fijar un formulario podía dejar vacías otras páginas, y la comprobación no
/// lo veía porque solo miraba las que se habían cambiado. Aquí se miran todas, sin dibujarlas: tamaño de la hoja, textos, fotos, dibujos y fuentes.
/// </summary>
internal sealed partial class PdfEngine
{
    /// <summary>Páginas que se miran antes de volver a abrir la copia: PDFium guarda lo que lee hasta que se cierra.</summary>
    private const int PagesPerPart = 64;

    /// <param name="Fonts">Si se pierden, PDFium pone otra en su lugar: el texto sigue ahí, pero no se ve igual.</param>
    internal sealed record PageContents(float Width, float Height, int Texts, int Images, int Others, string[] Fonts);

    /// <summary>Lo que tiene cada página de un documento guardado. Nulo donde no se puede leer.</summary>
    /// <param name="password">Con la que se abre, si la tiene.</param>
    internal static PageContents?[] ContentsOf(NativeBuffer pdf, string? password = null)
    {
        IntPtr document = IntPtr.Zero;
        try
        {
            document = Open();
            var found = new PageContents?[FPDF_GetPageCount(document)];
            long loaded = 0;
            for (int i = 0, since = 0; i < found.Length; i++, since++)
            {
                if (loaded > MaxFlattenedBytes || since >= PagesPerPart)
                {
                    FPDF_CloseDocument(document);
                    (loaded, since) = (0, 0);
                    document = Open();
                }
                (found[i], long bytes) = ContentsOf(document, i);
                loaded += bytes;
            }
            return found;
        }
        finally
        {
            if (document != IntPtr.Zero) FPDF_CloseDocument(document);
        }

        IntPtr Open()
        {
            document = IntPtr.Zero;
            IntPtr opened = LoadWithPassword(pdf.Pointer, pdf.Length, string.IsNullOrEmpty(password) ? null : password);
            return opened != IntPtr.Zero ? opened : throw LostContent();
        }
    }

    private static (PageContents? Contents, long PictureBytes) ContentsOf(IntPtr document, int index)
    {
        IntPtr page = FPDF_LoadPage(document, index);
        if (page == IntPtr.Zero) return (null, 0);
        try
        {
            if (FPDF_GetPageBoundingBox(page, out var box) == 0) return (null, 0);
            int texts = 0, images = 0, others = 0;
            long bytes = 0;
            var fonts = new SortedSet<string>(StringComparer.Ordinal);
            var known = new HashSet<IntPtr>();
            for (int i = 0, n = FPDFPage_CountObjects(page); i < n; i++)
            {
                IntPtr obj = FPDFPage_GetObject(page, i);
                switch (FPDFPageObj_GetType(obj))
                {
                    case FPDF_PAGEOBJ_TEXT:
                        texts++;
                        IntPtr font = FPDFTextObj_GetFont(obj);
                        if (font != IntPtr.Zero && known.Add(font)) fonts.Add(NameOf(font));
                        break;
                    case FPDF_PAGEOBJ_IMAGE:
                        images++;
                        bytes += FPDFImageObj_GetImageDataRaw(obj, IntPtr.Zero, 0);
                        break;
                    default:
                        others++;
                        break;
                }
            }
            return (new PageContents(box.Right - box.Left, box.Top - box.Bottom, texts, images, others, [.. fonts]), bytes);
        }
        finally
        {
            FPDF_ClosePage(page);
        }
    }

    private static unsafe string NameOf(IntPtr font)
    {
        Span<byte> name = stackalloc byte[256];
        nuint length;
        fixed (byte* p = name) length = FPDFFont_GetBaseFontName(font, p, (nuint)name.Length);
        return length is > 1 and <= 256 ? Encoding.UTF8.GetString(name[..((int)length - 1)]) : "";
    }

    /// <summary>
    /// Lanza si a una página le falta algo que tenía. Puede tener más: fijar un campo agrega su dibujo. Las que se cambiaron a propósito dicen qué se espera de ellas.
    /// </summary>
    /// <param name="edited">Su contenido se volvió a escribir: puede ir en otra cantidad de partes, pero no quedar en nada.</param>
    /// <param name="resized">Cambió de tamaño a propósito.</param>
    internal static void RequireSameContents(IReadOnlyList<PageContents?> before, IReadOnlyList<PageContents?> after, Func<int, bool>? replaced = null, Func<int, bool>? edited = null,
        Func<int, bool>? resized = null)
    {
        if (before.Count != after.Count) throw LostContent();
        for (int i = 0; i < before.Count; i++)
        {
            if (before[i] is not { } had || replaced?.Invoke(i) == true) continue; // la original tampoco se podía leer
            if (after[i] is not { } has) throw LostContent(i);
            bool size = resized?.Invoke(i) == true || Math.Abs(had.Width - has.Width) < 0.1f && Math.Abs(had.Height - has.Height) < 0.1f;
            bool all = edited?.Invoke(i) == true
                ? (had.Texts == 0 || has.Texts > 0) && (had.Images == 0 || has.Images > 0) && (had.Others == 0 || has.Others > 0)
                : has.Texts >= had.Texts && has.Images >= had.Images && has.Others >= had.Others && had.Fonts.All(has.Fonts.Contains);
            if (!size || !all) throw LostContent(i);
        }
    }

    /// <summary>La copia entera que escribió PDFium del documento abierto, o de otro.</summary>
    private void RequireSameAsOpen(NativeBuffer copy)
    {
        ReleaseRead(); // también lo que se leyó para escribir la copia
        RequireSameContents([.. Enumerable.Range(0, _pageCount).Select(ContentsOfOpen)], ContentsOf(copy), edited: _changedPages.Contains);
    }

    /// <summary>Lo que tiene una página del documento abierto, sin ir juntando lo que se lee.</summary>
    private PageContents? ContentsOfOpen(int index)
    {
        ReleaseBetweenPages();
        var (contents, bytes) = ContentsOf(_document, index);
        _read += bytes;
        return contents;
    }

    private static EngineException LostContent(int? page = null) => new(WorkerErrorCode.VerificationFailed, page is { } index
        ? $"No se guardó: a la página {index + 1} de la copia le faltaría contenido. El original no cambió."
        : "No se guardó: la copia no quedó completa. El original no cambió.");
}
