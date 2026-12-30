using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>
/// Las pruebas con ventanas comparten la aplicación, las preferencias y el foco: van de a una. La marca no se hereda de la clase base, y al faltar en dos clases
/// nuevas, sus ventanas se mezclaron.
/// </summary>
public class TestOrderTests
{
    /// <summary>Solo reglas puras: ni ventanas, ni preferencias, ni archivos compartidos.</summary>
    private static readonly string[] Alone = [nameof(EngineMemoryPolicyTests), nameof(RenderTurnsTests), nameof(TestOrderTests)];

    [Fact]
    public void EveryClassWithWindows_RunsByItself()
    {
        var loose = typeof(TestOrderTests).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.GetMethods().Any(m => m.IsDefined(typeof(FactAttribute), true)))
            .Where(t => t.GetCustomAttributesData().All(a => a.AttributeType != typeof(CollectionAttribute)))
            .Select(t => t.Name).Order();
        Assert.Equal(Alone.Order(), loose);
    }
}
