using ThorPdf.Core.Comparison;

namespace ThorPdf.App;

/// <summary>El resultado dicho en palabras. Nunca «son iguales» si algo quedó sin comparar.</summary>
internal static class ComparisonWords
{
    public static string Summary(ComparisonResult r)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Old.Words.Count == 0 && r.New.Words.Count == 0) return L.T("Ninguno de los dos documentos tiene texto que se pueda comparar.");
        if (r.Unrelated) return L.F($"Casi no tienen texto en común: no parecen versiones del mismo documento. {r.Changes.Count} cambios.");
        if (r.Changes.Count == 0) return r.Complete ? L.T("El texto es igual.") : L.T("No hay diferencias en el texto que se pudo comparar.");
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
        string total = r.Changes.Count == 1 ? L.T("1 cambio") : L.F($"{r.Changes.Count} cambios");
        return $"{total}: {string.Join(" · ", parts)}";
    }

    public static string Notes(ComparisonResult r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var notes = new List<string>();
        Silent(r.Old, L.T("anterior"));
        Silent(r.New, L.T("nuevo"));
        if (r.Old.RecognizedPages + r.New.RecognizedPages > 0) notes.Add(L.T("Hay páginas escaneadas con texto reconocido (OCR): sus errores pueden parecer cambios."));
        if (r.Old.Hidden + r.New.Hidden > 0) notes.Add(L.T("Hay texto que está en el archivo pero no se ve en la página: no se comparó."));
        if (r.Old.Truncated || r.New.Truncated) notes.Add(L.T("Hay más texto del que se puede leer: una parte no se comparó."));
        notes.Add(L.T("Se compara solo el texto, no las imágenes ni el formato."));
        return string.Join(" ", notes);

        void Silent(ComparedText text, string which)
        {
            if (text.PagesWithoutText.Count == 0) return;
            string pages = string.Join(", ", text.PagesWithoutText.Take(8).Select(p => p + 1)) + (text.PagesWithoutText.Count > 8 ? "…" : "");
            notes.Add(L.F($"Sin comparar, por no tener texto, en el documento {which}: páginas {pages}."));
        }
    }
}
