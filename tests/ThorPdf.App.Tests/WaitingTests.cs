using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>Una espera que se agota debe servir para averiguar por qué.</summary>
[Collection("Preferencias")]
public sealed class WaitingTests
{
    [Fact]
    public void AWaitThatRunsOut_TellsHowTheMachineWas()
    {
        string told = "";
        WpfThread.Run(() => told = Assert.Throws<TimeoutException>(() => WpfThread.Wait(new TaskCompletionSource().Task, seconds: 1)).Message);
        Assert.StartsWith("Una operación no terminó.", told, StringComparison.Ordinal);
        Assert.Matches(@"procesador al \d+ %; memoria libre [1-9]\d* de [1-9]\d* MB, con el archivo de paginación \d+ de [1-9]\d* MB; la ventana atendió [1-9]\d* veces", told);
    }
}
