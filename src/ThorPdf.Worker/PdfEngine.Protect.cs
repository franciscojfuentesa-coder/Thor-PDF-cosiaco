using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;
using static ThorPdf.Worker.PdfiumNative;

namespace ThorPdf.Worker;

/// <summary>
/// Proteger con contraseña (AES-256, revisión 6) usando qpdf dentro del motor aislado, y quitar la protección.
/// PDFium no sabe cifrar; qpdf sí, y su API en C trabaja en memoria.
/// </summary>
internal sealed partial class PdfEngine
{
    private const uint FPDF_REMOVE_SECURITY = 3;

    private bool IsEncrypted => FPDF_GetSecurityHandlerRevision(_document) != -1;

    /// <summary>
    /// El documento actual, con cambios y sin cifrado (para volver a cifrarlo o entregarlo sin protección). Reescrito completo (no incremental): qpdf necesita una
    /// estructura limpia. Quien lo pide lo borra con <see cref="NativeBuffer.Wipe"/>.
    /// </summary>
    private NativeBuffer SaveDecrypted()
    {
        PurgeAnnotations();
        OwnObjects();
        var whole = SaveWhole(_document, _bufferLength, IsEncrypted ? FPDF_REMOVE_SECURITY : FPDF_NO_INCREMENTAL);
        try
        {
            RequireSameAsOpen(whole);
            return whole;
        }
        catch
        {
            whole.Wipe();
            throw;
        }
    }

    private static NativeBuffer SaveWhole(IntPtr document, nuint source, uint flags = FPDF_NO_INCREMENTAL)
    {
        var (buffer, length) = SaveNative(document, flags, RoomFor(source));
        return new NativeBuffer(buffer, length) { Capacity = (nuint)s_nativeCapacity };
    }

    /// <summary>Solo quien tiene todos los permisos (sin restricciones o con la contraseña de permisos) puede cambiar la protección.</summary>
    private void RequireFullPermissions()
    {
        if (!IsEncrypted || _ownerUnlocked) return;
        if (!HasAllPermissions(_document))
        {
            throw new EngineException(WorkerErrorCode.AssemblyNotAllowed,
                "Para cambiar la protección de este PDF hay que abrirlo con su contraseña de permisos (propietario).");
        }
    }

    /// <summary>Verdadero si se comprobó la contraseña de permisos del documento abierto.</summary>
    private bool _ownerUnlocked;

    /// <summary>
    /// Comprueba la contraseña de permisos abriendo una segunda copia del archivo original. Si da todos los
    /// permisos, se puede cambiar o quitar la protección sin perder los cambios hechos en el documento abierto.
    /// </summary>
    public void UnlockOwner(string password)
    {
        RequireDocument();
        if (!IsEncrypted) throw new EngineException(WorkerErrorCode.InvalidRequest, "Este documento no está protegido.");
        IntPtr probe = LoadCurrentWithPassword(password);
        if (probe == IntPtr.Zero) throw new EngineException(WorkerErrorCode.PasswordRequired, "La contraseña no es correcta.");
        try
        {
            // Con la contraseña de propietario PDFium concede todos los permisos; con la de abrir, solo los del autor.
            if (!HasAllPermissions(probe))
            {
                throw new EngineException(WorkerErrorCode.PasswordRequired,
                    "Esa es la contraseña para abrir, no la de permisos. Para cambiar la protección se necesita la contraseña de permisos.");
            }
            _ownerUnlocked = true;
        }
        finally
        {
            FPDF_CloseDocument(probe);
        }
    }

    /// <summary>Para las pruebas: el motor envía <see cref="RemoveProtectionNative"/> sin copiarla.</summary>
    public byte[] RemoveProtection() => ToArray(RemoveProtectionNative());

    public NativeBuffer RemoveProtectionNative()
    {
        RequireDocument();
        RequireRoom();
        if (!IsEncrypted) throw new EngineException(WorkerErrorCode.InvalidRequest, "Este documento no está protegido.");
        RequireFullPermissions();
        return SaveDecrypted();
    }

    /// <summary>Para las pruebas: el motor envía <see cref="ProtectNative"/> sin copiarlo.</summary>
    public byte[] Protect(ProtectRequest request) => ToArray(ProtectNative(request));

    public NativeBuffer ProtectNative(ProtectRequest request)
    {
        RequireDocument();
        RequireRoom();
        RequireFullPermissions();
        if (!QpdfNative.IsAvailable) throw new EngineException(WorkerErrorCode.Unknown, "No se encontró qpdf junto al motor.");

        if (request.PermissionsPassword.Length == 0)
        {
            request = request with { PermissionsPassword = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)) }; // nadie la conoce: los permisos quedan fijos
        }
        ReleaseRead();
        var plain = SoundForRewriting(out bool whole);
        NativeBuffer? result = null;
        IntPtr q = QpdfNative.qpdf_init();
        try
        {
            if (q == IntPtr.Zero) throw new EngineException(WorkerErrorCode.OutOfMemory, "No se pudo iniciar qpdf.");
            QpdfNative.qpdf_silence_errors(q);
            Check(q, QpdfNative.qpdf_read_memory(q, Z("documento"), plain.Pointer, plain.Length, null), "leer el documento");
            result = WriteWithQpdf(q, plain.Rewritten, "cifrar el documento", request);
            QpdfNative.qpdf_cleanup(ref q);
            // La copia entera de PDFium ya se comparó; si no, qpdf leyó la estructura del original y podría haberla entendido de otra manera.
            if (!whole) RequireSameContents(ContentsOf(plain), ContentsOf(result, request.OpenPassword));
            var done = result;
            result = null; // ahora es de quien lo pidió
            return done;
        }
        finally
        {
            if (q != IntPtr.Zero) QpdfNative.qpdf_cleanup(ref q); // primero qpdf, que todavía lee esa memoria
            plain.Wipe();
            result?.Wipe();
        }
    }

    /// <summary><see cref="SaveForRewriting"/>, solo si qpdf lo lee sin reparar nada; si no, conviene la copia entera de PDFium, con una estructura nueva.</summary>
    private NativeBuffer SoundForRewriting(out bool whole)
    {
        var copy = SaveForRewriting(out whole);
        if (whole || AnnotatedPages(copy) is not null) return copy;
        copy.Wipe();
        NoteWholeCopy("reescribir", "qpdf tuvo que reparar algo");
        whole = true;
        return SaveDecrypted();
    }

    private static byte[] ToArray(NativeBuffer buffer)
    {
        try
        {
            return buffer.Memory.ToArray();
        }
        finally
        {
            ((IDisposable)buffer).Dispose();
        }
    }

    /// <summary>Texto UTF-8 terminado en cero, como espera la API en C.</summary>
    private static byte[] Z(string text) => [.. Encoding.UTF8.GetBytes(text), 0];

    private static void Check(IntPtr q, int code, string step)
    {
        if ((code & QpdfNative.QPDF_ERRORS) == 0) return;
        string detail = "";
        IntPtr error = QpdfNative.qpdf_get_error(q);
        if (error != IntPtr.Zero) detail = Marshal.PtrToStringUTF8(QpdfNative.qpdf_get_error_full_text(q, error)) ?? "";
        throw QpdfProblem(step, detail);
    }
}
