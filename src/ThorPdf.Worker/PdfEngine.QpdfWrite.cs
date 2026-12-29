using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;

namespace ThorPdf.Worker;

/// <summary>
/// Escribir con qpdf directamente en la memoria que se va a enviar. Con su salida normal juntaba el archivo entero en un búfer propio que se duplica al crecer: un PDF de
/// 300 MB necesitaba más de los 2 GiB del motor, y proteger, limpiar u ocultar terminaban en «std::bad_alloc».
/// </summary>
internal sealed partial class PdfEngine
{
    private const string NoMemory = "No hay memoria suficiente para generar el documento.";

    private static readonly StringBuilder s_qpdfError = new();

    /// <param name="q">El documento, ya leído y con sus cambios.</param>
    /// <param name="source">Tamaño de lo que se leyó, para pedir el espacio de una vez.</param>
    /// <param name="protect">Contraseñas y permisos, o nulo para escribirlo sin cifrar.</param>
    private static unsafe NativeBuffer WriteWithQpdf(IntPtr q, nuint source, string step, ProtectRequest? protect = null)
    {
        byte[] options = QpdfOptions(protect);
        IntPtr job = IntPtr.Zero, logger = IntPtr.Zero;
        s_qpdfError.Clear();
        StartNative(RoomFor(source), Limits.MaxDocumentBytes);
        try
        {
            job = QpdfNative.qpdfjob_init();
            logger = QpdfNative.qpdflogger_create();
            // Antes que las opciones: si no hubiera destino, qpdf elegiría la salida estándar.
            QpdfNative.qpdflogger_set_info(logger, QpdfNative.LogDiscard, null, null);
            QpdfNative.qpdflogger_set_warn(logger, QpdfNative.LogDiscard, null, null);
            QpdfNative.qpdflogger_set_error(logger, QpdfNative.LogCustom, &QpdfErrorBlock, null);
            QpdfNative.qpdflogger_set_save(logger, QpdfNative.LogCustom, &QpdfWriteBlock, null, 0);
            QpdfNative.qpdfjob_set_logger(job, logger);
            int code = QpdfNative.qpdfjob_initialize_from_json(job, options);
            if (code == 0) code = QpdfNative.qpdfjob_write_qpdf(job, q);
            if (s_saveOverflow) throw new EngineException(WorkerErrorCode.OutOfMemory, "El documento resultante supera el tamaño máximo admitido.");
            if (s_nativeFailed) throw new EngineException(WorkerErrorCode.OutOfMemory, NoMemory);
            if (code == QpdfNative.ExitError) throw QpdfProblem(step, s_qpdfError.ToString());
            if (s_nativeLength == 0) throw new EngineException(WorkerErrorCode.OutOfMemory, "Resultado de tamaño inválido.");
            var result = new NativeBuffer(s_nativeTarget, (nuint)s_nativeLength);
            s_nativeTarget = IntPtr.Zero;
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(options);
            if (job != IntPtr.Zero) QpdfNative.qpdfjob_cleanup(ref job);
            if (logger != IntPtr.Zero) QpdfNative.qpdflogger_cleanup(ref logger);
            if (s_nativeTarget != IntPtr.Zero) Marshal.FreeHGlobal(s_nativeTarget);
            s_nativeTarget = IntPtr.Zero;
        }
    }

    /// <summary>Opciones de qpdf en JSON, terminadas en cero. Llevan las contraseñas: quien las pide las borra.</summary>
    private static byte[] QpdfOptions(ProtectRequest? protect)
    {
        // Tamaño fijo y de sobra (cada letra ocupa 6 bytes como máximo): si creciera, quedarían copias de las contraseñas sin borrar.
        var room = new byte[4096 + 6 * ((protect?.OpenPassword.Length ?? 0) + (protect?.PermissionsPassword.Length ?? 0))];
        using var stream = new MemoryStream(room);
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("inputFile", "?"); // se exige un nombre, pero el documento ya está leído: este no puede existir en Windows
            json.WriteString("outputFile", "-");
            if (protect is not null)
            {
                static string Yes(bool allowed) => allowed ? "y" : "n";
                json.WriteStartObject("encrypt");
                json.WriteString("userPassword", protect.OpenPassword);
                json.WriteString("ownerPassword", protect.PermissionsPassword);
                json.WriteStartObject("256bit");
                json.WriteString("accessibility", "y");
                json.WriteString("extract", Yes(protect.AllowCopy));
                json.WriteString("assemble", Yes(protect.AllowAssemble));
                json.WriteString("annotate", Yes(protect.AllowAnnotate));
                json.WriteString("form", Yes(protect.AllowAnnotate || protect.AllowFillForms));
                json.WriteString("modifyOther", Yes(protect.AllowModify));
                json.WriteString("print", protect.AllowPrint ? "full" : "none");
                json.WriteEndObject();
                json.WriteEndObject();
            }
            json.WriteEndObject();
        }
        return room;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int QpdfWriteBlock(byte* data, nuint size, void* unused) => AppendNative(data, (long)size) ? 0 : 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int QpdfErrorBlock(byte* data, nuint size, void* unused)
    {
        if (s_qpdfError.Length < 300) s_qpdfError.Append(Encoding.UTF8.GetString(data, (int)Math.Min(size, 300)));
        return 0;
    }

    private static EngineException QpdfProblem(string step, string detail)
    {
        // Sin el nombre interno del error, que no le dice nada a quien lo lee.
        if (detail.Contains("bad_alloc", StringComparison.Ordinal)) return new EngineException(WorkerErrorCode.OutOfMemory, NoMemory);
        if (detail.Length > 300) detail = detail[..300];
        return new EngineException(WorkerErrorCode.Unknown, $"qpdf no pudo {step}. {detail}".Trim());
    }
}
