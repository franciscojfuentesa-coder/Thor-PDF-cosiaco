using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace ThorPdf.App.Printing;

/// <summary>
/// Hojas con texto corrido, para imprimirlas o guardarlas en un PDF: títulos, párrafos con sangría y el número de hoja al pie. Lo que no cabe sigue en la siguiente. Va en negro sobre blanco,
/// sin los colores del tema.
/// </summary>
/// <param name="footer">Lo que va al pie: recibe el número de la hoja y cuántas son.</param>
internal sealed class TextSheets(Size paper, Func<int, int, string> footer)
{
    private const double Margin = 56;
    private static readonly Typeface PlainFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface StrongFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private readonly double _width = Math.Max(60, paper.Width - 2 * Margin), _bottom = Math.Max(Margin + 60, paper.Height - Margin);
    private readonly List<DrawingGroup> _sheets = [];
    private DrawingContext? _dc;
    private double _y;

    private void NewSheet()
    {
        _dc?.Close();
        var sheet = new DrawingGroup();
        _sheets.Add(sheet);
        _dc = sheet.Open();
        _y = Margin;
    }

    /// <summary>Deja un espacio antes de lo que sigue.</summary>
    public void Space(double height) => _y += height;

    /// <param name="keepBelow">Cuánto lugar debe quedar debajo: así un encabezado no queda solo al pie.</param>
    public void Write(string text, double size, bool strong = false, double indent = 0, double keepBelow = 0)
    {
        if (_dc is null) NewSheet();
        var face = strong ? StrongFace : PlainFace;
        text = text.ReplaceLineEndings("\n");
        double room = _width - indent;
        if (_y + size * 1.4 + keepBelow > _bottom) NewSheet();
        while (text.Length > 0)
        {
            int fits = Fits(text, face, size, room, _bottom - _y);
            if (fits == 0)
            {
                if (_y <= Margin) return; // un papel donde no cabe ni un renglón
                NewSheet();
                continue;
            }
            var part = Text(text[..fits], face, size, room);
            _dc!.DrawText(part, new Point(Margin + indent, _y));
            _y += part.Height + 2;
            text = text[fits..].TrimStart(' ', '\n');
            if (text.Length > 0) NewSheet();
        }
    }

    /// <summary>Las hojas con su pie. Ninguna si no se escribió nada.</summary>
    public List<Drawing> Finish()
    {
        _dc?.Close();
        _dc = null;
        for (int i = 0; i < _sheets.Count; i++)
        {
            using var foot = _sheets[i].Append();
            var number = Text(footer(i + 1, _sheets.Count), PlainFace, 10, _width);
            foot.DrawText(number, new Point(paper.Width - Margin - number.Width, _bottom + 14));
        }
        foreach (var sheet in _sheets) sheet.Freeze();
        return [.. _sheets];
    }

    /// <summary>Cuántas letras caben en ese alto, cortando entre palabras si se puede.</summary>
    private static int Fits(string text, Typeface face, double size, double width, double height)
    {
        // De una vez no se mide más de lo que cabría en una hoja: un comentario puede tener 100.000 letras.
        int high = Math.Min(text.Length, 12_000), low = 0;
        if (high == text.Length && Text(text, face, size, width).Height <= height) return text.Length;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (Text(text[..middle], face, size, width).Height <= height) low = middle;
            else high = middle - 1;
        }
        int space = low == 0 ? -1 : text.LastIndexOfAny([' ', '\n'], low - 1);
        int cut = space > low / 2 ? space + 1 : low;
        return cut > 0 && cut < text.Length && char.IsHighSurrogate(text[cut - 1]) ? cut - 1 : cut;
    }

    private static FormattedText Text(string text, Typeface face, double size, double width) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, Brushes.Black, 1) { MaxTextWidth = width };
}
