using System.Security.Cryptography;
using System.Text;
using ThorPdf.Core.Storage;
using Xunit;

namespace ThorPdf.Core.Tests;

/// <summary>Los borradores: qué se recupera después de un corte, qué se rechaza y cuándo se borran.</summary>
public sealed class DraftFileTests : IDisposable
{
    /// <summary>Hace de cuenta de Windows: lo que protege una no lo abre otra.</summary>
    private sealed class Account(byte who) : IDraftKey
    {
        public byte[] Protect(byte[] key) => [who, .. key.Select(b => (byte)(b ^ 0x5A)), .. SHA256.HashData(key)];

        public byte[] Unprotect(byte[] data)
        {
            if (data.Length < 33 || data[0] != who) throw new CryptographicException("Otra cuenta.");
            byte[] key = [.. data[1..^32].Select(b => (byte)(b ^ 0x5A))];
            return SHA256.HashData(key).AsSpan().SequenceEqual(data.AsSpan(data.Length - 32)) ? key : throw new CryptographicException("Dañada.");
        }
    }

    private static readonly Account Me = new(1);
    private static readonly DraftInfo Info = new(@"C:\Ficticio\Contrato ñandú.pdf", 1234, SHA256.HashData("el archivo"u8), new DateTime(2026, 12, 30, 1, 2, 3, DateTimeKind.Utc));
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"thor-borradores-{Guid.NewGuid():N}")).FullName;
    private readonly DraftFolder _folder;

    public DraftFileTests() => _folder = new DraftFolder(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static DraftStep Step(int i) => DraftStep.Of(40 + i, Encoding.UTF8.GetBytes($"cambio secreto {i} " + new string('x', i * 100)));

    private string Written(int steps, byte[]? @base = null)
    {
        string path = _folder.NewPath();
        using var draft = DraftFile.Create(path, Info, @base, Me);
        for (int i = 0; i < steps; i++) draft.Append(Step(i));
        draft.Flush();
        return path;
    }

    private static DraftContent Read(string path)
    {
        using var draft = DraftFile.Open(path, Me, out var content);
        return content;
    }

    private static void AssertSteps(int count, DraftContent content)
    {
        Assert.Equal(count, content.Steps.Count);
        for (int i = 0; i < count; i++) Assert.Equal((Step(i).Type, Convert.ToHexString(Step(i).Data.Span)), (content.Steps[i].Type, Convert.ToHexString(content.Steps[i].Data.Span)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatWasWritten_ComesBack_AndCanGoOn(bool withBase)
    {
        byte[]? @base = withBase ? RandomNumberGenerator.GetBytes(50_000) : null;
        string path = Written(3, @base);
        using (var draft = DraftFile.Open(path, Me, out var content))
        {
            Assert.Equal((Info.Path, Info.Length, Info.Started, false), (content.Info.Path, content.Info.Length, content.Info.Started, content.Cut));
            Assert.Equal(Info.Sha256, content.Info.Sha256);
            Assert.Equal(@base, content.Base);
            AssertSteps(3, content);
            draft.Append(Step(3));
            draft.Flush();
        }
        AssertSteps(4, Read(path));
    }

    /// <summary>La misma foto en cuatro cambios (agregarla, moverla, girarla) se escribe y se carga una vez.</summary>
    [Fact]
    public void SharedData_IsWrittenOnce()
    {
        byte[] photo = RandomNumberGenerator.GetBytes(200_000), other = RandomNumberGenerator.GetBytes(3_000);
        byte[][] payloads = [[1, 2, .. photo, 3], [.. photo, 4, 5, 6], [7, .. other], [9, .. photo]];
        string path = _folder.NewPath();
        using (var draft = DraftFile.Create(path, Info, null, Me))
        {
            foreach (byte[] payload in payloads) draft.Append(DraftStep.Of(138, payload, payload.Length > 100_000 ? photo : other));
            draft.Append(DraftStep.Of(82, "sin nada compartido"u8.ToArray(), photo)); // dice que sí, pero no está
            draft.Append(new DraftStep(DraftStep.More, default, null, default));
            draft.Flush();
            Assert.InRange(draft.Length, 203_000, 206_000);
        }
        Assert.Equal(Info.Path, DraftFile.ReadInfo(path, Me).Path);
        using (var draft = DraftFile.Open(path, Me, out var content))
        {
            Assert.Equal(payloads, content.Steps.Take(4).Select(s => s.Data.ToArray()));
            Assert.Same(content.Steps[0].Shared, content.Steps[3].Shared);
            Assert.Equal(("sin nada compartido", DraftStep.More), (Encoding.UTF8.GetString(content.Steps[4].Data.Span), content.Steps[5].Type));
            draft.Append(content.Steps[0]); // al seguir en el mismo, tampoco se repite
            Assert.InRange(draft.Length, 203_000, 206_000);
        }
    }

    /// <summary>En el disco no se puede leer nada: ni lo escrito ni de qué documento es.</summary>
    [Fact]
    public void NothingIsReadable_WithoutTheAccount()
    {
        string path = Written(3, "base del documento"u8.ToArray());
        string raw = Encoding.Latin1.GetString(File.ReadAllBytes(path));
        foreach (string secret in new[] { "secreto", "Contrato", "Ficticio", "base del" }) Assert.DoesNotContain(secret, raw, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<DraftRejectedException>(() => DraftFile.Open(path, new Account(2), out _));
        Assert.True(File.Exists(path)); // rechazarlo no lo borra
    }

    /// <summary>El equipo se apagó en cualquier punto: se recupera todo lo que se alcanzó a escribir entero.</summary>
    [Fact]
    public void CutAnywhere_KeepsEveryWholeStep()
    {
        string path = Written(4);
        byte[] whole = File.ReadAllBytes(path);
        int[] ends = Ends(whole);
        for (int at = 0; at < whole.Length; at += at < 400 ? 1 : 13)
        {
            foreach (bool zeros in new[] { false, true })
            {
                byte[] cut = zeros ? [.. whole[..at], .. new byte[whole.Length - at]] : whole[..at];
                File.WriteAllBytes(path, cut);
                int parts = ends.Count(e => e <= at); // la primera parte dice de qué documento es: sin ella no hay nada que recuperar
                if (parts == 0)
                {
                    Assert.Throws<DraftRejectedException>(() => Read(path));
                    continue;
                }
                DraftContent content;
                using (var draft = DraftFile.Open(path, Me, out content))
                {
                    AssertSteps(parts - 1, content);
                    Assert.True(content.Cut || at == ends[parts - 1] && !zeros, $"En {at} no avisó.");
                    draft.Append(Step(parts - 1)); // se puede seguir en el mismo
                    draft.Flush();
                }
                AssertSteps(parts, Read(path));
            }
        }
    }

    /// <summary>Dónde termina cada parte.</summary>
    private static int[] Ends(byte[] whole)
    {
        int at = 8 + 4 + BitConverter.ToInt32(whole, 8);
        var ends = new List<int>();
        while (at < whole.Length) ends.Add(at += 32 + BitConverter.ToInt32(whole, at));
        return [.. ends];
    }

    [Fact]
    public void AChangedByte_IsNeverUsed()
    {
        string path = Written(3);
        byte[] whole = File.ReadAllBytes(path);
        int last = Ends(whole)[^2];
        for (int at = 0; at < whole.Length; at += 7)
        {
            byte[] changed = [.. whole];
            changed[at] ^= 0x10;
            File.WriteAllBytes(path, changed);
            try
            {
                var content = Read(path);
                Assert.True(content.Cut, $"Se aceptó con el byte {at} cambiado."); // el largo de una parte, o la última: se corta ahí y se dice
                AssertSteps(content.Steps.Count, content);
                Assert.True(content.Steps.Count < 3);
            }
            catch (DraftRejectedException)
            {
                Assert.True(at < last, "La última parte dañada no debe perder las demás.");
            }
        }
    }

    [Fact]
    public void PartsCannotBeReordered_RepeatedOrMixed()
    {
        string path = Written(3);
        byte[] whole = File.ReadAllBytes(path);
        int[] e = Ends(whole);
        byte[] first = whole[e[0]..e[1]], second = whole[e[1]..e[2]], third = whole[e[2]..e[3]];
        byte[][] tricks = [[.. whole[..e[0]], .. second, .. first, .. third], [.. whole[..e[1]], .. first, .. second, .. third], [.. whole[..e[0]], .. second, .. third]];
        foreach (byte[] trick in tricks)
        {
            File.WriteAllBytes(path, trick);
            Assert.Throws<DraftRejectedException>(() => Read(path));
        }
        // Una parte de otro borrador de la misma persona tampoco: cada uno tiene su clave.
        byte[] other = File.ReadAllBytes(Written(3));
        int[] o = Ends(other);
        File.WriteAllBytes(path, [.. whole[..e[0]], .. other[o[0]..o[1]], .. whole[e[1]..]]);
        Assert.Throws<DraftRejectedException>(() => Read(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("THORB")]
    [InlineData("%PDF-1.7 cualquier cosa que no es un borrador")]
    public void AnythingElse_IsRejected(string text)
    {
        string path = _folder.NewPath();
        File.WriteAllText(path, text);
        Assert.Throws<DraftRejectedException>(() => Read(path));
        File.WriteAllBytes(path, [.. "THORB\0\0"u8, 2, .. new byte[200]]); // de una versión futura
        Assert.Throws<DraftRejectedException>(() => Read(path));
        File.WriteAllBytes(path, [.. "THORB\0\0"u8, 1, 0xFF, 0xFF, 0xFF, 0x7F, .. new byte[200]]);
        Assert.Throws<DraftRejectedException>(() => Read(path));
    }

    // ---------------------------------------------------------------- Plazos y borrado

    private static readonly DateTime Now = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    private string Aged(double days)
    {
        string path = Written(1);
        File.SetLastWriteTimeUtc(path, Now.AddDays(-days));
        return path;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(30)] // un plazo que no se puede elegir: rige el más corto
    public void Expired_AreRemoved_AndTheRestStay(int days)
    {
        int term = days == 30 ? 1 : days;
        string fresh = Aged(term - 0.1), old = Aged(term + 0.1), ancient = Aged(400);
        Assert.Equal(0, _folder.RemoveExpired(days, Now));
        Assert.Equal([fresh], _folder.Files());
        Assert.False(File.Exists(old) || File.Exists(ancient));
    }

    [Fact]
    public void ADamagedOne_AlsoExpires()
    {
        string path = _folder.NewPath();
        File.WriteAllText(path, "basura");
        File.SetLastWriteTimeUtc(path, Now.AddDays(-8));
        _folder.RemoveExpired(7, Now);
        Assert.Empty(_folder.Files());
    }

    /// <summary>Con el reloj adelantado al escribirlo, no puede quedar para siempre.</summary>
    [Fact]
    public void FromTheFuture_StartsItsTermToday()
    {
        string path = Aged(-900);
        _folder.RemoveExpired(7, Now);
        Assert.Equal([path], _folder.Files());
        _folder.RemoveExpired(7, Now.AddDays(7.1));
        Assert.Empty(_folder.Files());
    }

    [Fact]
    public void TheOneInUse_IsNotTouched()
    {
        string path = _folder.NewPath();
        using (var draft = DraftFile.Create(path, Info, null, Me))
        {
            File.SetLastWriteTimeUtc(path, Now.AddDays(-20));
            Assert.True(DraftFolder.InUse(path));
            Assert.Equal(0, _folder.RemoveExpired(1, Now));
            Assert.Equal(1, _folder.RemoveAll());
            Assert.Throws<IOException>(() => DraftFile.Open(path, Me, out _));
        }
        Assert.False(DraftFolder.InUse(path));
        Assert.Equal(0, _folder.RemoveAll());
        Assert.Empty(_folder.Files());
    }

    [Fact]
    public void RemovingOne_ReadOnlyOrMissing_Works()
    {
        string path = Written(1);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        Assert.True(DraftFolder.Remove(path));
        Assert.False(File.Exists(path));
        Assert.True(DraftFolder.Remove(path));
        Assert.Empty(new DraftFolder(Path.Combine(_dir, "no existe")).Files());
    }

    /// <summary>En la carpeta puede haber otra cosa: no es nuestra.</summary>
    [Fact]
    public void OtherFiles_AreLeftAlone()
    {
        string other = Path.Combine(_dir, "notas.txt");
        File.WriteAllText(other, "de otra persona");
        File.SetLastWriteTimeUtc(other, Now.AddDays(-100));
        _folder.RemoveExpired(1, Now);
        _folder.RemoveAll();
        Assert.True(File.Exists(other));
    }

    /// <summary>Si no se puede proteger la clave, no queda nada a medio crear.</summary>
    [Fact]
    public void AFailedStart_LeavesNothing()
    {
        Assert.Throws<CryptographicException>(() => DraftFile.Create(_folder.NewPath(), Info, null, new Broken()));
        Assert.Empty(_folder.Files());
    }

    private sealed class Broken : IDraftKey
    {
        public byte[] Protect(byte[] key) => throw new CryptographicException("No.");
        public byte[] Unprotect(byte[] data) => throw new CryptographicException("No.");
    }
}
