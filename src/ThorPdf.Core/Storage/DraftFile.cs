using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ThorPdf.Core.Storage;

/// <summary>Protege la clave de un borrador. En THOR, con la cuenta de Windows (DPAPI): otra persona, u otro equipo, no puede leerlo.</summary>
public interface IDraftKey
{
    byte[] Protect(byte[] key);

    /// <summary>Lanza <see cref="CryptographicException"/> si no es de esta cuenta.</summary>
    byte[] Unprotect(byte[] data);
}

/// <summary>De qué documento es y de cuándo. El archivo se reconoce por su contenido: con otro, los cambios caerían en cualquier parte.</summary>
public sealed record DraftInfo(string Path, long Length, byte[] Sha256, DateTime Started);

/// <summary>Un cambio, tal como se le pidió al motor.</summary>
public readonly record struct DraftStep(int Type, ReadOnlyMemory<byte> Data);

/// <param name="Base">El documento sobre el que van los cambios, si ya no era el archivo: lo escribe y lo entiende quien lo guardó. Null si es el archivo.</param>
/// <param name="Cut">El final no se alcanzó a escribir: se recupera lo anterior.</param>
public sealed record DraftContent(DraftInfo Info, byte[]? Base, IReadOnlyList<DraftStep> Steps, bool Cut);

/// <summary>El borrador está dañado, fue cambiado, es de otra versión o de otra cuenta. No se usa nada de él.</summary>
public sealed class DraftRejectedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Los cambios sin guardar de un documento, en el disco y cifrados. Va una lista de partes, cada una cifrada y firmada por separado (AES-256-GCM) con una clave propia del archivo, que a su vez
/// protege <see cref="IDraftKey"/>. Un cambio nuevo se agrega al final sin reescribir lo anterior; si el equipo se apaga a mitad de una parte, esa se descarta y las demás sirven.
/// </summary>
public sealed class DraftFile : IDisposable
{
    /// <summary>El número cambia si cambia el formato: un borrador de otra versión se rechaza, no se adivina.</summary>
    private static ReadOnlySpan<byte> Magic => "THORB\0\0\u0001"u8;

    private const int NonceSize = 12, TagSize = 16, Overhead = 4 + NonceSize + TagSize, MaxKeyBlob = 4096;

    /// <summary>Lo que puede ocupar un borrador en el disco.</summary>
    public const long MaxBytes = 300L << 20;

    private enum Part : byte
    {
        Info = 1,
        Base = 2,
        Step = 3,
    }

    private readonly FileStream _file;
    private readonly byte[] _key;
    private long _parts;

    private DraftFile(FileStream file, byte[] key, long parts) => (_file, _key, _parts) = (file, key, parts);

    public string Path => _file.Name;
    public long Length => _file.Length;

    /// <summary>Crea uno nuevo. Mientras siga abierto nadie más lo puede abrir: así se sabe cuáles son de un THOR que sigue en marcha.</summary>
    public static DraftFile Create(string path, DraftInfo info, byte[]? @base, IDraftKey protector)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(protector);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        DraftFile? draft = null;
        try
        {
            byte[] blob = protector.Protect(key);
            if (blob.Length > MaxKeyBlob) throw new CryptographicException("Clave protegida demasiado grande.");
            Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(size, blob.Length);
            file.Write(Magic);
            file.Write(size);
            file.Write(blob);
            draft = new DraftFile(file, key, 0);
            draft.Write(Part.Info, Encode(info));
            if (@base is not null) draft.Write(Part.Base, @base);
            draft.Flush();
            return draft;
        }
        catch
        {
            if (draft is null) file.Dispose(); else draft.Dispose();
            LocalFile.Delete(path);
            throw;
        }
    }

    /// <summary>Agrega un cambio. Queda seguro después de <see cref="Flush"/>.</summary>
    public void Append(DraftStep step)
    {
        byte[] data = new byte[4 + step.Data.Length];
        BinaryPrimitives.WriteInt32LittleEndian(data, step.Type);
        step.Data.CopyTo(data.AsMemory(4));
        Write(Part.Step, data);
    }

    /// <summary>Hasta el disco, no solo hasta la memoria de Windows: es lo que sobrevive a un corte de luz.</summary>
    public void Flush() => _file.Flush(flushToDisk: true);

    private void Write(Part part, byte[] content)
    {
        if (_file.Length + content.Length + Overhead + 1 > MaxBytes) throw new IOException("El borrador ocuparía demasiado.");
        byte[] plain = new byte[content.Length + 1];
        plain[0] = (byte)part;
        content.CopyTo(plain, 1);
        byte[] whole = new byte[Overhead + plain.Length];
        BinaryPrimitives.WriteInt32LittleEndian(whole, plain.Length);
        RandomNumberGenerator.Fill(whole.AsSpan(4, NonceSize));
        using (var aes = new AesGcm(_key, TagSize))
        {
            aes.Encrypt(whole.AsSpan(4, NonceSize), plain, whole.AsSpan(Overhead), whole.AsSpan(4 + NonceSize, TagSize), Place(_parts));
        }
        CryptographicOperations.ZeroMemory(plain);
        long at = _file.Length;
        try
        {
            _file.Position = at;
            _file.Write(whole);
        }
        catch
        {
            // Disco lleno: que no quede media parte, porque la que siga se escribiría después de ella.
            try { _file.SetLength(at); }
            catch (IOException) { }
            throw;
        }
        _parts++;
    }

    /// <summary>El lugar de cada parte va firmado con ella: no se pueden cambiar de orden, repetir ni quitar del medio.</summary>
    private static byte[] Place(long index)
    {
        byte[] place = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(place, index);
        return place;
    }

    /// <summary>Lo lee entero, y queda abierto para seguir agregando.</summary>
    /// <exception cref="DraftRejectedException">No se puede confiar en él.</exception>
    /// <exception cref="IOException">Lo está usando otro THOR, o el disco falló.</exception>
    public static DraftFile Open(string path, IDraftKey protector, out DraftContent content)
    {
        ArgumentNullException.ThrowIfNull(protector);
        var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        try
        {
            if (file.Length > MaxBytes) throw new DraftRejectedException("Demasiado grande.");
            byte[] head = new byte[Magic.Length + 4];
            if (file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length || !head.AsSpan(0, Magic.Length).SequenceEqual(Magic)) throw new DraftRejectedException("No es un borrador de esta versión.");
            int size = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(Magic.Length));
            if (size is <= 0 or > MaxKeyBlob || size > file.Length - file.Position) throw new DraftRejectedException("Está dañado.");
            byte[] blob = new byte[size];
            file.ReadExactly(blob);
            byte[] key;
            try { key = protector.Unprotect(blob); }
            catch (CryptographicException ex) { throw new DraftRejectedException("Es de otra cuenta, o está dañado.", ex); }
            if (key.Length != 32) throw new DraftRejectedException("Está dañado.");

            DraftInfo? info = null;
            byte[]? @base = null;
            var steps = new List<DraftStep>();
            long parts = 0, good = file.Position;
            using (var aes = new AesGcm(key, TagSize))
            {
                while (Next(file, aes, parts) is { } part)
                {
                    var data = part.AsMemory(1);
                    switch ((Part)part[0])
                    {
                        case Part.Info when parts == 0: info = Decode(data.Span); break;
                        case Part.Base when parts == 1: @base = data.ToArray(); break;
                        case Part.Step when parts >= 1 && data.Length >= 4: steps.Add(new DraftStep(BinaryPrimitives.ReadInt32LittleEndian(data.Span), data[4..])); break;
                        default: throw new DraftRejectedException("Está dañado.");
                    }
                    parts++;
                    good = file.Position;
                }
            }
            if (info is null) throw new DraftRejectedException("Está dañado.");
            bool cut = good < file.Length;
            if (cut) file.SetLength(good);
            content = new DraftContent(info, @base, steps, cut);
            return new DraftFile(file, key, parts);
        }
        catch (Exception ex)
        {
            file.Dispose();
            if (ex is EndOfStreamException) throw new DraftRejectedException("Está dañado.", ex);
            throw;
        }
    }

    /// <returns>Null al llegar al final, o a una última parte que quedó a medio escribir.</returns>
    private static byte[]? Next(FileStream file, AesGcm aes, long index)
    {
        long left = file.Length - file.Position;
        if (left < Overhead) return null;
        byte[] head = new byte[Overhead];
        file.ReadExactly(head);
        int size = BinaryPrimitives.ReadInt32LittleEndian(head);
        left -= Overhead;
        if (size > left) return null;
        if (size <= 0) return left <= 0 || Zeros(file) ? null : throw new DraftRejectedException("Está dañado.");
        byte[] secret = new byte[size], plain = new byte[size];
        file.ReadExactly(secret);
        try
        {
            aes.Decrypt(head.AsSpan(4, NonceSize), secret, head.AsSpan(4 + NonceSize, TagSize), plain, Place(index));
            return plain;
        }
        catch (CryptographicException ex)
        {
            // La última puede haber quedado a medias en un corte de luz, con su largo ya escrito. Una del medio no: alguien la cambió, o el disco falla.
            if (index > 0 && Zeros(file)) return null;
            throw new DraftRejectedException("Está dañado.", ex);
        }
    }

    /// <summary>Tras un corte de luz, NTFS puede dejar en cero el final que no alcanzó a escribir.</summary>
    private static bool Zeros(FileStream file)
    {
        byte[] buffer = new byte[1 << 16];
        for (int read; (read = file.Read(buffer)) > 0;)
        {
            if (buffer.AsSpan(0, read).ContainsAnyExcept((byte)0)) return false;
        }
        return true;
    }

    private static byte[] Encode(DraftInfo info)
    {
        using var memory = new MemoryStream();
        using (var w = new BinaryWriter(memory, Encoding.UTF8))
        {
            w.Write(info.Path);
            w.Write(info.Length);
            w.Write((byte)info.Sha256.Length);
            w.Write(info.Sha256);
            w.Write(info.Started.ToUniversalTime().Ticks);
        }
        return memory.ToArray();
    }

    private static DraftInfo Decode(ReadOnlySpan<byte> data)
    {
        try
        {
            using var r = new BinaryReader(new MemoryStream(data.ToArray()), Encoding.UTF8);
            string path = r.ReadString();
            long length = r.ReadInt64();
            byte[] hash = r.ReadBytes(r.ReadByte());
            var started = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
            if (path.Length is 0 or > 32_767 || length <= 0 || hash.Length != 32) throw new DraftRejectedException("Está dañado.");
            return new DraftInfo(path, length, hash, started);
        }
        catch (Exception ex) when (ex is EndOfStreamException or ArgumentException or FormatException)
        {
            throw new DraftRejectedException("Está dañado.", ex);
        }
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_key);
        _file.Dispose();
    }
}
