using System.Text;
using ThorPdf.Core.Reading;
using ThorPdf.Core.Storage;
using Xunit;

namespace ThorPdf.Core.Tests;

/// <summary>Ante cualquier duda, THOR no anota qué documentos se abren ni escribe encima de lo que no pudo leer.</summary>
public sealed class RecentStoreTests : IDisposable
{
    private sealed class OtherCopy(bool? remember = null) : IRememberChoice
    {
        public bool Broken { get; set; }
        public bool? Remember { get; private set; } = remember;

        public bool SetRemember(bool value)
        {
            if (!Broken) Remember = value;
            return !Broken;
        }
    }

    private static readonly DateTime Now = new(2026, 12, 29, 10, 0, 0);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"thor-recientes-{Guid.NewGuid():N}");
    private readonly string _path;
    private readonly string _document;

    public RecentStoreTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "recientes.json");
        _document = Path.Combine(_dir, "Ficticio.pdf");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Aside => Path.Combine(_dir, "recientes.ilegible.json");

    private RecentStore Open(OtherCopy other) => new RecentStore(_path, other).Load();

    /// <summary>Como lo escribía la 1.3.9.</summary>
    private string From139(bool enabled, int documents = 3) =>
        $$"""
        {
          "enabled": {{(enabled ? "true" : "false")}},
          "items": [
        {{string.Join(",\n", Enumerable.Range(1, documents).Select(n => $$"""
            {
              "path": {{System.Text.Json.JsonSerializer.Serialize(Path.Combine(_dir, $"Documento {n}.pdf"))}},
              "opened": "2026-12-20T09:0{{n % 10}}:00.1234567-03:00",
              "place": { "page": {{n}}, "top": 0.25, "left": 0.5, "zoom": 1.25, "fit": 1, "mode": 0, "rotation": 0 },
              "length": 1000,
              "written": "2026-12-01T00:00:00Z"
            }
        """))}}
          ]
        }
        """;

    private void AssertNothingIsRecorded(RecentStore store)
    {
        byte[]? before = File.Exists(_path) ? File.ReadAllBytes(_path) : null;
        Assert.False(store.Add(_document, Now));
        Assert.Empty(store.Items);
        Assert.Equal(before, File.Exists(_path) ? File.ReadAllBytes(_path) : null);
        foreach (string file in Directory.GetFiles(_dir)) Assert.DoesNotContain("Ficticio", File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public void NewInstallation_Asks_AndRecordsNothingMeanwhile()
    {
        var store = Open(new OtherCopy());
        Assert.Equal(RecentState.Unasked, store.State);
        AssertNothingIsRecorded(store);
        Assert.False(File.Exists(_path));
        Assert.Equal(RecentState.Unasked, Open(new OtherCopy()).State); // si no contestó, se le vuelve a preguntar
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheAnswer_IsKept_InBothPlaces(bool remember)
    {
        var other = new OtherCopy();
        Assert.True(Open(other).SetEnabled(remember));
        Assert.Equal(remember, other.Remember);
        var again = Open(other);
        Assert.Equal(remember ? RecentState.Remembering : RecentState.Off, again.State);
        Assert.Equal(remember, again.Add(_document, Now));
    }

    [Fact]
    public void From139_EverythingIsKept_AndTheChoiceIsCopied()
    {
        File.WriteAllText(_path, From139(enabled: true, documents: 20));
        var other = new OtherCopy();
        var store = Open(other);
        Assert.Equal(RecentState.Remembering, store.State);
        Assert.True(other.Remember);
        Assert.Equal(20, store.Items.Count);
        Assert.Equal(Enumerable.Range(1, 20), store.Items.Select(i => i.Place!.Page));
        Assert.All(store.Items, i => Assert.Equal(new ReadingPlace(i.Place!.Page, 0.25, 0.5, 1.25, ZoomFit.Width, 0, 0), i.Place));
        Assert.All(store.Items, i => Assert.Equal((1000L, 9), (i.Length, i.Opened.ToUniversalTime().AddHours(-3).Hour)));
    }

    [Fact]
    public void From139_NotRemembering_StaysThatWay()
    {
        File.WriteAllText(_path, From139(enabled: false, documents: 0));
        var other = new OtherCopy();
        var store = Open(other);
        Assert.Equal(RecentState.Off, store.State);
        Assert.False(other.Remember);
        AssertNothingIsRecorded(store);
    }

    /// <summary>La 1.3.9 no conoce la otra copia: si no coinciden, vale la más privada.</summary>
    [Fact]
    public void WhenTheCopiesDisagree_NotRememberingWins()
    {
        File.WriteAllText(_path, From139(enabled: true));
        AssertNothingIsRecorded(Open(new OtherCopy(false)));
        File.WriteAllText(_path, From139(enabled: false));
        AssertNothingIsRecorded(Open(new OtherCopy(true)));
    }

    public static TheoryData<string> Garbage => new()
    {
        "", "   ", "\0\0\0\0", "esto no es JSON", "null", "[]", "7", "{}", "{\"items\":[]}", "{\"enabled\":null,\"items\":[]}", "{\"enabled\":\"true\",\"items\":[]}",
        "{\"enabled\":1}", "{\"enabled\":true,\"items\":[", "{\"enabled\":true}{", new string('[', 5000),
    };

    [Theory]
    [MemberData(nameof(Garbage))]
    public void Damaged_IsSetAsideUntouched_AndNothingIsRecordedUntilTheAnswer(string content)
    {
        foreach (bool? other in new bool?[] { null, true })
        {
            File.WriteAllText(_path, content);
            File.Delete(Aside);
            var copy = new OtherCopy(other);
            var store = Open(copy);
            Assert.Equal(RecentState.Damaged, store.State);
            Assert.False(File.Exists(_path));
            Assert.Equal(content, File.ReadAllText(Aside));
            AssertNothingIsRecorded(store);

            // Cerrar THOR sin contestar no lo convierte en un «sí».
            store = Open(copy);
            Assert.Equal(RecentState.Damaged, store.State);
            AssertNothingIsRecorded(store);

            Assert.True(store.SetEnabled(true));
            Assert.True(store.Add(_document, Now));
            Assert.Equal(content, File.ReadAllText(Aside)); // se puede recuperar a mano
            Assert.Equal(RecentState.Remembering, Open(copy).State);
        }
    }

    [Fact]
    public void CutAtEveryPosition_NothingIsRecorded_AndNothingIsLost()
    {
        byte[] whole = Encoding.UTF8.GetBytes(From139(enabled: true, documents: 2));
        for (int length = 0; length < whole.Length; length++)
        {
            File.WriteAllBytes(_path, whole[..length]);
            File.Delete(Aside);
            var store = Open(new OtherCopy(true));
            Assert.Equal(RecentState.Damaged, store.State);
            Assert.False(store.Add(_document, Now));
            Assert.Equal(whole[..length], File.ReadAllBytes(Aside));
        }
    }

    [Fact]
    public void Damaged_WhenTheOtherCopySaysNo_StaysOff_WithoutAsking()
    {
        File.WriteAllText(_path, "{\"enab");
        var store = Open(new OtherCopy(false));
        Assert.Equal(RecentState.Off, store.State);
        AssertNothingIsRecorded(store);
        Assert.Equal("{\"enab", File.ReadAllText(Aside));
    }

    [Fact]
    public void TooBig_IsDamaged()
    {
        File.WriteAllText(_path, "{\"enabled\":true,\"items\":[]}" + new string(' ', 1024 * 1024));
        Assert.Equal(RecentState.Damaged, Open(new OtherCopy(true)).State);
    }

    /// <summary>Una carpeta en su lugar se comporta igual que un archivo que no se puede abrir, también en Linux.</summary>
    [Fact]
    public void Unavailable_NothingIsRecordedNorWritten_AndTurningOnIsRefused()
    {
        Directory.CreateDirectory(_path);
        var other = new OtherCopy(true);
        var store = Open(other);
        Assert.Equal(RecentState.Unavailable, store.State);
        Assert.False(store.Add(_document, Now));
        Assert.False(store.SetEnabled(true));
        Assert.Equal(RecentState.Unavailable, store.State);
        Assert.False(store.Add(_document, Now));
        Assert.Equal([_path], Directory.GetFileSystemEntries(_dir));

        // Cuando se libera, la lista sigue ahí.
        Directory.Delete(_path);
        File.WriteAllText(_path, From139(enabled: true));
        Assert.True(store.SetEnabled(true));
        Assert.Equal(3, store.Items.Count);
    }

    [Fact]
    public void NotRemembering_IsTrueFromThatMoment_AndTellsIfItCouldNotBeSaved()
    {
        Directory.CreateDirectory(_path);
        var other = new OtherCopy(true);
        var store = Open(other);
        Assert.True(store.SetEnabled(false)); // la otra copia alcanza
        Assert.Equal(RecentState.Off, Open(other).State);

        other = new OtherCopy(true) { Broken = true };
        store = Open(other);
        Assert.False(store.SetEnabled(false));
        Assert.Equal(RecentState.Off, store.State);
        Assert.False(store.Add(_document, Now));
    }

    [Fact]
    public void NotRemembering_AndClear_LeaveNoNames()
    {
        foreach (bool clear in new[] { false, true })
        {
            File.WriteAllText(Aside, From139(enabled: true));
            File.WriteAllText(_path, From139(enabled: true));
            var store = Open(new OtherCopy(true));
            Assert.True(clear ? store.Clear() : store.SetEnabled(false));
            Assert.False(File.Exists(Aside));
            Assert.DoesNotContain("Documento", File.ReadAllText(_path), StringComparison.Ordinal);
            Assert.Equal(clear ? RecentState.Remembering : RecentState.Off, store.State);
        }
    }

    [Fact]
    public void AnUnknownValue_LosesOnlyThatValue()
    {
        File.WriteAllText(_path, From139(enabled: true).Replace("\"fit\": 1", "\"fit\": \"algo\"", StringComparison.Ordinal).Replace("\"length\": 1000", "\"length\": 1000, \"nuevo\": {}", StringComparison.Ordinal));
        var store = Open(new OtherCopy());
        Assert.Equal(3, store.Items.Count);
        Assert.All(store.Items, i => Assert.True(i.Place is null && i.Length == 1000 && i.Path.EndsWith(".pdf", StringComparison.Ordinal)));
    }

    [Fact]
    public void OnlyWholePaths_WithoutRepeats_UpToTheCapacity()
    {
        string many = string.Join(",", Enumerable.Range(0, 60).Select(n => $"{{\"path\":{System.Text.Json.JsonSerializer.Serialize(Path.Combine(_dir, $"{n / 2}.pdf"))}}}"));
        File.WriteAllText(_path, "{\"enabled\":true,\"items\":[{\"path\":\"suelto.pdf\"},{\"path\":null},7,null,{}," + many + "]}");
        var store = Open(new OtherCopy());
        Assert.Equal(Enumerable.Range(0, RecentStore.Capacity).Select(n => $"{n}.pdf"), store.Items.Select(i => Path.GetFileName(i.Path)));
        store.Add(_document, Now);
        Assert.Equal((RecentStore.Capacity, _document), (store.Items.Count, store.Items[0].Path));
    }

    [Fact]
    public void WhatThisVersionWrites_The139CanRead()
    {
        var store = Open(new OtherCopy());
        store.SetEnabled(true);
        store.Add(_document, Now);
        store.Find(_document)!.Place = new ReadingPlace(5, 0.5, 0.5, 1, ZoomFit.None, 1, 0);
        store.Save();
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(_path));
        Assert.Equal(["enabled", "items"], json.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.True(json.RootElement.GetProperty("enabled").GetBoolean());
        var item = json.RootElement.GetProperty("items")[0];
        Assert.Equal(["path", "opened", "place", "length", "written"], item.EnumerateObject().Select(p => p.Name));
        Assert.Equal(["page", "top", "left", "zoom", "fit", "mode", "rotation"], item.GetProperty("place").EnumerateObject().Select(p => p.Name));
        Assert.Equal(System.Text.Json.JsonValueKind.Number, item.GetProperty("place").GetProperty("fit").ValueKind);
    }
}
