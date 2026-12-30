using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ThorPdf.App;
using ThorPdf.App.Signatures;
using ThorPdf.Core;
using ThorPdf.Core.Conversion;
using TextBlock = System.Windows.Controls.TextBlock;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Reading;
using ThorPdf.Core.Storage;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>
/// Los datos de la persona: actualizar desde la 1.3.9 no pierde ninguno, un archivo dañado no se pisa y no se anota ningún documento sin que se
/// haya elegido. Los archivos son ficticios, escritos tal como los escribe la 1.3.9.
/// </summary>
[Collection("Preferencias")]
public sealed class UserDataTests : IDisposable
{
    private readonly string _previousPreferences = Preferences.FilePath, _previousRecent = RecentFiles.FilePath, _previousSignatures = SignatureStore.Folder;
    private readonly Action<Window, string> _previousTell = MainWindow.TellRecentNotSaved;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"thor-datos-{Guid.NewGuid():N}");
    private readonly List<string> _told = [];

    private const string PreferencesOf139 = """
        {
          "language": "English",
          "theme": "Dark",
          "accent": "violeta",
          "reading": "Sepia",
          "recentCount": 20,
          "smoothScrolling": true,
          "commentSize": "Larger",
          "noWordNotice": false,
          "wordEngine": "BuiltIn",
          "wordMode": "Balanced",
          "sheetMode": "Pages",
          "noteCardWide": true,
          "sidePanelOpen": false,
          "sidePanelWidth": 400,
          "pageBarPinned": true,
          "imageGuides": false,
          "noteAuthor": "Persona ficticia"
        }
        """;

    public UserDataTests()
    {
        Directory.CreateDirectory(_dir);
        Preferences.FilePath = Path.Combine(_dir, "preferencias.json");
        RecentFiles.FilePath = Path.Combine(_dir, "recientes.json");
        SignatureStore.Folder = Path.Combine(_dir, "Firmas");
        MainWindow.TellRecentNotSaved = (_, message) => _told.Add(message);
        Reopen();
    }

    public void Dispose()
    {
        WpfThread.Run(() =>
        {
            Preferences.FilePath = _previousPreferences;
            RecentFiles.FilePath = _previousRecent;
            SignatureStore.Folder = _previousSignatures;
            MainWindow.TellRecentNotSaved = _previousTell;
            Reopen();
            ThorTheme.Refresh(Application.Current);
            L.Use(null);
            LiveText.Instance.Refresh();
        });
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Como cerrar THOR y abrirlo otra vez.</summary>
    private static void Reopen()
    {
        Preferences.Reset();
        RecentFiles.Reset();
    }

    private static string RecentOf139(bool enabled, params string[] documents) =>
        $"{{\r\n  \"enabled\": {(enabled ? "true" : "false")},\r\n  \"items\": [" + string.Join(",", documents.Select((d, i) =>
            $"{{\"path\":{System.Text.Json.JsonSerializer.Serialize(d)},\"opened\":\"2026-12-2{i % 9}T10:00:00-03:00\",\"place\":{{\"page\":{i + 1},\"top\":0.1,\"left\":0.5,\"zoom\":1,\"fit\":1,\"mode\":0,\"rotation\":0}},\"length\":10,\"written\":\"2026-12-01T00:00:00Z\"}}")) + "]\r\n}";

    private static void AssertPreferencesOf139(bool withTheme = true)
    {
        Assert.Equal((AppLanguage.English, "violeta", ReadingMode.Sepia, 20, true), (Preferences.Language, Preferences.Accent, Preferences.Reading, Preferences.RecentCount, Preferences.SmoothScrolling));
        Assert.Equal(withTheme ? AppTheme.Dark : AppTheme.System, Preferences.Theme);
        Assert.Equal((CommentSize.Larger, false, WordEngine.BuiltIn, WordMode.Balanced, SheetMode.Pages), (Preferences.CommentSize, Preferences.NoWordNotice, Preferences.WordEngine, Preferences.WordMode, Preferences.SheetMode));
        Assert.Equal((true, false, 400, true, false, "Persona ficticia"),
            (Preferences.NoteCardWide, Preferences.SidePanelOpen, Preferences.SidePanelWidth, Preferences.PageBarPinned, Preferences.ImageGuides, Preferences.NoteAuthor));
    }

    [Fact]
    public void UpdatingFrom139_KeepsEveryPreference_AndTheRecentFiles()
    {
        string[] documents = [.. Enumerable.Range(1, 20).Select(n => Path.Combine(_dir, $"Documento {n}.pdf"))];
        File.WriteAllText(Preferences.FilePath, PreferencesOf139);
        File.WriteAllText(RecentFiles.FilePath, RecentOf139(true, documents));
        Reopen();
        for (int time = 0; time < 2; time++)
        {
            AssertPreferencesOf139();
            Assert.Equal(documents, RecentFiles.All.Select(r => r.Path));
            Assert.Equal(7, RecentFiles.PlaceOf(documents[6], new FileStamp(0, 0, 0, 10, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)))?.Page);
            Preferences.PageBarPinned = true; // guardar no pierde nada
            Reopen();
        }
    }

    [Fact]
    public void UpdatingFrom139_NotRemembering_IsNeverTurnedOn()
    {
        File.WriteAllText(Preferences.FilePath, PreferencesOf139);
        File.WriteAllText(RecentFiles.FilePath, RecentOf139(false));
        Reopen();
        RecentFiles.Add(Path.Combine(_dir, "Ficticio.pdf"));
        Assert.Equal(RecentState.Off, RecentFiles.State);
        File.Delete(RecentFiles.FilePath); // aunque después se pierda ese archivo
        Reopen();
        Assert.Equal(RecentState.Off, RecentFiles.State);
        AssertPreferencesOf139();
    }

    [Fact]
    public void AnUnknownValue_LosesOnlyThatPreference()
    {
        File.WriteAllText(Preferences.FilePath, PreferencesOf139.Replace("\"Dark\"", "\"Rosado\"", StringComparison.Ordinal));
        Reopen();
        AssertPreferencesOf139(withTheme: false);
        Preferences.Theme = AppTheme.Light;
        Reopen();
        Assert.Equal(AppTheme.Light, Preferences.Theme);
        Assert.Equal("violeta", Preferences.Accent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"theme\":")]
    [InlineData("null")]
    public void DamagedPreferences_AreSetAside_NotOverwritten(string content)
    {
        File.WriteAllText(Preferences.FilePath, content);
        Reopen();
        Preferences.Theme = AppTheme.Dark;
        Assert.Equal(content, File.ReadAllText(Path.Combine(_dir, "preferencias.ilegible.json")));
        Reopen();
        Assert.Equal(AppTheme.Dark, Preferences.Theme);
    }

    [Fact]
    public void LockedPreferences_AreNotOverwritten_AndReturnWhenReleased()
    {
        File.WriteAllText(Preferences.FilePath, PreferencesOf139);
        Reopen();
        using (new FileStream(Preferences.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Preferences.Theme = AppTheme.Light;
            Assert.Equal(AppTheme.Light, Preferences.Theme); // vale mientras tanto
        }
        Assert.Equal(PreferencesOf139, File.ReadAllText(Preferences.FilePath));
        Reopen();
        AssertPreferencesOf139();
    }

    [Fact]
    public void LockedRecentFiles_NothingIsRecorded_AndTheListIsStillThere()
    {
        string list = RecentOf139(true, Path.Combine(_dir, "Uno.pdf"));
        File.WriteAllText(RecentFiles.FilePath, list);
        Reopen();
        using (new FileStream(RecentFiles.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(RecentState.Unavailable, RecentFiles.State);
            RecentFiles.Add(Path.Combine(_dir, "Ficticio.pdf"));
        }
        RecentFiles.Add(Path.Combine(_dir, "Ficticio.pdf"));
        Assert.Equal(list, File.ReadAllText(RecentFiles.FilePath));
        Reopen();
        Assert.Equal(["Uno.pdf"], RecentFiles.All.Select(r => r.Name));
    }

    private void Home(Action<MainWindow> test) => WpfThread.Run(() =>
    {
        Localization.Install();
        ThorTheme.Refresh(Application.Current);
        var w = new MainWindow { ShowActivated = false, Width = 1100, Height = 800 };
        try
        {
            w.Show();
            WpfThread.Pump();
            test(w);
        }
        finally
        {
            w.Close();
            WpfThread.Pump();
        }
    });

    private static T Named<T>(MainWindow w, string name) where T : class => (T)w.FindName(name);

    private static void Click(MainWindow w, string button)
    {
        Named<Button>(w, button).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        WpfThread.Pump();
    }

    private static bool Asks(MainWindow w) => Named<WrapPanel>(w, "RecentAskPanel").IsVisible;

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Home_Asks_AndEachButtonSavesTheAnswer(bool yes, bool damaged)
    {
        if (damaged) File.WriteAllText(RecentFiles.FilePath, "{\"enabled\":tr");
        Reopen();
        string document = Path.Combine(_dir, "Ficticio.pdf");
        SamplePdf.Write(document, 2);
        foreach (var language in new[] { AppLanguage.Spanish, AppLanguage.English })
        {
            Preferences.Language = language;
            Home(w =>
            {
                Assert.True(Asks(w));
                Assert.False(Named<Button>(w, "RecentEnableButton").IsVisible);
                string text = Named<TextBlock>(w, "RecentEmptyText").Text;
                Assert.Contains(damaged ? (language == AppLanguage.English ? "could not be read" : "No se pudo leer") : (language == AppLanguage.English ? "Do you want" : "¿Quiere"), text, StringComparison.Ordinal);
                LookTests.Save(w, $"recientes-{(damaged ? "danado" : "nuevo")}-{language}.png");
            });
        }
        RecentFiles.Add(document);
        Home(w =>
        {
            Assert.True(Asks(w)); // abrir un PDF no contesta por la persona
            Click(w, yes ? "RecentYesButton" : "RecentNoButton");
            Assert.False(Asks(w));
        });
        Reopen();
        Assert.Equal(yes ? RecentState.Remembering : RecentState.Off, RecentFiles.State);
        RecentFiles.Add(document);
        Home(w => Assert.Equal((false, yes), (Asks(w), Named<ItemsControl>(w, "RecentList").Items.Count == 1)));
        Assert.Empty(_told);
    }

    /// <summary>Sin poder escribir (aquí, porque hay carpetas donde irían los archivos), la persona se entera de que su elección no quedó guardada.</summary>
    [Fact]
    public void WhenTheChoiceCannotBeSaved_ItIsSaid()
    {
        Directory.CreateDirectory(Preferences.FilePath);
        Directory.CreateDirectory(RecentFiles.FilePath);
        Reopen();
        Home(w =>
        {
            Assert.False(Asks(w));
            Assert.True(MainWindow.ChooseRecent(w, false) is false && RecentFiles.State == RecentState.Off);
            Assert.True(MainWindow.ChooseRecent(w, true) is false && !RecentFiles.Enabled);
        });
        Assert.Equal(2, _told.Count);
        Directory.Delete(Preferences.FilePath);
        Directory.Delete(RecentFiles.FilePath);
    }

    [Fact]
    public void SignaturesOf139_AreAllThere_AndTheUnreadableAreCounted_NotDeleted()
    {
        Directory.CreateDirectory(SignatureStore.Folder);
        byte[] entropy = "THOR PDF · firmas manuscritas · v1"u8.ToArray();
        for (int n = 0; n < 20; n++)
        {
            var id = Guid.NewGuid();
            string json = $"{{\"Id\":\"{id}\",\"Name\":\"Firma {n:00}\",\"Aspect\":2.5,\"Strokes\":[[0.1,0.2,0.3,0.4],[0.5,0.5]],\"Created\":\"2026-12-{n + 1:00}T10:00:00-03:00\"}}";
            File.WriteAllBytes(Path.Combine(SignatureStore.Folder, $"{id:N}.firma"), Dpapi.Protect(Encoding.UTF8.GetBytes(json), entropy));
        }
        var all = SignatureStore.LoadAll(out int unreadable);
        Assert.Equal((20, 0), (all.Count, unreadable));
        Assert.Equal(Enumerable.Range(0, 20).Select(n => $"Firma {n:00}"), all.Select(s => s.Name));
        Assert.All(all, s => Assert.Equal((2, new Point(0.3, 0.4), new Point(0.5, 0.5)), (s.Strokes.Count, s.Strokes[0][1], s.Strokes[1][0])));

        string[] bad = [Path.Combine(SignatureStore.Folder, "rota.firma"), Path.Combine(SignatureStore.Folder, "vacia.firma"), Path.Combine(SignatureStore.Folder, "incompleta.firma")];
        File.WriteAllText(bad[0], "basura");
        File.WriteAllText(bad[1], "");
        File.WriteAllBytes(bad[2], Dpapi.Protect("{\"Name\":\"Sin trazos\"}"u8.ToArray(), entropy));
        Assert.Equal(20, SignatureStore.LoadAll(out unreadable).Count);
        Assert.Equal(3, unreadable);
        Assert.All(bad, f => Assert.True(File.Exists(f)));
        WpfThread.Run(() =>
        {
            Localization.Install();
            var w = new SignaturesWindow { ShowActivated = false };
            try
            {
                w.Show();
                WpfThread.Pump();
                var notice = (TextBlock)typeof(SignaturesWindow).GetField("_unreadable", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;
                Assert.True(notice.IsVisible);
                Assert.Contains("3", notice.Text, StringComparison.Ordinal);
            }
            finally
            {
                w.Close();
            }
        });
    }
}
