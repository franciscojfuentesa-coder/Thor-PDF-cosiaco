using System.Runtime.InteropServices;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Pdf;
using static ThorPdf.Worker.PdfiumNative;

namespace ThorPdf.Worker;

/// <summary>
/// Guardar el documento con sus cambios. Lo normal es agregarlos al final (los bytes originales quedan intactos y una firma
/// digital sigue siendo comprobable); reescribirlo entero es la alternativa, y con firma solo si el usuario lo aceptó.
/// </summary>
internal sealed partial class PdfEngine
{
    /// <summary>Hay al menos una firma digital puesta. Un campo de firma todavía vacío no cuenta.</summary>
    private bool HasSignature() => HasSignature(_document);

    private static unsafe bool HasSignature(IntPtr document)
    {
        int count = Math.Min(FPDF_GetSignatureCount(document), 1_000);
        for (int i = 0; i < count; i++)
        {
            if (FPDFSignatureObj_GetByteRange(FPDF_GetSignatureObject(document, i), null, 0) > 0) return true;
        }
        return false;
    }

    /// <summary>El documento está certificado y su autor no permite los cambios hechos.</summary>
    private bool CertificationForbidsChanges()
    {
        int count = Math.Min(FPDF_GetSignatureCount(_document), 1_000);
        for (int i = 0; i < count; i++)
        {
            uint allowed = FPDFSignatureObj_GetDocMDPPermission(FPDF_GetSignatureObject(_document, i));
            if (allowed == 1 || (allowed == 2 && _commented)) return true;
        }
        return false;
    }

    public byte[] SaveWithChanges(SaveDocumentRequest? request = null)
    {
        using var saved = SaveNativeWithChanges(request);
        return saved.Memory.ToArray();
    }

    /// <summary>
    /// El documento con sus cambios, en memoria nativa para enviarlo a la ventana sin pasar por el montón administrado (con PDF
    /// de cientos de MB, una copia más superaba la memoria del motor).
    /// </summary>
    public NativeBuffer SaveNativeWithChanges(SaveDocumentRequest? request = null)
    {
        RequireDocument();
        request ??= new SaveDocumentRequest();
        bool signed = HasSignature();
        if (request.QuarterTurns != 0) RequireAssemblyAllowed(_document);
        if (signed && !request.AllowSignatureLoss && CertificationForbidsChanges())
        {
            throw new EngineException(WorkerErrorCode.SignatureAtRisk,
                "El autor certificó este documento y no permite cambiarlo así: si se guarda, los lectores mostrarán la firma como no válida.");
        }
        RequireRoom(0.85); // menos de lo que se reserva de todos modos: nunca se niega un guardado que habría cabido
        PurgeAnnotations();
        OwnObjects();
        if (request.QuarterTurns == 0) return SaveCurrent(signed, request.AllowSignatureLoss);

        int turned = 0;
        try
        {
            for (; turned < _pageCount; turned++) TurnPage(turned, request.QuarterTurns);
            return SaveCurrent(signed, request.AllowSignatureLoss);
        }
        finally
        {
            // El giro es solo de la copia: el documento abierto vuelve a quedar como estaba.
            for (int i = 0; i < turned; i++) TurnPage(i, 4 - request.QuarterTurns);
        }
    }

    private void TurnPage(int index, int quarterTurns)
    {
        IntPtr page = FPDF_LoadPage(_document, index);
        if (page == IntPtr.Zero) throw new EngineException(WorkerErrorCode.PageError, $"No se pudo girar la página {index + 1}.");
        FPDFPage_SetRotation(page, (((FPDFPage_GetRotation(page) % 4) + 4) % 4 + quarterTurns) % 4);
        FPDF_ClosePage(page);
    }

    private bool _savedIncrementally;

    private NativeBuffer SaveCurrent(bool signed, bool allowSignatureLoss)
    {
        _savedIncrementally = false;
        var saved = WriteCurrent(signed, allowSignatureLoss);
        try
        {
            if (!_savedIncrementally && !IsEncrypted) RequireSameAsOpen(saved); // agregado al final, lo que había no se toca
            ExpectCurrent(_savedIncrementally); // ahora: después el documento abierto puede seguir cambiando
            return saved;
        }
        catch
        {
            ((IDisposable)saved).Dispose();
            throw;
        }
    }

    private unsafe NativeBuffer WriteCurrent(bool signed, bool allowSignatureLoss)
    {
        long hint = (long)_bufferLength + Math.Max(8L * 1024 * 1024, (long)_bufferLength / 10);
        // Agrandar el búfer exige tener el viejo y el nuevo a la vez, y aquí es frecuente llegar al límite: con uno de 300 MB eran 370 MB
        // más. Salvo con firma o contraseña, donde el límite es el general, se pide entero desde el principio.
        long limit = IncrementalLimit(signed);
        if (Append(_document, _bufferLength, signed || IsEncrypted ? hint : limit, limit, signed, IsEncrypted) is { } appended)
        {
            _savedIncrementally = true;
            return appended;
        }
        if (signed && !allowSignatureLoss)
        {
            throw new EngineException(WorkerErrorCode.SignatureAtRisk,
                "No se pudieron agregar los cambios sin tocar lo firmado. Se puede guardar reescribiendo el documento, pero la firma digital dejará de ser válida.");
        }
        var (whole, size) = SaveNative(_document, FPDF_NO_INCREMENTAL, hint);
        if (IsEncrypted && new ReadOnlySpan<byte>((void*)whole, checked((int)size)).LastIndexOf("/Encrypt"u8) < 0)
        {
            Marshal.FreeHGlobal(whole);
            throw new EngineException(WorkerErrorCode.UnsupportedSecurity, "No se guardó: el resultado habría perdido la contraseña o los permisos del original.");
        }
        return new NativeBuffer(whole, size);
    }

    /// <summary>El documento con sus cambios agregados al final, o nulo si no se pudo, crecía demasiado o el resultado no quedaría sano.</summary>
    /// <param name="source">Tamaño del archivo del que se abrió.</param>
    private static unsafe NativeBuffer? Append(IntPtr document, nuint source, long hint, long limit, bool signed, bool encrypted)
    {
        try
        {
            var (buffer, length) = SaveNative(document, FPDF_INCREMENTAL, hint, limit);
            // Defecto de PDFium con catálogos de generación ≠ 0: el resultado no se abriría bien.
            if (PdfAppendix.RootLooksValid(new ReadOnlySpan<byte>((void*)buffer, checked((int)length))))
            {
                long capacity = s_nativeCapacity;
                WriteXrefProperly(ref buffer, ref length, ref capacity);
                // Un archivo guardado con una versión anterior de THOR puede traer esa tabla mal escrita: se reescribe entero y queda
                // sano. Con firma no: lo firmado no se toca.
                if (signed || XrefStreams.ChainLooksValid(new ReadOnlySpan<byte>((void*)buffer, checked((int)length))))
                {
                    // Lo que PDFium volvió a escribir sin que cambiara, fuera. Con contraseña no: cada vez cifra distinto y no se puede comparar.
                    if (!encrypted) length = (nuint)IncrementalTrim.Trim(new Span<byte>((void*)buffer, checked((int)length)), (long)source);
                    return new NativeBuffer(buffer, length) { Capacity = (nuint)capacity };
                }
            }
            Marshal.FreeHGlobal(buffer);
        }
        catch (EngineException ex) when (ex.Code != WorkerErrorCode.PageError)
        {
            // No se pudo, o crecía demasiado.
        }
        return null;
    }

    /// <summary>
    /// Las veces que no se pudo agregar al final y hubo que hacer otra copia entera, con su motivo: con cientos de MB son las que agotan la memoria. Solo en memoria y sin nada del
    /// documento; lo miran las pruebas y las mediciones.
    /// </summary>
    internal static List<string> WholeCopies { get; } = [];
    private static string s_whyNot = "";

    private static void NoteWholeCopy(string what, string? why = null)
    {
        if (WholeCopies.Count < 32) WholeCopies.Add($"{what}: {why ?? s_whyNot}");
    }

    /// <summary>
    /// Lo mismo, pero a continuación de la copia de la que se abrió <paramref name="document"/> y en su propio búfer, sin otra igual de grande. Falso si no cupo o no quedó sano:
    /// entonces <paramref name="pdf"/> sigue como estaba.
    /// </summary>
    private static unsafe bool AppendInPlace(IntPtr document, NativeBuffer pdf)
    {
        (s_nativeTarget, s_nativeLength, s_nativeKept, s_nativeCapacity, s_nativeInPlace) = (pdf.Pointer, 0, (long)pdf.Length, (long)pdf.Capacity, pdf);
        s_saveLimit = (long)pdf.Capacity; // no el de un documento: lo que se repite se quita después, y esto lo reescribe qpdf
        s_nativeFailed = s_saveOverflow = false;
        try
        {
            var writer = new FPDF_FILEWRITE { Version = 1, WriteBlock = &NativeWriteBlock };
            if (FPDF_SaveAsCopy(document, &writer, FPDF_INCREMENTAL) == 0 || s_nativeFailed || s_nativeLength < s_nativeKept)
            {
                s_whyNot = s_saveOverflow ? "no cabía" : s_nativeFailed ? "lo escrito no calzaba o faltó memoria" : "PDFium no lo escribió";
                return false;
            }
            WriteLinks(new Span<byte>((byte*)pdf.Pointer + s_nativeKept, checked((int)(s_nativeLength - s_nativeKept))));
            var (buffer, length, capacity) = (pdf.Pointer, (nuint)s_nativeLength, (long)pdf.Capacity);
            s_whyNot = "el resultado no quedaba sano";
            if (!PdfAppendix.RootLooksValid(new ReadOnlySpan<byte>((void*)buffer, checked((int)length))) || !WriteXrefProperly(ref buffer, ref length, ref capacity, pdf) ||
                !XrefStreams.ChainLooksValid(new ReadOnlySpan<byte>((void*)buffer, checked((int)length)))) return false;
            pdf.Extend((nuint)IncrementalTrim.Trim(new Span<byte>((void*)buffer, checked((int)length)), s_nativeKept));
            pdf.Borrowed?.Shrink((long)pdf.Length);
            return true;
        }
        finally
        {
            (s_nativeTarget, s_nativeKept, s_nativeInPlace) = (IntPtr.Zero, 0, null);
        }
    }

    /// <summary>
    /// El documento con sus cambios, para que qpdf lo reescriba después solo con lo que se usa. Agregarlos al final no obliga a PDFium a cargar el documento entero, como sí hace
    /// escribirlo completo: con uno de 420 MB eran otros tantos, y ocultar no cabía en el motor cuando además estaba abierto desde la memoria (tras un OCR o crear campos).
    /// </summary>
    /// <param name="whole">Es la copia entera de PDFium, y no el documento con los cambios al final.</param>
    private NativeBuffer SaveForRewriting(out bool whole)
    {
        whole = IsEncrypted;
        if (whole) return SaveDecrypted(); // sin cifrar no hay cómo agregarlo al final
        if (OpenWithChanges() is { } open) return open;
        PurgeAnnotations();
        OwnObjects();
        long limit = IncrementalLimit(signed: false);
        if (Append(_document, _bufferLength, limit, limit, signed: false, encrypted: false) is { } appended) return appended;
        whole = true;
        return SaveDecrypted();
    }

    /// <summary>
    /// Si el documento ya está en la memoria del motor, sus cambios a continuación de él, sin otra copia: el documento abierto no se mueve ni cambia, y PDFium solo lee hasta donde
    /// terminaba. Es para que qpdf lo reescriba; no es un archivo para entregar. Soltarlo quita lo agregado. Nulo si está cifrado, si se lee del archivo o si no se pudo.
    /// </summary>
    private NativeBuffer? OpenWithChanges()
    {
        if (_memory is null || IsEncrypted) return null;
        PurgeAnnotations();
        OwnObjects();
        var open = new NativeBuffer(_memory.Pointer, _bufferLength) { Capacity = (nuint)_memory.Capacity, Borrowed = _memory };
        bool done = false;
        try
        {
            // Si ya se leyó entero, PDFium escribe otra vez todas sus fotos y después se quitan: por eso el sitio es para más que el documento.
            done = AppendInPlace(_document, open);
            return done ? open : null;
        }
        finally
        {
            if (!done)
            {
                open.Wipe();
                NoteWholeCopy("leer los cambios");
            }
        }
    }

    /// <summary>El sitio de direcciones que se aparta para <see cref="OpenWithChanges"/>. No es memoria: solo cuenta lo que se usa.</summary>
    private static long RoomToAppend(long source) => Math.Min(int.MaxValue / 4096 * 4096L, 2 * source + source / 4 + RoomToFlatten);

    /// <summary>Corrige la tabla de referencias que agregó PDFium, sin copiar el documento (ver <see cref="XrefStreams"/>).</summary>
    /// <returns>Falso si no cabía y no se podía agrandar.</returns>
    private static unsafe bool WriteXrefProperly(ref IntPtr buffer, ref nuint length, ref long capacity, NativeBuffer? inPlace = null)
    {
        if (XrefStreams.RepairedTail(new ReadOnlySpan<byte>((void*)buffer, checked((int)length)), out int start) is not { } tail) return true;
        long total = start + tail.Length;
        if (inPlace is not null && (start < (long)inPlace.Length || !inPlace.Ensure(total))) return false; // lo que ya estaba no se toca
        if (total > capacity)
        {
            buffer = Marshal.ReAllocHGlobal(buffer, (nint)total);
            capacity = total;
        }
        Marshal.Copy(tail, 0, (IntPtr)((byte*)buffer + start), tail.Length);
        length = (nuint)total;
        return true;
    }

    /// <summary>
    /// Cuánto puede crecer un guardado incremental. Al escribir en una página, PDFium carga todos los objetos del documento y
    /// después los agrega todos otra vez: un PDF de 90 MB quedaba en 180. Pasado este tamaño se corta y se guarda completo, que
    /// los escribe una sola vez. Con firma digital no se corta, porque el completo la rompería; tampoco con contraseña.
    /// </summary>
    private long IncrementalLimit(bool signed) => signed || IsEncrypted
        ? Limits.MaxDocumentBytes
        : Math.Min(Limits.MaxDocumentBytes, (long)_bufferLength + Math.Max(4L * 1024 * 1024, (long)_bufferLength / 4));

    /// <summary>Sitio para fijar los campos por partes a continuación del documento abierto (ver <see cref="MaxFlattenedBytes"/>).</summary>
    private const long RoomToFlatten = 4 * MaxFlattenedBytes;
}
