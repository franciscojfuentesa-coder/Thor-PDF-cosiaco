using ThorPdf.Core.Storage;
using Xunit;

namespace ThorPdf.Core.Tests;

/// <summary>Las copias sin cifrar que lee otro programa se borran siempre; lo que no es de THOR, nunca.</summary>
public sealed class TempFilesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("prueba-restos-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string name)
    {
        string path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "ficticio");
        return path;
    }

    private string[] Left => [.. Directory.EnumerateFileSystemEntries(_folder).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];

    [Fact]
    public async Task WhatIsUsed_IsRemovedWhenReleased()
    {
        using (var pdf = TempFiles.Pdf(_folder))
        using (var test = TempFiles.TestPdf(_folder))
        using (var work = TempFiles.WorkFolder(_folder))
        {
            await pdf.WriteAsync([1, 2, 3]);
            await test.WriteAsync([4]);
            await File.WriteAllTextAsync(Path.Combine(work.Path, "salida.pdf"), "ficticio");
            // Como lo abre Word: para leer, y sin dejar que otro escriba.
            await using (var reader = new FileStream(pdf.Path, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.Equal(3, reader.Length);
            Assert.Equal(3, Left.Length);
        }
        Assert.Empty(Left);
    }

    [Fact]
    public void WhatACrashLeft_IsRemoved_AndNothingElse()
    {
        string id = Guid.NewGuid().ToString("N");
        Write($"thorpdf-{id}.pdf");
        Write($"THOR-prueba-2000-paginas-{id}.pdf");
        Write($"thorpdf-lo-{id}/en-uso");
        Write($"thorpdf-lo-{id}/salida/contrato.pdf");
        string[] others =
        [
            Write("thorpdf-contrato.pdf"), Write($"thorpdf-{id}.pdf.bak"), Write($"mi-thorpdf-{id}.pdf"), Write($"thorpdf-{id[..31]}.pdf"), Write($"thorpdf-{id[..31]}g.pdf"),
            Write($"thorpdf-{id}.docx"), Write($"thorpdf-lo-{id}x/salida.pdf"), Write("otra/thorpdf-" + id + ".pdf"), Write("thor.txt"),
        ];
        Directory.CreateDirectory(Path.Combine(_folder, $"thorpdf-{Guid.NewGuid():N}.pdf")); // una carpeta con nombre de archivo
        Assert.Equal(3, TempFiles.CleanUp(_folder));
        Assert.All(others, path => Assert.True(File.Exists(path), path));
        Assert.Equal(others.Length + 1, Left.Length);
        Assert.Equal(0, TempFiles.CleanUp(_folder));
    }

    /// <summary>Un archivo que alguien tiene tomado se deja, y la próxima vez se borra.</summary>
    [Fact]
    public void WhatIsInUse_IsLeft()
    {
        string pdf = Write($"thorpdf-{Guid.NewGuid():N}.pdf"), mark = Write($"thorpdf-lo-{Guid.NewGuid():N}/en-uso");
        using (new FileStream(pdf, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (new FileStream(mark, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.Equal(0, TempFiles.CleanUp(_folder));
        Assert.Equal(2, TempFiles.CleanUp(_folder));
    }

    /// <summary>De una versión anterior, que no marcaba la carpeta: solo si es vieja.</summary>
    [Fact]
    public void AnUnmarkedFolder_MustBeOld()
    {
        Write($"thorpdf-lo-{Guid.NewGuid():N}/salida.pdf");
        Assert.Equal(0, TempFiles.CleanUp(_folder));
        Assert.Equal(1, TempFiles.CleanUp(_folder, DateTime.UtcNow.AddDays(2)));
    }

    /// <summary>Un enlace con nombre de THOR puede apuntar a los documentos de alguien.</summary>
    [Fact]
    public void Links_AreNeverFollowed()
    {
        string mine = Write("documentos/contrato.pdf");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_folder, $"thorpdf-lo-{Guid.NewGuid():N}"), Path.GetDirectoryName(mine)!);
            File.CreateSymbolicLink(Path.Combine(_folder, $"thorpdf-{Guid.NewGuid():N}.pdf"), mine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // en Windows, sin permiso para crear enlaces
        }
        string inside = $"thorpdf-lo-{Guid.NewGuid():N}";
        Write(inside + "/en-uso");
        Directory.CreateSymbolicLink(Path.Combine(_folder, inside, "enlace"), Path.GetDirectoryName(mine)!);
        Assert.Equal(1, TempFiles.CleanUp(_folder, DateTime.UtcNow.AddDays(2)));
        Assert.True(File.Exists(mine));
    }

    [Fact]
    public void AMissingFolder_IsNotAnError() => Assert.Equal(0, TempFiles.CleanUp(Path.Combine(_folder, "no-existe")));
}
