using System.IO;
using System.Windows;
using Microsoft.Win32;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core;

namespace ThorPdf.App;

/// <summary>Llevarse los comentarios a otro programa: Excel, CSV o un PDF aparte. El documento no cambia.</summary>
public partial class MainWindow
{
    private async void ExportComments_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { IsLoaded: true } doc || _organizing || !MayCopy(doc) || !await ReadyToSaveAsync(doc)) return;
        var save = new SaveFileDialog
        {
            Title = L.T("Exportar comentarios"),
            Filter = L.T("Libro de Excel (*.xlsx)|*.xlsx") + "|" + L.T("Valores separados (*.csv)|*.csv") + "|" + L.T("Documento PDF (*.pdf)|*.pdf"),
            FileName = SafeFileName(L.F($"Comentarios de {Path.GetFileNameWithoutExtension(doc.Title)}")) + ".xlsx",
            InitialDirectory = Path.GetDirectoryName(doc.FilePath),
        };
        if (save.ShowDialog(this) == true) await ExportCommentsAsync(doc, Path.GetFullPath(save.FileName));
    }

    /// <summary>Guarda todos los comentarios, también los que el panel no muestra por el filtro o la búsqueda.</summary>
    /// <returns>True si el archivo quedó guardado.</returns>
    internal async Task<bool> ExportCommentsAsync(DocumentViewModel doc, string target)
    {
        if (_organizing || !MayCopy(doc) || !MayReplace(doc, target, this)) return false;
        string title = L.T("Exportar comentarios");
        _organizing = true;
        try
        {
            var format = CommentExport.FormatOf(target);
            var paper = format == CommentFormat.Pdf ? PaperOf(new System.Windows.Controls.PrintDialog()) : default; // la hoja que usa su impresora: carta o A4
            byte[]? made = await WorkAsync(title, L.T("leyendo los comentarios…"), async (show, ct) =>
            {
                var threads = await doc.ListAllCommentsAsync(ct);
                if (threads.Count == 0) return null;
                show.Say(L.T("armando el archivo…"));
                return await Task.Run(() => CommentExport.Write(format, threads, doc.Title, paper, ct), ct);
            }, inMemory: true);
            if (made is null)
            {
                Explain(L.T("Este documento no tiene comentarios."));
                return false;
            }
            StatusText.Text = L.F($"Guardando {Path.GetFileName(target)}…");
            await WriteFileAtomicAsync(target, made);
            ShowDone(L.F($"Comentarios guardados: {target}"));
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = L.T("Exportación cancelada: no se guardó nada.");
            return false;
        }
        catch (TooManyCommentsException)
        {
            Explain(L.F($"El documento tiene más de {Limits.MaxListedAnnotations} comentarios. No se guardó nada, para no entregarle una lista incompleta."));
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EngineErrorException or EngineFaultedException or ObjectDisposedException or TimeoutException or NotSupportedException or OutOfMemoryException)
        {
            StatusText.Text = L.T("No se exportaron los comentarios.");
            if (Converted is { } told) told(L.M(ex.Message));
            else ErrorDialog.Show(this, L.T("No se pudieron exportar los comentarios."), ex);
            return false;
        }
        finally
        {
            _organizing = false;
        }

        void Explain(string why)
        {
            StatusText.Text = why;
            if (Converted is { } told) told(why);
            else MessageBox.Show(this, why, title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
