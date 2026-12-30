using System.Runtime.InteropServices;

namespace ThorPdf.Worker;

/// <summary>
/// API en C de qpdf (qpdf-c.h), cargada dentro del motor aislado: lee y escribe en memoria, sin archivos.
/// El nombre de la DLL cambia con la versión (p. ej. libqpdf30.dll), así que se busca junto al motor.
/// </summary>
internal static class QpdfNative
{
    private const string Lib = "qpdf";

    public const int QPDF_ERRORS = 1 << 1;

    static QpdfNative()
    {
        NativeModules.Register(Lib, Load);
    }

    /// <summary>Fuerza el constructor estático (registro del resolvedor) antes de la primera llamada.</summary>
    public static bool IsAvailable => FindLibrary() is not null;

    /// <summary>Carpeta propia de qpdf (sus bibliotecas MinGW no deben mezclarse con las de Tesseract).</summary>
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "qpdf");

    internal static string? FindLibrary()
    {
        if (!Directory.Exists(Folder)) return null;
        return Directory.EnumerateFiles(Folder, "*qpdf*.dll")
            .Where(f => !Path.GetFileName(f).Contains("test", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Length)
            .FirstOrDefault();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr LoadLibraryExW(string fileName, IntPtr reserved, uint flags);

    private const uint LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR = 0x100;
    private const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x800;

    private static IntPtr Load()
    {
        // Dependencias solo desde la carpeta de qpdf y System32, igual que Tesseract.
        string? file = FindLibrary();
        return file is null ? IntPtr.Zero : LoadLibraryExW(file, IntPtr.Zero, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr qpdf_init();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdf_cleanup(ref IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdf_silence_errors(IntPtr qpdf);

    /// <summary>qpdf lee esa memoria sin copiarla, así que debe seguir viva hasta <see cref="qpdf_cleanup"/>.</summary>
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_read_memory(IntPtr qpdf, byte[] description, IntPtr buffer, ulong size, byte[]? password);

    // Escribir entregando cada parte apenas sale (qpdfjob-c.h y qpdflogger-c.h). qpdf_write arma antes el archivo entero en su memoria, y al crecer lo duplica:
    // con PDF de cientos de MB superaba el máximo del motor (std::bad_alloc).
    public const int LogDiscard = 3;
    public const int LogCustom = 4;
    public const int ExitError = 2;

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr qpdfjob_init();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdfjob_cleanup(ref IntPtr job);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdfjob_set_logger(IntPtr job, IntPtr logger);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdfjob_initialize_from_json(IntPtr job, byte[] json);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdfjob_write_qpdf(IntPtr job, IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr qpdflogger_create();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdflogger_cleanup(ref IntPtr logger);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern unsafe void qpdflogger_set_info(IntPtr logger, int destination, delegate* unmanaged[Cdecl]<byte*, nuint, void*, int> write, void* data);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern unsafe void qpdflogger_set_warn(IntPtr logger, int destination, delegate* unmanaged[Cdecl]<byte*, nuint, void*, int> write, void* data);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern unsafe void qpdflogger_set_error(IntPtr logger, int destination, delegate* unmanaged[Cdecl]<byte*, nuint, void*, int> write, void* data);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern unsafe void qpdflogger_set_save(IntPtr logger, int destination, delegate* unmanaged[Cdecl]<byte*, nuint, void*, int> write, void* data, int onlyIfNotSet);

    // Manejo de objetos (qpdf_oh): se usa para quitar claves del catálogo y de las páginas.
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_get_root(IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_has_key(IntPtr qpdf, uint oh, byte[] key);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdf_oh_remove_key(IntPtr qpdf, uint oh, byte[] key);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_get_num_pages(IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_get_page_n(IntPtr qpdf, UIntPtr index);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdf_oh_release_all(IntPtr qpdf);

    // Recorrer todos los objetos del archivo, uno por uno.
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdf_oh_release(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_get_object_by_id(IntPtr qpdf, int objectNumber, int generation);

    /// <summary>El objeto escrito como en el PDF, con sus nombres sin códigos (no se copia: válido hasta la próxima llamada a qpdf).</summary>
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr qpdf_oh_unparse_resolved(IntPtr qpdf, uint oh);

    /// <summary>Lo mismo, pero si es otro objeto da solo su referencia («12 0 R»).</summary>
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr qpdf_oh_unparse(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_get_object_id(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_get_generation(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_is_indirect(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_is_stream(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_get_int_value_as_int(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_get_trailer(IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_get_key(IntPtr qpdf, uint oh, byte[] key);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdf_oh_replace_key(IntPtr qpdf, uint oh, byte[] key, uint item);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_is_array(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_is_dictionary(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_get_array_n_items(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_get_array_item(IntPtr qpdf, uint oh, int n);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_is_name_and_equals(IntPtr qpdf, uint oh, byte[] name);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_new_array(IntPtr qpdf);

    // Objetos nuevos (crear campos de formulario).
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_new_dictionary(IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_new_integer(IntPtr qpdf, long value);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_new_real_from_double(IntPtr qpdf, double value, int decimalPlaces);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_new_unicode_string(IntPtr qpdf, byte[] utf8);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_new_null(IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_new_stream(IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdf_oh_replace_stream_data(IntPtr qpdf, uint stream, byte[] buffer, UIntPtr length, uint filter, uint decodeParms);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_new_string(IntPtr qpdf, byte[] text);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdf_oh_set_array_item(IntPtr qpdf, uint oh, int at, uint item);

    /// <summary>Los datos de un flujo; con nivel 0, tal como están guardados. Se sueltan con <see cref="qpdf_oh_free_buffer"/>.</summary>
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern unsafe int qpdf_oh_get_stream_data(IntPtr qpdf, uint stream, int decodeLevel, int* filtered, ref IntPtr buffer, out UIntPtr length);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdf_oh_free_buffer(ref IntPtr buffer);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_get_dict(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_make_indirect_object(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_has_error(IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_new_name(IntPtr qpdf, byte[] name);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_new_bool(IntPtr qpdf, int value);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_is_string(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_is_name(IntPtr qpdf, uint oh);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_is_null(IntPtr qpdf, uint oh);

    /// <summary>Bytes de una cadena PDF (no se copian: válidos hasta la próxima llamada a qpdf).</summary>
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr qpdf_oh_get_binary_string_value(IntPtr qpdf, uint oh, out UIntPtr length);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdf_oh_begin_dict_key_iter(IntPtr qpdf, uint dict);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_oh_dict_more_keys(IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr qpdf_oh_dict_next_key(IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_more_warnings(IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr qpdf_next_warning(IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void qpdf_oh_append_item(IntPtr qpdf, uint oh, uint item);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr qpdf_get_error(IntPtr qpdf);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr qpdf_get_error_full_text(IntPtr qpdf, IntPtr error);

    /// <summary>Copia una página de otro documento, que debe seguir abierto hasta escribir este.</summary>
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_add_page(IntPtr qpdf, IntPtr other, uint page, int first);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern uint qpdf_oh_copy_foreign_object(IntPtr qpdf, IntPtr other, uint foreign);

    /// <summary>Lo que las páginas heredan (recursos, tamaño, giro) pasa a estar en cada una.</summary>
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int qpdf_push_inherited_attributes_to_page(IntPtr qpdf);
}
