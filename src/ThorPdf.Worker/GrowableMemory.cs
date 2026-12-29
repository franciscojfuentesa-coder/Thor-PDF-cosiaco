using System.Runtime.InteropServices;

namespace ThorPdf.Worker;

/// <summary>
/// La memoria del documento abierto, con sitio a continuación para agregarle los cambios sin copiarlo. Ese sitio es solo un tramo de direcciones: en Windows no ocupa memoria ni
/// cuenta para el máximo del motor hasta que se usa, y se devuelve al terminar.
/// </summary>
internal sealed unsafe class GrowableMemory
{
    private const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_DECOMMIT = 0x4000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x04;
    private const long Step = 4L * 1024 * 1024, Page = 4096;

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern void* VirtualAlloc(void* address, nuint size, uint type, uint protect);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern int VirtualFree(void* address, nuint size, uint type);

    private long _usable, _touched;

    public IntPtr Pointer { get; private set; }

    /// <summary>Lo que mide el documento.</summary>
    public long Document { get; }

    /// <summary>Hasta dónde puede crecer, contado desde el principio del documento.</summary>
    public long Capacity { get; }

    public GrowableMemory(long document, long capacity)
    {
        Capacity = Math.Max(document, capacity);
        Document = _touched = document;
        if (OperatingSystem.IsWindows())
        {
            Pointer = (IntPtr)VirtualAlloc(null, (nuint)Capacity, MEM_RESERVE, PAGE_READWRITE);
            if (Pointer == IntPtr.Zero) throw new OutOfMemoryException();
            if (Ensure(document)) return;
            Free();
            throw new OutOfMemoryException();
        }
        Pointer = Marshal.AllocHGlobal((nint)Capacity); // fuera de Windows, lo que no se toca no ocupa
        _usable = Capacity;
    }

    /// <summary>Deja listo para escribir hasta ahí. Falso si no cabe o no hay memoria; lo que ya había sigue igual.</summary>
    public bool Ensure(long total)
    {
        if (total > Capacity) return false;
        if (total > _usable)
        {
            long wanted = Math.Min(Capacity, _usable == 0 ? total : Math.Max(total, _usable + Step));
            if (VirtualAlloc((byte*)Pointer + _usable, (nuint)(wanted - _usable), MEM_COMMIT, PAGE_READWRITE) == null) return false; // lo que ya estaba no cambia
            _usable = wanted;
        }
        _touched = Math.Max(_touched, total);
        return true;
    }

    /// <summary>Borra lo agregado y lo devuelve; el documento no se toca.</summary>
    public void Forget()
    {
        if (Pointer == IntPtr.Zero) return;
        Shrink(Document);
    }

    /// <summary>Devuelve lo que sobró después de esa posición, borrado.</summary>
    public void Shrink(long total)
    {
        if (total < Document || total >= _touched) return;
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(new Span<byte>((byte*)Pointer + total, checked((int)(_touched - total))));
        _touched = total;
        GiveBack();
    }

    private void GiveBack()
    {
        if (!OperatingSystem.IsWindows()) return;
        long kept = (_touched + Page - 1) / Page * Page;
        if (_usable > kept && VirtualFree((byte*)Pointer + kept, (nuint)(_usable - kept), MEM_DECOMMIT) != 0) _usable = kept;
    }

    public void Free()
    {
        if (Pointer == IntPtr.Zero) return;
        if (OperatingSystem.IsWindows()) VirtualFree((void*)Pointer, 0, MEM_RELEASE);
        else Marshal.FreeHGlobal(Pointer);
        Pointer = IntPtr.Zero;
    }
}
