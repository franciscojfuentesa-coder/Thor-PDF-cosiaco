using System.Diagnostics;
using ThorPdf.App.Engine;
using ThorPdf.Sandbox;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>Si el motor se cierra solo, el error dice con qué código: sin eso no se distinguía la falta de memoria de una falla del programa.</summary>
[Collection("Preferencias")] // no a la vez que otras pruebas con motores
public sealed class EngineExitTests
{
    [Fact]
    public async Task WhenTheEngineStops_TheErrorSaysItsExitCode()
    {
        await using var client = await RenderClient.StartAsync(probeDirectory: null, default);
        using (var engine = Process.GetProcessById(client.ProcessId))
        {
            engine.Kill(); // termina con -1
            engine.WaitForExit();
        }
        var error = await Assert.ThrowsAsync<EngineFaultedException>(() => client.ListFormFieldsAsync(default));
        Assert.Equal(0xFFFFFFFF, error.ExitCode);
        Assert.Contains("0xFFFFFFFF", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0xC0000017, "memoria")]
    [InlineData(0xC000012D, "memoria")]
    [InlineData(0xE0000008, "memoria")]
    [InlineData(0xC0000005, "violación de acceso")]
    [InlineData(0xC0000374, "corrupción del heap")]
    [InlineData(0xE0434352, "excepción .NET no controlada")]
    [InlineData(0xC0001234, "0xC0001234")]
    public void EveryKindOfEnding_IsToldApart(uint code, string expected) =>
        Assert.Contains(expected, SandboxedProcess.DescribeExitCode(code), StringComparison.Ordinal);
}
