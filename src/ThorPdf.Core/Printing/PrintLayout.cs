namespace ThorPdf.Core.Printing;

/// <summary>De qué tamaño salen las páginas y cuántas van en cada hoja.</summary>
/// <param name="Scale">1 es el tamaño real; null, el mayor que quepa en la hoja.</param>
/// <param name="PerSheet">Con más de una, siempre se ajustan a su parte de la hoja.</param>
public sealed record PrintLayout(double? Scale = null, int PerSheet = 1)
{
    public static readonly IReadOnlyList<int> PerSheetOptions = [1, 2, 4, 6, 9];

    public const double MinScale = 0.1, MaxScale = 4;

    /// <summary>1/4 de pulgada, en puntos: casi ninguna impresora imprime hasta el borde. A tamaño real no se deja, o la página quedaría corrida.</summary>
    private const double Margin = 18;

    /// <summary>Medio milímetro: una página carta en papel carta puede diferir en el redondeo, y eso no es salir cortada.</summary>
    private const double Tolerance = 1.5;

    public int SheetsFor(int pages) => (pages + PerSheet - 1) / PerSheet;

    /// <summary>Dónde va cada página de una hoja. Todo en puntos, desde la esquina superior izquierda del papel.</summary>
    /// <param name="pages">El tamaño de cada una, de pie, como se lee.</param>
    public PlacedPage[] Place(double paperWidth, double paperHeight, IReadOnlyList<(double Width, double Height)> pages)
    {
        if (pages.Count == 0) return [];
        if (PerSheet == 1) return [PlaceOne(paperWidth, paperHeight, pages[0])];

        // La división de la hoja, de pie o acostada, donde la primera página queda más grande.
        var best = (Scale: 0.0, Turned: false, Columns: 1);
        foreach (bool turned in new[] { false, true })
        {
            var (width, height) = turned ? (paperHeight, paperWidth) : (paperWidth, paperHeight);
            for (int columns = 1; columns <= PerSheet; columns++)
            {
                if (PerSheet % columns != 0) continue;
                double scale = Fit(Cell(width, height, columns, 0), pages[0]);
                if (scale > best.Scale + 1e-9) best = (scale, turned, columns);
            }
        }
        var placed = new PlacedPage[Math.Min(PerSheet, pages.Count)];
        for (int i = 0; i < placed.Length; i++)
        {
            var (width, height) = best.Turned ? (paperHeight, paperWidth) : (paperWidth, paperHeight);
            var cell = Cell(width, height, best.Columns, i);
            double scale = Fit(cell, pages[i]), w = pages[i].Width * scale, h = pages[i].Height * scale;
            double x = cell.X + (cell.Width - w) / 2, y = cell.Y + (cell.Height - h) / 2;
            // Acostada: la hoja se arma derecha y se gira entera un cuarto de vuelta, y así se leen en orden al darla vuelta.
            placed[i] = best.Turned ? new PlacedPage(1, paperWidth - y - h, x, h, w, false) : new PlacedPage(0, x, y, w, h, false);
        }
        return placed;
    }

    private PlacedPage PlaceOne(double paperWidth, double paperHeight, (double Width, double Height) page)
    {
        bool turn = page.Width > page.Height != paperWidth > paperHeight;
        // A un tamaño fijo solo se gira si derecha no cabe: una etiqueta no tiene por qué salir de lado.
        if (Scale is { } wanted && page.Width * wanted <= paperWidth + Tolerance && page.Height * wanted <= paperHeight + Tolerance) turn = false;
        var (width, height) = turn ? (page.Height, page.Width) : page;
        double scale = Scale ?? Math.Min(Math.Max(1, paperWidth - 2 * Margin) / width, Math.Max(1, paperHeight - 2 * Margin) / height);
        (width, height) = (width * scale, height * scale);
        return new PlacedPage(turn ? 1 : 0, (paperWidth - width) / 2, (paperHeight - height) / 2, width, height, width > paperWidth + Tolerance || height > paperHeight + Tolerance);
    }

    private (double X, double Y, double Width, double Height) Cell(double width, double height, int columns, int index)
    {
        int rows = PerSheet / columns;
        const double gap = 9;
        double w = Math.Max(1, (width - 2 * Margin - (columns - 1) * gap) / columns), h = Math.Max(1, (height - 2 * Margin - (rows - 1) * gap) / rows);
        return (Margin + index % columns * (w + gap), Margin + index / columns * (h + gap), w, h);
    }

    private static double Fit((double X, double Y, double Width, double Height) cell, (double Width, double Height) page) => Math.Min(cell.Width / page.Width, cell.Height / page.Height);
}

/// <param name="Rotation">Cuartos de vuelta, como el reloj.</param>
/// <param name="Cut">No cabe en el papel: sale cortada.</param>
public readonly record struct PlacedPage(int Rotation, double X, double Y, double Width, double Height, bool Cut);
