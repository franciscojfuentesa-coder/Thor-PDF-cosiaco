using ThorPdf.Core.Ipc;
using static ThorPdf.Worker.PdfiumNative;

namespace ThorPdf.Worker;

/// <summary>
/// Lo que el autor de un PDF protegido permite hacer (ISO 32000-2, tabla 22). Se comprueba aquí y no solo en la ventana: así ningún botón, atajo ni función nueva se
/// lo salta por olvido. Con la contraseña de permisos, PDFium los concede todos.
/// </summary>
internal sealed partial class PdfEngine
{
    private const uint PrintBit = 1 << 2, ModifyBit = 1 << 3, CopyBit = 1 << 4, AnnotateBit = 1 << 5, FillBit = 1 << 8, AssembleBit = 1 << 10, SharpBit = 1 << 11;

    /// <summary>Imprimir, modificar, copiar, comentar, rellenar, accesibilidad, reorganizar e imprimir en alta calidad.</summary>
    private const uint AllPermissionBits = 0x0F3C;

    /// <param name="any">Basta con uno de estos.</param>
    /// <param name="early">Los que valen en la primera versión del cifrado, que solo tenía cuatro: en ella los demás vienen encendidos sin significar nada.</param>
    private static bool Allows(IntPtr document, uint any, uint early)
    {
        int revision = FPDF_GetSecurityHandlerRevision(document);
        return revision == -1 || (FPDF_GetDocPermissions(document) & (revision < 3 ? early : any)) != 0;
    }

    /// <summary>Girar, insertar o quitar páginas. Desde la segunda versión del cifrado tiene su propio permiso: poder modificar el contenido no lo incluye.</summary>
    private static bool AssemblyAllowed(IntPtr document) => Allows(document, AssembleBit, ModifyBit);

    private static bool ModifyAllowed(IntPtr document) => Allows(document, ModifyBit, ModifyBit);

    private static bool CopyAllowed(IntPtr document) => Allows(document, CopyBit, CopyBit);

    private static bool AnnotationsAllowed(IntPtr document) => Allows(document, AnnotateBit, AnnotateBit);

    /// <summary>Quien puede comentar puede rellenar.</summary>
    private static bool FormsAllowed(IntPtr document) => Allows(document, AnnotateBit | FillBit, AnnotateBit);

    private static (bool Print, bool Sharp) PrintAllowed(IntPtr document)
    {
        bool print = Allows(document, PrintBit, PrintBit);
        return (print, print && Allows(document, SharpBit, PrintBit)); // la primera versión no distinguía la calidad
    }

    /// <summary>Sin cifrar, o cifrado y con todo permitido.</summary>
    private static bool HasAllPermissions(IntPtr document) =>
        FPDF_GetSecurityHandlerRevision(document) == -1 || (FPDF_GetDocPermissions(document) & AllPermissionBits) == AllPermissionBits;

    private static void RequireAssemblyAllowed(IntPtr document)
    {
        if (!AssemblyAllowed(document)) throw NotAllowed("El autor de este PDF no permite girar ni reorganizar sus páginas.");
    }

    /// <summary>Extraer, reordenar o combinar. La copia conserva la protección (<see cref="WithSameProtection"/>), así que basta con su permiso.</summary>
    private void RequireAssemblyAllowed()
    {
        if (!_ownerUnlocked) RequireAssemblyAllowed(_document);
    }

    /// <summary>
    /// Las páginas de otro PDF pasan a uno que tiene su propia protección, o ninguna: un archivo admite una sola. Las restricciones del otro se perderían, y por eso aquí sí hace
    /// falta poder todo.
    /// </summary>
    private static void RequireSourceAllowed(IntPtr document)
    {
        if (!HasAllPermissions(document))
        {
            throw NotAllowed("El documento nuevo no tendría las restricciones que puso el autor de ese archivo: para usar sus páginas se necesita su contraseña de permisos.");
        }
    }

    /// <param name="reading">El texto es solo para mostrarlo (la traducción en pantalla): leer y entender el documento está permitido siempre.</param>
    private void RequireCopyAllowed(bool reading = false)
    {
        if (!reading && !CopyAllowed(_document)) throw NotAllowed("El autor de este PDF no permite copiar su contenido.");
    }

    private void RequireModifyAllowed()
    {
        if (!_ownerUnlocked && !ModifyAllowed(_document)) throw NotAllowed("El autor de este PDF no permite modificarlo.");
    }

    private void RequireAnnotationsAllowed()
    {
        if (!AnnotationsAllowed(_document)) throw NotAllowed("El autor de este PDF no permite añadir comentarios.");
    }

    private void RequireFormsAllowed()
    {
        if (!FormsAllowed(_document)) throw NotAllowed("El autor de este PDF no permite rellenar el formulario.");
    }

    private static EngineException NotAllowed(string why) => new(WorkerErrorCode.AssemblyNotAllowed, why);
}
