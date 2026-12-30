using ThorPdf.Core.Comparison;

namespace ThorPdf.App;

/// <summary>El resultado dicho en palabras. Nunca «son iguales» si algo quedó sin comparar.</summary>
internal static class ComparisonWords
{
    public static string Summary(ComparisonResult r)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Old.Words.Count == 0 && r.New.Words.Count == 0 && r.Changes.Count == 0 && r.Ignored + r.IgnoredDoubtful == 0 && r.Figures is null or { Old: 0, New: 0 } && Empty(r))
            return L.T("Ninguno de los dos documentos tiene texto que se pueda comparar.");
        if (r.Unrelated) return L.F($"Casi no tienen texto en común: no parecen versiones del mismo documento. {r.Changes.Count} cambios.");
        // Lo que se ignoró se cuenta siempre, y con algo ignorado nunca se dice que es igual.
        string ignored = r.Ignored switch { 0 => "", 1 => " " + L.T("Se ignoró 1 cambio en encabezados o pies."), _ => " " + L.F($"Se ignoraron {r.Ignored} cambios en encabezados o pies.") };
        ignored += r.IgnoredDoubtful switch { 0 => "", 1 => " " + L.T("Se ignoró 1 cambio dudoso."), _ => " " + L.F($"Se ignoraron {r.IgnoredDoubtful} cambios dudosos.") };
        if (r.Changes.Count == 0) return Same(r) + ignored;
        var parts = new List<string>();
        void Add(string one, string many, params ChangeKind[] kinds)
        {
            int n = kinds.Sum(r.Count);
            if (n > 0) parts.Add(n == 1 ? one : string.Format(System.Globalization.CultureInfo.CurrentCulture, many, n));
        }
        Add(L.T("1 texto modificado"), L.T("{0} textos modificados"), ChangeKind.Modified);
        Add(L.T("1 agregado"), L.T("{0} agregados"), ChangeKind.Added);
        Add(L.T("1 eliminado"), L.T("{0} eliminados"), ChangeKind.Removed);
        Add(L.T("1 cambió de lugar"), L.T("{0} cambiaron de lugar"), ChangeKind.Moved);
        Add(L.T("1 página agregada"), L.T("{0} páginas agregadas"), ChangeKind.PageAdded);
        Add(L.T("1 página eliminada"), L.T("{0} páginas eliminadas"), ChangeKind.PageRemoved);
        Add(L.T("1 página movida"), L.T("{0} páginas movidas"), ChangeKind.PageMoved);
        Add(L.T("1 encabezado o pie"), L.T("{0} encabezados o pies"), ChangeKind.Running);
        Add(L.T("1 imagen cambiada"), L.T("{0} imágenes cambiadas"), ChangeKind.FigureModified);
        Add(L.T("1 imagen agregada"), L.T("{0} imágenes agregadas"), ChangeKind.FigureAdded);
        Add(L.T("1 imagen eliminada"), L.T("{0} imágenes eliminadas"), ChangeKind.FigureRemoved);
        Add(L.T("1 imagen en otro lugar"), L.T("{0} imágenes en otro lugar"), ChangeKind.FigureMoved);
        string total = r.Changes.Count == 1 ? L.T("1 cambio") : L.F($"{r.Changes.Count} cambios");
        return $"{total}: {string.Join(" · ", parts)}" + (ignored.Length > 0 ? "." + ignored : "");
    }

    private static bool Empty(ComparisonResult r) => r.Old.Running.Count == 0 && r.New.Running.Count == 0;

    private static string Same(ComparisonResult r)
    {
        int left = r.Ignored + r.IgnoredDoubtful;
        bool text = r.Complete && left == 0;
        if (r.Figures is not { } figures) return text ? L.T("El texto es igual.") : left > 0 && r.Complete ? L.T("No hay más diferencias en el texto.") : L.T("No hay diferencias en el texto que se pudo comparar.");
        bool pictures = figures is { Nearly: 0, Undrawn: 0 } && !r.Old.FiguresTruncated && !r.New.FiguresTruncated;
        if (text && figures is { Old: 0, New: 0 }) return L.T("El texto es igual, y no hay imágenes.");
        return text && pictures ? L.T("El texto y las imágenes son iguales.") : L.T("No se ven diferencias en el texto ni en las imágenes que se pudieron comparar.");
    }

    public static string Notes(ComparisonResult r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var notes = new List<string>();
        Silent(r.Old, L.T("anterior"));
        Silent(r.New, L.T("nuevo"));
        if (r.Old.RecognizedPages + r.New.RecognizedPages > 0) 
        {
            notes.Add(L.T("El resultado es aproximado: hay páginas con texto reconocido (OCR), y sus errores parecen cambios."));
            if (r.Checks is { } seen && seen.Misread + seen.Noise > 0) notes.Add(L.F($"En {seen.Misread + seen.Noise} lugares el OCR leyó otra cosa, pero las dos páginas se ven iguales: no están en la lista."));
            if (r.Changes.Any(c => c.Doubtful)) notes.Add(L.T("Los que dicen «dudoso» quizás lo sean. Revise también las cifras."));
        }
        if (r.Old.Hidden + r.New.Hidden > 0) notes.Add(L.T("Hay texto que está en el archivo pero no se ve en la página: no se comparó."));
        if (r.Old.Truncated || r.New.Truncated) notes.Add(L.T("Hay más texto del que se puede leer: una parte no se comparó."));
        if (r.Figures is not { } figures) notes.Add(L.T("Se compara solo el texto, no las imágenes ni el formato."));
        else
        {
            if (figures.Nearly == 1) notes.Add(L.T("Una imagen se ve igual, pero no lo es punto por punto: puede ser solo la manera de guardarla, o un detalle muy pequeño."));
            else if (figures.Nearly > 1) notes.Add(L.F($"{figures.Nearly} imágenes se ven iguales, pero no lo son punto por punto: puede ser solo la manera de guardarlas, o un detalle muy pequeño."));
            if (figures.Undrawn > 0) notes.Add(L.F($"No se pudieron comparar {figures.Undrawn} imágenes."));
            if (r.Old.FiguresTruncated || r.New.FiguresTruncated) notes.Add(L.F($"Hay demasiadas imágenes: se compararon las primeras {ComparedText.MaxFigures}."));
            if (figures.Scanned > 0 || r.Checks is not null) notes.Add(L.T("Las imágenes de un documento se buscaron en la foto de la misma página del otro."));
            else if (r.Old.RecognizedPages + r.New.RecognizedPages > 0) notes.Add(L.T("De las páginas con texto reconocido se compara el texto, no la foto."));
            notes.Add(L.T("Las imágenes se comparan por cómo se ven. No se compara el formato."));
        }
        return string.Join(" ", notes);

        void Silent(ComparedText text, string which)
        {
            if (text.PagesWithoutText.Count == 0) return;
            string pages = string.Join(", ", text.PagesWithoutText.Take(8).Select(p => p + 1)) + (text.PagesWithoutText.Count > 8 ? "…" : "");
            notes.Add(L.F($"Sin comparar, por no tener texto, en el documento {which}: páginas {pages}."));
        }
    }
}
