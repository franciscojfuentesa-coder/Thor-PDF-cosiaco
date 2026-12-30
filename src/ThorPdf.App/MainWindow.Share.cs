using System.IO;
using System.Windows;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Sharing;

namespace ThorPdf.App;

/// <summary>
/// «Revisar antes de compartir»: busca lo tapado que sigue en el archivo y los datos ocultos, y hace una copia limpia, ocultada y protegida en un solo recorrido. Primero se limpia, después se oculta y al
/// final se vuelve a mirar lo que quedó: así el informe habla del archivo que se entrega, y no de un paso intermedio.
/// </summary>
public partial class MainWindow
{
    private async void Share_Click(object sender, RoutedEventArgs e) => await ReviewToShareAsync();

    private static async Task<(List<HiddenFinding> Found, List<int> Partial)> FindHiddenAsync(RenderClient engine, IReadOnlyList<int> pages, WorkReport show, CancellationToken ct)
    {
        var found = new List<HiddenFinding>();
        var partial = new List<int>();
        for (int i = 0; i < pages.Count; i++)
        {
            // Entre páginas y no a mitad de un pedido: cortarlo dejaría detenido el motor del documento abierto.
            ct.ThrowIfCancellationRequested();
            show.Say(L.F($"buscando texto e imágenes tapados: página {i + 1} de {pages.Count}"), i, pages.Count, last: false);
            var page = await engine.FindHiddenContentAsync(pages[i], CancellationToken.None);
            int room = Limits.MaxRedactAreas - found.Count;
            found.AddRange(page.Items.Take(room).Select(item => new HiddenFinding(pages[i], item)));
            if (page.Truncated || page.Items.Length > room) partial.Add(pages[i]);
        }
        return (found, partial);
    }

    internal async Task ReviewToShareAsync()
    {
        if (RedactableDocument() is not { } doc || !await ReadyToSaveAsync(doc) || doc.Client is null) return;
        if (!doc.HasFullAccess && !await UnlockAsync(doc)) return;
        if (_tool == AnnotTool.Redact) SetTool(AnnotTool.None);
        _organizing = true;
        try
        {
            var (found, partial, report) = await WorkAsync(L.T("Revisar"), L.T("revisando el documento…"), async (show, ct) =>
            {
                var (items, missed) = await FindHiddenAsync(doc.Client ?? throw new InvalidOperationException(L.T("Documento cerrado.")), [.. Enumerable.Range(0, doc.PageCount)], show, ct);
                show.Finish(L.T("buscando datos ocultos…"));
                return (items, missed, await WithRoomAsync(doc, engine => engine.InspectHiddenAsync(CancellationToken.None)));
            });
            StatusText.Text = L.T("Listo.");
            var rows = found.Select(f => new ShareItem(f)).ToList();
            var marked = doc.RedactionCount > 0 ? doc.BuildRedactRequest().Areas : [];
            var dialog = new ShareDialog(doc.Title, rows, marked.Length, partial.Count, report, doc.IsEncrypted, f => JumpTo(f.Page + 1, Math.Max(0, f.Item.Y1 - 0.15))) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            var choice = dialog.Choice;
            RedactArea[] areas = [.. marked, .. rows.Where(r => r.Hide).Select(r => ShareReview.AreaOf(r.Finding))];
            if (areas.Length > Limits.MaxRedactAreas)
            {
                MessageBox.Show(this, L.F($"Son demasiadas zonas para ocultar de una vez (máximo {Limits.MaxRedactAreas:N0})."), L.T("Revisar antes de compartir"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            ProtectRequest? protect = null;
            if (choice.Protect && (protect = ProtectDialog.Ask(this, doc.Title)) is null) return;
            if (AskTarget(doc, L.T(" - para compartir"), L.T("Guardar la copia para compartir como")) is not { } target) return;
            var result = await WorkAsync(L.T("Revisar"), L.T("limpiando y verificando el resultado…"), (show, _) => MakeShareCopyAsync(doc, choice.Clean, areas, rows, partial, protect, target, show), canCancel: false);
            bool verified = result.Verification == Verification.Complete;
            StatusText.Text = result.Verification switch
            {
                Verification.Complete => L.F($"Copia para compartir guardada: {target}"),
                Verification.Failed => L.F($"La limpieza no se completó, revise la copia: {target}"),
                _ => UnverifiedStatus(target),
            };
            if (marked.Length > 0) doc.ClearRedactions();
            if (ReportWindow.Show(this, verified ? L.T("Copia para compartir") : ReportWindow.CleaningTitle(result.Verification), target, result)) _ = OpenFileAsync(target);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = L.T("Revisión cancelada. El documento no cambió.");
        }
        catch (EngineErrorException ex) when (ex.Code == WorkerErrorCode.AssemblyNotAllowed)
        {
            TellRestricted(this, doc.Title, ex.Message);
        }
        catch (Exception ex) when (ex is EngineErrorException or EngineFaultedException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusText.Text = L.T("No se pudo crear la copia para compartir.");
            ErrorDialog.Show(this, L.T("No se pudo crear la copia para compartir."), ex);
        }
        finally
        {
            _organizing = false;
        }
    }

    /// <summary>Cada paso, en un motor propio que se cierra al terminar: con cientos de MB, dos copias en el mismo no caben. Si uno falla, no se guarda nada.</summary>
    private async Task<ProcessedDocument> MakeShareCopyAsync(DocumentViewModel doc, SanitizeRequest clean, RedactArea[] areas, List<ShareItem> rows, List<int> partial, ProtectRequest? protect, string target, WorkReport show)
    {
        RenderClient? last = null; // el que hizo la última copia: es quien la compara con lo que quedó en el disco
        async Task<T> NextAsync<T>(byte[] pdf, Func<RenderClient, Task<T>> job)
        {
            var next = await RenderClient.StartAsync(probeDirectory: null, CancellationToken.None);
            try
            {
                await next.OpenAsync(pdf, null, CancellationToken.None);
                var made = await job(next);
                if (last is not null) await last.DisposeAsync();
                (last, next) = (next, null!);
                return made;
            }
            finally
            {
                if (next is not null) await next.DisposeAsync();
            }
        }

        try
        {
            ProcessedDocument cleaned;
            if (doc.IsEncrypted)
            {
                byte[] open = await WithRoomAsync(doc, engine => engine.RemoveProtectionAsync(CancellationToken.None));
                cleaned = await NextAsync(open, engine => engine.SanitizeAsync(clean, CancellationToken.None));
            }
            else
            {
                cleaned = await WithRoomAsync(doc, engine => engine.SanitizeAsync(clean, CancellationToken.None));
            }
            byte[] pdf = cleaned.Pdf;
            cleaned = cleaned with { Pdf = [] };

            ProcessedDocument? redacted = null;
            if (areas.Length > 0)
            {
                show.Finish(L.T("ocultando y comprobando la copia…"));
                redacted = await NextAsync(pdf, engine => engine.RedactAsync(new RedactRequest(areas), CancellationToken.None));
                pdf = redacted.Pdf;
                redacted = redacted with { Pdf = [] };
            }

            // Se mira otra vez cada página en que había algo.
            int[] again = [.. rows.Select(r => r.Finding.Page).Concat(areas.Select(a => a.PageIndex)).Distinct().Order()];
            List<HiddenFinding> after = [];
            List<int> missed = [];
            if (again.Length > 0)
            {
                await using var check = await RenderClient.StartAsync(probeDirectory: null, CancellationToken.None);
                await check.OpenAsync(pdf, null, CancellationToken.None);
                (after, missed) = await FindHiddenAsync(check, again, show, CancellationToken.None);
            }
            if (protect is not null)
            {
                show.Finish(L.T("protegiendo la copia…"));
                pdf = await NextAsync(pdf, engine => engine.ProtectAsync(protect, CancellationToken.None));
            }
            show.Finish(L.T("guardando y comprobando la copia…"));
            await WriteAtomicAsync(target, pdf, last ?? doc.Client, doc);
            return ShareReview.Report([], cleaned, redacted, [.. rows.Select(r => (r.Finding, r.Hide))], after, clean.RemoveComments, [.. partial.Concat(missed).Distinct().Order()],
                protect is not null, doc.IsEncrypted && protect is null);
        }
        finally
        {
            if (last is not null) await last.DisposeAsync();
        }
    }
}
