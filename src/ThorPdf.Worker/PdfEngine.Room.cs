using System.Runtime.InteropServices;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;

namespace ThorPdf.Worker;

/// <summary>
/// Mirar si cabe antes de empezar. PDFium se cierra de golpe cuando le falta memoria, sin dar tiempo a avisar, y una operación a medias hace perder minutos. Con esto el motor
/// contesta que no le alcanza cuando todavía no ha hecho nada: sigue abierto, con el documento y sus cambios, y la ventana puede pasarlos a un motor nuevo y repetir el pedido.
/// </summary>
internal sealed partial class PdfEngine
{
    internal const string NoRoom = "Este documento es muy grande y el motor ya no tiene memoria para esta operación. No se empezó y no cambió nada: guarde los cambios, ciérrelo, ábralo de nuevo y vuelva a intentarlo.";

    /// <summary>Lo que siempre hace falta además del documento.</summary>
    private const long SmallNeeds = 16L << 20;

    /// <summary>El máximo del motor. Solo las pruebas lo cambian.</summary>
    internal long MemoryLimit { get; set; } = Limits.WorkerMemoryLimitBytes;

    /// <summary>Lo que el motor tiene comprometido, que es lo que cuenta para su máximo. Solo las pruebas lo cambian.</summary>
    internal Func<long> Committed { get; set; } = ReadCommitted;

    /// <summary>
    /// Toda operación que entrega un PDF tiene a la vez el documento y, al menos, una copia entera: medido con 420 MB, entre 1,1 y 1,3 veces su tamaño por encima de lo que ya había.
    /// </summary>
    /// <param name="part">Qué parte del documento se escribe (al dividir, solo unas páginas).</param>
    private void RequireRoom(double part = 1)
    {
        if (HasRoom(part)) return;
        MemoryReleaser.ReleaseNow(); // copias temporales que ya no se usan
        if (!HasRoom(part)) throw new EngineException(WorkerErrorCode.OutOfMemory, NoRoom);
    }

    private bool HasRoom(double part) => Committed() + (long)(_bufferLength * 1.25 * Math.Clamp(part, 0, 1)) + SmallNeeds <= MemoryLimit;

    private static long ReadCommitted()
    {
        if (!OperatingSystem.IsWindows()) return 0; // el máximo lo pone Windows
        var counters = new ProcessMemoryCounters { Size = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
        return K32GetProcessMemoryInfo(-1, ref counters, counters.Size) ? (long)counters.PrivateUsage : 0; // -1: este mismo proceso
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint Size, PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool, Pagefile, PeakPagefile, PrivateUsage;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetProcessMemoryInfo(nint process, ref ProcessMemoryCounters counters, uint size);
}
