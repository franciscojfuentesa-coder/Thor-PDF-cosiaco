using System.Globalization;
using System.Text;

namespace ThorPdf.Core.Comparison;

/// <summary>
/// Reconoce las diferencias que un OCR deja por sí solo: una viñeta leída como «*», una tilde que faltó, «rn» por «m». Sirve para señalarlas como dudosas, nunca para callarlas. Una cifra
/// distinta no es dudosa: en un contrato, «3.753» y «3.153» importan más que cien viñetas.
/// </summary>
public static class Misreading
{
    /// <summary>Signos que cambian lo que se lee: aunque el OCR los confunda, se muestran como un cambio cualquiera.</summary>
    private const string Meaningful = "%$€£¥<>≤≥=≠±";

    private const string Bullets = "•·∙‣◦▪■●○*-–—";

    /// <param name="old">El texto en un documento, sin espacios; vacío si ahí no está.</param>
    /// <param name="new">Lo mismo en el otro.</param>
    public static bool MayBe(string old, string @new)
    {
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(@new);
        bool digits = old.Any(char.IsDigit) || @new.Any(char.IsDigit);
        if (digits) return old.Length > 0 && @new.Length > 0 && Fold(old, marks: true) == Fold(@new, marks: true);
        string x = Fold(old, marks: false), y = Fold(@new, marks: false);
        if (x.Length > 0 || y.Length > 0) return x == y || (IsBullet(old) && y.Length == 1 && @new.Length == 1) || (IsBullet(@new) && x.Length == 1 && old.Length == 1);
        return old.Length <= 3 && @new.Length <= 3; // solo signos sueltos
    }

    private static bool IsBullet(string text) => text.Length == 1 && Bullets.Contains(text[0], StringComparison.Ordinal);

    /// <summary>Lo que queda al quitar lo que un OCR suele confundir.</summary>
    /// <param name="marks">Conservar los signos: junto a una cifra, un punto o un guion la cambian.</param>
    private static string Fold(string text, bool marks)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in Decompose(text))
        {
            if (char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark) continue;
            char low = char.ToLowerInvariant(c);
            if (low is 'l' or 'i' or 'ı') sb.Append('i');
            else if (!marks && low is '|' or '!') sb.Append('i');
            else if (char.IsLetterOrDigit(low) || marks || Meaningful.Contains(low, StringComparison.Ordinal)) sb.Append(low);
        }
        // «cl» quedó como «ci».
        return sb.Replace("rn", "m").Replace("vv", "w").Replace("ci", "d").ToString();
    }

    private static string Decompose(string text)
    {
        try { return text.Normalize(NormalizationForm.FormD); }
        catch (ArgumentException) { return text; } // medias letras de un PDF dañado
    }
}
