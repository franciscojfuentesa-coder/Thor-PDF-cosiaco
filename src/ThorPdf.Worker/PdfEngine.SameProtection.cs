using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ThorPdf.Core.Ipc;
using static ThorPdf.Worker.PdfiumNative;

namespace ThorPdf.Worker;

/// <summary>
/// Un documento nuevo hecho a partir de uno restringido (extraer, reordenar, comprimir, limpiar) lleva la misma protección: las mismas contraseñas, los mismos permisos y el
/// mismo cifrado. Así cada operación depende solo de su permiso, en vez de exigirlos todos por miedo a entregar una copia sin restricciones.
/// </summary>
/// <remarks>
/// No hace falta conocer la contraseña de permisos: su comprobación está en el diccionario /Encrypt del original, y se copia tal cual junto con el identificador del archivo, del que
/// depende la clave. qpdf conserva el cifrado del documento que escribe; aquí ese documento es uno sin páginas, con el cifrado del original, al que se le copia lo generado.
/// </remarks>
internal sealed partial class PdfEngine
{
    private const string ProtectionLost = "No se pudo conservar la protección del original, así que no se creó la copia.";

    /// <summary>
    /// Con lo que se abrió el documento restringido, para volver a cifrar sus copias. No agrega nada que un volcado de este proceso no tuviera ya: PDFium guarda la clave mientras
    /// el documento está abierto. Se borra al cerrarlo.
    /// </summary>
    private byte[]? _password;

    /// <summary>Un PDF sin páginas con el cifrado del original. Se arma una vez por documento.</summary>
    private byte[]? _emptyProtected;

    /// <summary>Las copias conservan la protección: el documento tiene alguna restricción y no se abrió con la contraseña de permisos.</summary>
    private bool KeepsProtection => IsEncrypted && !HasAllPermissions(_document);

    /// <summary>Lo que se espera de una copia al comprobarla en el disco.</summary>
    public void ExpectSameProtection(int? pages = null) => ExpectCopy(pages ?? _pageCount, KeepsProtection, KeepsProtection && _openedWithPassword);

    private void RememberPassword(string? password)
    {
        ForgetPassword();
        if (!KeepsProtection) return;
        // Fija en memoria: si el recolector la moviera, quedaría una copia sin borrar.
        _password = GC.AllocateArray<byte>(Encoding.UTF8.GetByteCount(password ?? "") + 1, pinned: true);
        Encoding.UTF8.GetBytes(password ?? "", _password);
    }

    private void ForgetPassword()
    {
        CryptographicOperations.ZeroMemory(_password);
        (_password, _emptyProtected) = (null, null);
    }

    /// <summary>Antes de generar la copia: lee el cifrado del original mientras no hay otras copias en memoria.</summary>
    private unsafe void PrepareProtection()
    {
        if (!KeepsProtection || _emptyProtected is not null) return;
        if (!QpdfNative.IsAvailable) throw new EngineException(WorkerErrorCode.Unknown, "No se encontró qpdf junto al motor.");
        NativeBuffer? read = null;
        IntPtr q = IntPtr.Zero;
        try
        {
            if (_buffer == IntPtr.Zero)
            {
                read = new NativeBuffer(Marshal.AllocHGlobal((nint)_bufferLength), _bufferLength);
                if (s_file is null || !ReadAt(s_file, read.GetSpan(), 0)) throw new EngineException(WorkerErrorCode.FileCorrupt, ProtectionLost);
            }
            q = OpenProtected(read?.Pointer ?? _buffer, _bufferLength);
            uint trailer = QpdfNative.qpdf_get_trailer(q);
            _emptyProtected = EmptyDocument(Written("/Encrypt"), Written("/ID"));

            byte[] Written(string key)
            {
                IntPtr text = QpdfNative.qpdf_oh_unparse_resolved(q, QpdfNative.qpdf_oh_get_key(q, trailer, Z(key)));
                return MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)text).ToArray();
            }
        }
        finally
        {
            if (q != IntPtr.Zero) QpdfNative.qpdf_cleanup(ref q);
            (read as IDisposable)?.Dispose();
        }
    }

    private static byte[] EmptyDocument(byte[] encrypt, byte[] id)
    {
        using var pdf = new MemoryStream();
        var at = new List<long>();
        void Text(string s) => pdf.Write(Encoding.ASCII.GetBytes(s));
        Text("%PDF-1.7\n");
        at.Add(pdf.Length);
        Text("1 0 obj\n<</Type/Catalog/Pages 2 0 R>>\nendobj\n");
        at.Add(pdf.Length);
        Text("2 0 obj\n<</Type/Pages/Kids[]/Count 0>>\nendobj\n");
        at.Add(pdf.Length);
        Text("3 0 obj\n");
        pdf.Write(encrypt);
        Text("\nendobj\n");
        long table = pdf.Length;
        Text("xref\n0 4\n0000000000 65535 f \n");
        foreach (long offset in at) Text(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        Text("trailer\n<</Size 4/Root 1 0 R/Encrypt 3 0 R/ID ");
        pdf.Write(id);
        Text($">>\nstartxref\n{table}\n%%EOF\n");
        return pdf.ToArray();
    }

    /// <summary>Abre con qpdf algo cifrado igual que el documento abierto.</summary>
    private IntPtr OpenProtected(IntPtr pdf, nuint length)
    {
        byte[] utf8 = _password ?? throw new EngineException(WorkerErrorCode.InvalidRequest, ProtectionLost);
        // Hasta la revisión 4 las contraseñas no eran UTF-8: con una «ñ», cada programa escribió la suya. PDFium prueba las dos formas y aquí también.
        byte[] old = [.. Encoding.Latin1.GetBytes(Encoding.UTF8.GetString(utf8))];
        try
        {
            foreach (byte[] password in new[] { utf8, old })
            {
                IntPtr q = QpdfNative.qpdf_init();
                if (q == IntPtr.Zero) throw new EngineException(WorkerErrorCode.OutOfMemory, "No se pudo iniciar qpdf.");
                QpdfNative.qpdf_silence_errors(q);
                if ((QpdfNative.qpdf_read_memory(q, Z("documento"), pdf, length, password) & QpdfNative.QPDF_ERRORS) == 0) return q;
                QpdfNative.qpdf_cleanup(ref q);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(old);
        }
        throw new EngineException(WorkerErrorCode.UnsupportedSecurity, ProtectionLost);
    }

    /// <summary>La copia recién generada, con la protección del original si la tenía. Se queda con <paramref name="plain"/>: la borra o la devuelve.</summary>
    private NativeBuffer WithSameProtection(NativeBuffer plain, int pages)
    {
        if (!KeepsProtection) return plain;
        NativeBuffer? made = null;
        try
        {
            PrepareProtection();
            made = Encrypted(plain, pages);
            RequireSameProtection(made, pages);
            var result = made;
            made = null;
            return result;
        }
        finally
        {
            made?.Wipe();
            plain.Wipe();
        }
    }

    private unsafe NativeBuffer Encrypted(NativeBuffer plain, int pages)
    {
        fixed (byte* empty = _emptyProtected)
        {
            IntPtr q = IntPtr.Zero, source = IntPtr.Zero;
            try
            {
                q = OpenProtected((IntPtr)empty, (nuint)_emptyProtected!.Length);
                source = QpdfNative.qpdf_init();
                if (source == IntPtr.Zero) throw new EngineException(WorkerErrorCode.OutOfMemory, "No se pudo iniciar qpdf.");
                QpdfNative.qpdf_silence_errors(source);
                Check(source, QpdfNative.qpdf_read_memory(source, Z("documento"), plain.Pointer, plain.Length, null), "leer el documento");
                if (QpdfNative.qpdf_get_num_pages(source) != pages) throw new EngineException(WorkerErrorCode.PageError, ProtectionLost);
                // Primero las páginas: así los enlaces, los marcadores y los campos que apuntan a ellas encuentran su copia.
                for (int i = 0; i < pages; i++)
                {
                    uint page = QpdfNative.qpdf_get_page_n(source, (UIntPtr)i);
                    Check(q, QpdfNative.qpdf_add_page(q, source, page, 0), "copiar las páginas");
                    QpdfNative.qpdf_oh_release(source, page);
                }
                uint root = QpdfNative.qpdf_get_root(q), copied = QpdfNative.qpdf_oh_copy_foreign_object(q, source, QpdfNative.qpdf_get_root(source));
                foreach (string key in Keys(q, copied).Where(k => k is not ("/Type" or "/Pages")))
                {
                    QpdfNative.qpdf_oh_replace_key(q, root, Z(key), QpdfNative.qpdf_oh_get_key(q, copied, Z(key)));
                }
                uint trailer = QpdfNative.qpdf_get_trailer(source);
                if (QpdfNative.qpdf_oh_has_key(source, trailer, Z("/Info")) != 0)
                {
                    uint info = QpdfNative.qpdf_oh_get_key(source, trailer, Z("/Info"));
                    if (QpdfNative.qpdf_oh_is_indirect(source, info) == 0) info = QpdfNative.qpdf_make_indirect_object(source, info);
                    QpdfNative.qpdf_oh_replace_key(q, QpdfNative.qpdf_get_trailer(q), Z("/Info"), QpdfNative.qpdf_oh_copy_foreign_object(q, source, info));
                }
                foreach (IntPtr document in new[] { source, q })
                {
                    if (QpdfNative.qpdf_has_error(document) != 0) Check(document, QpdfNative.QPDF_ERRORS, "copiar el documento");
                }
                return WriteWithQpdf(q, plain.Length, "proteger la copia");
            }
            finally
            {
                if (q != IntPtr.Zero) QpdfNative.qpdf_cleanup(ref q); // primero el destino, que todavía lee del otro
                if (source != IntPtr.Zero) QpdfNative.qpdf_cleanup(ref source);
            }
        }
    }

    private static List<string> Keys(IntPtr q, uint dictionary)
    {
        var keys = new List<string>();
        QpdfNative.qpdf_oh_begin_dict_key_iter(q, dictionary);
        while (QpdfNative.qpdf_oh_dict_more_keys(q) != 0)
        {
            if (Marshal.PtrToStringUTF8(QpdfNative.qpdf_oh_dict_next_key(q)) is { } key) keys.Add(key);
        }
        return keys;
    }

    /// <summary>
    /// Antes de entregar la copia la abre PDFium, que no la escribió: con la misma contraseña, los mismos permisos, el mismo cifrado y, si el original la pedía, cerrada sin ella.
    /// </summary>
    private void RequireSameProtection(NativeBuffer pdf, int pages)
    {
        IntPtr copy = FPDF_LoadMemDocument64(pdf.Pointer, pdf.Length, _password);
        try
        {
            if (copy == IntPtr.Zero || FPDF_GetPageCount(copy) != pages || FPDF_GetDocPermissions(copy) != FPDF_GetDocPermissions(_document) ||
                FPDF_GetSecurityHandlerRevision(copy) != FPDF_GetSecurityHandlerRevision(_document)) throw new EngineException(WorkerErrorCode.UnsupportedSecurity, ProtectionLost);
        }
        finally
        {
            if (copy != IntPtr.Zero) FPDF_CloseDocument(copy);
        }
        if (!_openedWithPassword) return;
        IntPtr open = FPDF_LoadMemDocument64(pdf.Pointer, pdf.Length, (byte[]?)null);
        if (open == IntPtr.Zero) return;
        FPDF_CloseDocument(open);
        throw new EngineException(WorkerErrorCode.UnsupportedSecurity, ProtectionLost);
    }

    /// <summary>
    /// Una copia que hizo este motor, con la protección del documento abierto: byte por byte. Es la única con restricciones que se puede volver a poner en él, porque el resultado
    /// llevará exactamente las mismas.
    /// </summary>
    private bool IsOwnProtectedCopy(ReadOnlySpan<byte> pdf)
    {
        if (!KeepsProtection) return false;
        byte[] hash = SHA256.HashData(pdf);
        return _recentCopies.Append(_expected).Any(c => c is { IsCopy: true, Encrypted: true, Hash: { } made } && made.AsSpan().SequenceEqual(hash));
    }
}
