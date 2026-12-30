using System.IO;
using ThorPdf.App.Drafts;
using ThorPdf.App.Engine;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Storage;

namespace ThorPdf.App.ViewModels;

/// <summary>Los cambios sin guardar que sobreviven a que THOR se cierre de golpe.</summary>
public sealed partial class DocumentViewModel
{
    private DocumentDraft? _draft;

    internal DocumentDraft Draft => _draft ??= new DocumentDraft(this);

    /// <summary>El archivo sobre el que van los cambios.</summary>
    internal DocumentDraft.SourceFile? DraftSource =>
        _sourceFile is { SafeFileHandle: { IsClosed: false } handle } file ? new DocumentDraft.SourceFile(file.Name, handle, _sourceLength) : null;

    /// <summary>
    /// Repite sobre el documento recién abierto los cambios de un borrador. Si uno no se puede repetir se detiene ahí: los que siguen contaban con él.
    /// </summary>
    internal async Task<Recovery> ApplyDraftAsync(DraftContent draft)
    {
        await _transition.WaitAsync(_lifetime.Token);
        try
        {
            if (!IsLoaded || _client is null || HasUnsavedChanges || IsEncrypted) throw new InvalidOperationException(L.T("Documento cerrado."));
            var steps = draft.Steps.TakeWhile(s => s.Type != DraftStep.More).ToList();
            if (draft.Base is { } start)
            {
                if (_sourceFile is not { } file) throw new IOException(L.T("El archivo ya no está disponible."));
                await ReplaceContentAsync(await DraftStore.DecodeAsync(start, file.SafeFileHandle, _lifetime.Token));
            }
            if (_client is not { } client) throw new InvalidOperationException(L.T("Documento cerrado."));
            var sizes = Pages.Select(p => new PageSize(p.WidthPt, p.HeightPt)).ToArray();
            int applied = 0;
            try
            {
                foreach (var step in steps)
                {
                    if (!DraftStore.Changes.Contains((MessageType)step.Type)) break;
                    var change = new ChangeStep((MessageType)step.Type, () => step.Data, step.OwnBytes + 200, step.Shared);
                    var turned = await client.ReplayAsync(change, _lifetime.Token);
                    if (turned is { } page && page.Page >= 0 && page.Page < sizes.Length) sizes[page.Page] = page.Size;
                    Changes.Add(change);
                    applied++;
                }
            }
            catch (EngineErrorException)
            {
                // El motor no lo aceptó y sigue bien: queda lo anterior.
            }
            catch (Exception ex) when (ex is EngineFaultedException or ProtocolException or TimeoutException)
            {
                // Este cambio detiene al motor. La pestaña lo dice y ofrece reabrir, con los anteriores.
            }
            ShowRepeated(sizes);
            ResetFormFields();
            _ = LoadFormFieldsAsync();
            _unsavedAnnotations += applied;
            ForgetUndo(); // cómo deshacerlos no va en el borrador
            UnsavedChanged();
            // Los cambios que no cupieron cuentan como uno que falta.
            return new Recovery(applied, steps.Count + (draft.Steps.Count > steps.Count ? 1 : 0));
        }
        finally
        {
            _transition.Release();
        }
    }
}
