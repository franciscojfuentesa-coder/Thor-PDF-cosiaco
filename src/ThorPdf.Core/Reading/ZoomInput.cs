using System.Globalization;
using System.Text.RegularExpressions;

namespace ThorPdf.Core.Reading;

/// <summary>El zoom escrito a mano: «137», «137%», «137 %» o «137,5», con coma o punto en cualquier idioma.</summary>
public static partial class ZoomInput
{
    public const int Lowest = 10, Highest = 800;

    /// <summary>Los que se ofrecen en la lista.</summary>
    public static readonly int[] Usual = [50, 75, 100, 125, 150, 200, 300, 400];

    [GeneratedRegex(@"\A\s*(\d{1,4}(?:[.,]\d{1,3})?)\s*%?\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Percent();

    /// <returns>El zoom (1 es el tamaño real), o null si no es un porcentaje entre <see cref="Lowest"/> y <see cref="Highest"/>.</returns>
    public static double? Parse(string? text)
    {
        var match = Percent().Match(text ?? "");
        if (!match.Success) return null;
        double percent = Math.Round(double.Parse(match.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture), 1);
        return percent is >= Lowest and <= Highest ? percent / 100 : null;
    }

    /// <summary>Redondeado, salvo que sea justo con un decimal, como cuando se escribió así.</summary>
    public static string Show(double zoom, IFormatProvider? culture = null)
    {
        double tenths = zoom * 1000;
        bool exact = Math.Abs(tenths - Math.Round(tenths)) < 1e-6;
        return (exact ? Math.Round(tenths) / 10 : Math.Round(zoom * 100)).ToString("0.#", culture ?? CultureInfo.CurrentCulture) + " %";
    }
}
