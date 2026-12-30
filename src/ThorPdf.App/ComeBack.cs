using System.Runtime.InteropServices;
using System.Text;
using ThorPdf.App.Drafts;

namespace ThorPdf.App;

/// <summary>
/// Que Windows vuelva a abrir THOR si se cae o deja de responder, o si una actualización lo cerró. Solo si hay algo que devolver: las pestañas o los borradores, que se eligen en Preferencias. Windows exige que el
/// programa haya durado 60 segundos, así que uno que se cae al empezar no vuelve una y otra vez. Al reiniciar el equipo no se abre solo.
/// </summary>
internal static class ComeBack
{
    /// <summary>Lo único que Windows guarda: sin nombres de archivo ni nada del usuario.</summary>
    internal const string Argument = "--volver";
    private const uint NotAfterReboot = 8;

    /// <summary>Es el programa de verdad, y no una prueba ni la medición de memoria.</summary>
    internal static bool Allowed { get; set; }

    /// <summary>Pone al día lo pedido a Windows, según lo elegido.</summary>
    public static void Apply()
    {
        if (!Allowed) return;
        // Si Windows no lo acepta, THOR se abre a mano como siempre: no hay nada que avisar.
        if (MainWindow.KeepsSession || DraftStore.Enabled) _ = RegisterApplicationRestart(Argument, NotAfterReboot);
        else _ = UnregisterApplicationRestart();
    }

    /// <summary>Lo que Windows tiene anotado, o null si nada.</summary>
    internal static (string Argument, uint Flags)? Registered()
    {
        var text = new StringBuilder(1024);
        uint size = (uint)text.Capacity;
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        return GetApplicationRestartSettings(me.Handle, text, ref size, out uint flags) == 0 ? (text.ToString(), flags) : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegisterApplicationRestart(string commandLine, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int UnregisterApplicationRestart();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationRestartSettings(IntPtr process, StringBuilder commandLine, ref uint size, out uint flags);
}
