using System.IO;
using System.Windows;
using ThorPdf.App.Drafts;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Storage;

namespace ThorPdf.App;

/// <summary>Recuperar los cambios sin guardar de cuando THOR, o el equipo, se cerraron de golpe.</summary>
public partial class MainWindow
{
    /// <summary>Pregunta qué hacer con los borradores que quedaron (las pruebas la reemplazan).</summary>
    internal Func<IReadOnlyList<SavedDraft>, int, DraftAnswer>? AskAboutDrafts { get; set; }

    private void InitDrafts()
    {
        Action changed = () => Dispatcher.InvokeAsync(() =>
        {
            ApplyDraftChoice();
            ApplySessionChoice();
        });
        RecentFiles.Changed += changed; // «No recordar» vale también para esto
        Action<DocumentViewModel, string> failed = (doc, why) => Dispatcher.InvokeAsync(() =>
        {
            if (_documents.Contains(doc)) StatusText.Text = L.F($"No se pudo guardar el borrador de «{doc.Title}»: {why} Guarde el documento para no perder los cambios.");
        });
        DocumentDraft.Failed += failed;
        Closed += (_, _) =>
        {
            RecentFiles.Changed -= changed;
            DocumentDraft.Failed -= failed;
        };
    }

    /// <summary>La elección cambió: los documentos con cambios empiezan a tener borrador, o no queda ninguno.</summary>
    /// <returns>Cuántos no se pudieron borrar.</returns>
    internal static int ApplyDraftChoice()
    {
        if (Application.Current is not { } app) return 0;
        foreach (var doc in app.Windows.OfType<MainWindow>().SelectMany(w => w._documents))
        {
            if (DraftStore.Refused) doc.Draft.Write(); // lo borra ahora, no dentro de un momento
            else if (doc.HasUnsavedChanges) doc.Draft.Touch();
        }
        return DraftStore.Refused ? DraftStore.Folder.RemoveAll() : 0;
    }

    /// <summary>Al abrir THOR: borra los que vencieron y, si quedó alguno, lo ofrece.</summary>
    /// <param name="opening">Los archivos con que se abrió THOR: primero ellos.</param>
    internal async Task OfferDraftsAsync(Task opening)
    {
        try
        {
            int unreadable = 0;
            var found = await Task.Run(() => DraftStore.CleanUp(out unreadable));
            if (found.Count == 0)
            {
                if (unreadable > 0) StatusText.Text = L.T("Quedó un borrador que no se puede leer: está dañado o es de otra versión. Se borrará solo.");
                return;
            }
            await opening;
            if (_leftOpen) return;
            var answer = AskAboutDrafts?.Invoke(found, unreadable) ?? DraftsWindow.Ask(this, found, unreadable);
            if (answer.Discard)
            {
                int left = await Task.Run(() => found.Count(d => !DraftFolder.Remove(d.File)));
                StatusText.Text = left == 0 ? L.T("Borradores descartados.") : L.T("Algún borrador no se pudo borrar. THOR lo intentará otra vez al abrirse.");
                return;
            }
            if (answer.Recover.Count > 0) await RecoverAsync(answer.Recover);
        }
        catch (Exception ex) when (DocumentViewModel.IsRecoverable(ex))
        {
            StatusText.Text = L.M(ex.Message);
        }
    }

    /// <summary>Abre cada documento y le repite los cambios. Lo que no se pueda se dice al final, y su borrador sigue ahí.</summary>
    internal async Task RecoverAsync(IReadOnlyList<SavedDraft> drafts)
    {
        var problems = new List<string>();
        int done = 0;
        foreach (var draft in drafts)
        {
            string name = Path.GetFileName(draft.Info.Path);
            StatusText.Text = L.F($"Recuperando «{name}»…");
            try
            {
                if (await RecoverAsync(draft) is { } partial) problems.Add($"«{name}»: {partial}");
                done++;
            }
            catch (DraftRejectedException)
            {
                problems.Add($"«{name}»: {L.T("el borrador está dañado.")}");
            }
            catch (Exception ex) when (DocumentViewModel.IsRecoverable(ex))
            {
                problems.Add($"«{name}»: {L.M(ex.Message)}");
            }
        }
        StatusText.Text = done switch
        {
            0 => L.T("No se recuperó ningún cambio."),
            1 => L.T("Se recuperaron los cambios de un documento. Revíselo y guárdelo."),
            _ => L.F($"Se recuperaron los cambios de {done} documentos. Revíselos y guárdelos."),
        };
        if (problems.Count == 0) return;
        string text = L.T("Los archivos están como antes. Esto no se pudo recuperar:") + "\n\n" + string.Join("\n\n", problems);
        if (Warn is not null) Warn(text);
        else MessageBox.Show(this, text, L.T("Recuperar cambios"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <returns>Qué faltó, o null si está todo.</returns>
    private async Task<string?> RecoverAsync(SavedDraft saved)
    {
        string path = saved.Info.Path;
        if (!await Task.Run(() => File.Exists(path))) throw new InvalidDataException(L.T("el archivo ya no está en ese lugar. Si lo movió, devuélvalo ahí y abra THOR otra vez: el borrador sigue guardado."));
        if (EveryDocument.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase)) is { HasUnsavedChanges: true })
        {
            throw new InvalidDataException(L.T("ya está abierto y con otros cambios sin guardar. Guárdelo o ciérrelo, y abra THOR otra vez."));
        }
        // Los cambios dicen «en la página 3, el objeto 12»: en otro archivo caerían en cualquier parte. Se mantiene abierto para que nadie lo cambie entre que se mira y se abre.
        await using var file = await Task.Run(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.None));
        bool same = file.Length == saved.Info.Length && await Task.Run(() => DraftStore.Hash(file.SafeFileHandle, file.Length, () => false).AsSpan().SequenceEqual(saved.Info.Sha256));
        if (!same) throw new InvalidDataException(L.T("el archivo cambió después de que THOR se cerró, y los cambios ya no calzan con él."));

        DraftContent content = null!;
        using (await Task.Run(() => DraftFile.Open(saved.File, DraftStore.Key, out content)))
        {
            // Solo se lee. No queda tomado: si THOR vuelve a caer mientras lo repite, se ofrece otra vez.
        }
        await OpenFileAsync(path);
        DocumentViewModel? Opened() => EveryDocument.FirstOrDefault(d => d.IsLoaded && string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
        for (int i = 0; i < 100 && Opened() is null && EveryDocument.Any(d => d.IsArriving); i++) await Task.Delay(100); // era una pestaña en espera, y ya se estaba abriendo
        if (Opened() is not { } doc) throw new InvalidDataException(L.T("no se pudo abrir el archivo."));

        var result = await doc.ApplyDraftAsync(content);
        doc.Draft.Replaces(saved.File);
        await Task.Run(doc.Draft.Write); // el borrador viejo se borra cuando el nuevo ya está en el disco
        UpdateToolbar();
        return result.Applied == result.Total ? null : L.F($"se recuperaron los primeros {result.Applied} cambios, pero había más. Revise el documento antes de guardarlo.");
    }
}
