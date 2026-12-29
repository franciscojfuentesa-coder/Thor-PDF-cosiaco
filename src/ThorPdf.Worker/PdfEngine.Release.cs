using static ThorPdf.Worker.PdfiumNative;

namespace ThorPdf.Worker;

/// <summary>
/// Soltar lo que PDFium fue leyendo. Guarda los datos de cada foto que pasó por sus manos hasta que se cierra el documento: leer los campos o los comentarios de uno de 420 MB, o recorrerlo
/// antes de guardar, dejaba otros 420 MB ocupados que nadie iba a usar. Si no hay nada cambiado, volver a abrirlo desde el mismo lugar los devuelve y no se nota.
/// </summary>
internal sealed partial class PdfEngine
{
    /// <summary>Por debajo de esto no hay nada que ganar.</summary>
    internal long WorthReleasing { get; set; } = 32L << 20;

    /// <summary>Lo leído desde la última vez que se soltó, contando solo las fotos.</summary>
    private long _read;

    /// <summary>
    /// El documento abierto es igual que su archivo. Todo lo que lo cambia anota su página en <c>_changedPages</c>, y deshacer no la quita: ante la duda, se considera cambiado.
    /// </summary>
    internal bool Untouched => _changedPages.Count == 0 && _editPages.Count == 0 && _editSteps.Count == 0 && _annotUndo.Count == 0 && _deleted.Count == 0 && !_commented;

    /// <summary>Las veces que se soltó, para las pruebas.</summary>
    internal int Released { get; private set; }

    /// <summary>Anota lo que se leyó de una página del documento abierto, antes de cerrarla.</summary>
    private void CountRead(IntPtr page)
    {
        if ((long)_bufferLength >= WorthReleasing) _read += PictureBytes(page);
    }

    /// <summary>Al recorrer el documento, entre una página y otra: suelta lo leído si ya es mucho. No puede haber ninguna página suya abierta.</summary>
    private void ReleaseBetweenPages()
    {
        if (_read > MaxSourceBytes) ReleaseRead();
    }

    /// <summary>
    /// Vuelve a abrir el documento, si está igual que su archivo. Primero se abre el nuevo y después se cierra el anterior: si algo falla, sigue el que estaba. Con contraseña no,
    /// porque habría que tenerla guardada.
    /// </summary>
    private unsafe void ReleaseRead()
    {
        if ((long)_bufferLength < WorthReleasing || !Untouched || IsEncrypted) return;
        IntPtr again = _buffer != IntPtr.Zero ? FPDF_LoadMemDocument64(_buffer, _bufferLength, (byte[]?)null) : _fileAccess != null ? FPDF_LoadCustomDocument(_fileAccess, null) : IntPtr.Zero;
        if (again == IntPtr.Zero) return;
        if (FPDF_GetPageCount(again) != _pageCount)
        {
            FPDF_CloseDocument(again);
            return;
        }
        ExitForms(); // PDFium no admite dos documentos con formulario a la vez: el del nuevo se inicia después
        FPDF_CloseDocument(_document);
        _document = again;
        InitForms();
        _read = 0;
        Released++;
    }
}
