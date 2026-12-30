using System.Text.Json;
using ThorPdf.Core.Storage;
using Xunit;

namespace ThorPdf.Core.Tests;

public sealed class SessionStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"thor-sesion-{Guid.NewGuid():N}");
    private readonly string _path;
    private readonly SessionStore _store;

    public SessionStoreTests() => _store = new SessionStore(_path = Path.Combine(_dir, "sesion.json"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private string File_(string name) => Path.Combine(_dir, name);

    [Fact]
    public void TabsComeBack_InTheirOrder()
    {
        Assert.Null(_store.Load());
        string[] files = [File_("Dos.pdf"), File_("Uno.pdf"), File_("ñandú.PDF")];
        Assert.True(_store.Save(new SavedSession(files, 1)));
        var session = _store.Load()!;
        Assert.Equal(files, session.Files);
        Assert.Equal(1, session.Active);
        Assert.True(_store.Save(new SavedSession([], 0)));
        Assert.False(File.Exists(_path)); // sin pestañas no queda rastro
        Assert.True(_store.Delete());
    }

    /// <summary>Lo que no es una ruta completa a un PDF no se abre, y la que estaba a la vista sigue siendo la misma.</summary>
    [Fact]
    public void WhatIsNotAPdfPath_IsDropped()
    {
        Directory.CreateDirectory(_dir);
        string good = File_("Uno.pdf"), other = File_("Dos.pdf");
        File.WriteAllText(_path, JsonSerializer.Serialize(new { files = new[] { "relativa.pdf", good, File_("programa.exe"), null, good.ToUpperInvariant(), other }, active = 5 }));
        var session = _store.Load()!;
        Assert.Equal([good, other], session.Files);
        Assert.Equal(1, session.Active);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"files\":5}")]
    [InlineData("{\"files\":[]}")]
    [InlineData("{}")]
    [InlineData("null")]
    public void Garbage_IsNothing(string text)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, text);
        Assert.Null(_store.Load());
    }

    /// <summary>Si abrir las pestañas hizo caer a THOR, la vez siguiente se sabe. Cerrar bien, o dejar de recordarlas, lo olvida.</summary>
    [Fact]
    public void AStartThatDidNotEnd_IsKnownNextTime()
    {
        Assert.True(_store.Begin());
        Assert.False(_store.Begin());
        Assert.True(_store.End());
        Assert.True(_store.Begin());
        Assert.True(_store.Delete());
        Assert.Empty(Directory.GetFiles(_dir));
        Assert.True(_store.Begin());
    }

    [Fact]
    public void Never_MoreThanTheLimit()
    {
        Assert.True(_store.Save(new SavedSession([.. Enumerable.Range(0, 300).Select(i => File_($"{i}.pdf"))], 299)));
        var session = _store.Load()!;
        Assert.Equal((SessionStore.MaxFiles, SessionStore.MaxFiles - 1), (session.Files.Count, session.Active));
    }
}
