using System.Buffers;
using System.Runtime.InteropServices;

namespace ThorPdf.Worker;

/// <summary>
/// Bloque de memoria nativa con un PDF guardado (copia para deshacer o documento a enviar). Se puede enviar tal cual
/// como <see cref="Memory{T}"/> sin copiarlo al montón administrado: con PDF de cientos de MB, cada copia de más
/// acercaba el motor a su límite de memoria.
/// </summary>
internal sealed unsafe class NativeBuffer(IntPtr pointer, nuint length) : MemoryManager<byte>
{
    public IntPtr Pointer { get; private set; } = pointer;
    public nuint Length { get; private set; } = length;

    /// <summary>Lo reservado, que puede ser más que lo usado: ahí cabe lo que se agregue después sin pedir otra copia.</summary>
    public nuint Capacity { get; init; } = length;

    /// <summary>Lo agregado a continuación, dentro de lo reservado, pasa a ser parte del documento.</summary>
    public void Extend(nuint length) => Length = length >= Length && length <= Capacity ? length : throw new ArgumentOutOfRangeException(nameof(length));

    /// <summary>Lo borra antes de soltarlo: para copias sin contraseña o con lo que se va a quitar. Se puede llamar más de una vez.</summary>
    public void Wipe()
    {
        if (Pointer != IntPtr.Zero) System.Security.Cryptography.CryptographicOperations.ZeroMemory(GetSpan());
        ((IDisposable)this).Dispose();
    }

    /// <summary>Entrega el bloque (quien lo recibe pasa a ser su dueño).</summary>
    public IntPtr Take()
    {
        IntPtr p = Pointer;
        Pointer = IntPtr.Zero;
        return p;
    }

    public override Span<byte> GetSpan() =>
        Pointer == IntPtr.Zero ? throw new ObjectDisposedException(nameof(NativeBuffer)) : new Span<byte>((void*)Pointer, checked((int)Length));

    public override MemoryHandle Pin(int elementIndex = 0) => new((byte*)Pointer + elementIndex);

    public override void Unpin()
    {
    }

    protected override void Dispose(bool disposing)
    {
        if (Pointer != IntPtr.Zero) Marshal.FreeHGlobal(Pointer);
        Pointer = IntPtr.Zero;
    }
}
