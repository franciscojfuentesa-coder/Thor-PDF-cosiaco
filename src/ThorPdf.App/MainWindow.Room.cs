using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;

namespace ThorPdf.App;

/// <summary>Documentos de cientos de MB, una operación tras otra: el motor avisa que no le alcanza la memoria antes de empezar, y aquí se le da un motor nuevo.</summary>
public partial class MainWindow
{
    /// <summary>
    /// Hace un pedido que genera un PDF. Si al motor ya no le alcanza la memoria, el documento pasa con sus cambios a un motor nuevo y se pide una vez más.
    /// Si tampoco cabe ahí, el error dice qué hacer; el documento sigue abierto y con todo.
    /// </summary>
    internal async Task<T> WithRoomAsync<T>(DocumentViewModel doc, Func<RenderClient, Task<T>> job)
    {
        try
        {
            return await job(doc.Client ?? throw new InvalidOperationException(L.T("Documento cerrado.")));
        }
        catch (EngineErrorException ex) when (ex.Code == WorkerErrorCode.OutOfMemory && _sources.Count == 0)
        {
            // Con otros PDF ya elegidos para combinar no se cambia de motor: están cargados en este.
            if (!await doc.MoveToNewEngineAsync() || doc.Client is not { } fresh) throw;
            return await job(fresh);
        }
    }
}
