using System.Reflection;
using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: Xunit.TestFramework("ThorPdf.App.Tests.TestOrder", "ThorPdf.App.Tests")]

namespace ThorPdf.App.Tests;

/// <summary>
/// Las mismas pruebas, y con THOR_ORDEN=inverso, empezando por la última. Sirve para encontrar las que dependen de lo que hizo otra antes: con un solo orden, siempre el mismo, no se notan.
/// </summary>
public sealed class TestOrder(IMessageSink messages) : XunitTestFramework(messages)
{
    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName assembly) => new Executor(assembly, SourceInformationProvider, DiagnosticMessageSink);

    private sealed class Executor(AssemblyName assembly, ISourceInformationProvider sources, IMessageSink diagnostics) : XunitTestFrameworkExecutor(assembly, sources, diagnostics)
    {
        protected override void RunTestCases(IEnumerable<IXunitTestCase> testCases, IMessageSink execution, ITestFrameworkExecutionOptions options) =>
            base.RunTestCases(Environment.GetEnvironmentVariable("THOR_ORDEN") == "inverso" ? [.. testCases.Reverse()] : testCases, execution, options);
    }
}
