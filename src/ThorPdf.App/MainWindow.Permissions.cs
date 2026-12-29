using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ThorPdf.App.ViewModels;
using ThorPdf.Core;

namespace ThorPdf.App;

/// <summary>
/// Restricciones que puso el autor al proteger el PDF. El motor las hace cumplir; aquí se avisa antes, en lenguaje común y con la salida que existe: la contraseña de
/// permisos. Ver, buscar, seleccionar y traducir en pantalla son leer, y se permiten siempre.
/// </summary>
public partial class MainWindow
{
    private bool MayCopy(DocumentViewModel doc)
    {
        if (doc.CanCopy) return true;
        StatusText.Text = L.T("No se copió: el autor de este PDF no permite copiar su contenido.");
        string why = L.T("El autor de este PDF no permite copiar su contenido.\n\nSi tiene la contraseña de permisos, guarde una copia sin protección (Proteger → Quitar contraseña) y copie desde ella.");
        if (Converted is { } told) told(why);
        else MessageBox.Show(this, why, doc.Title, MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    /// <summary>
    /// Los cuadros de solo lectura muestran texto del documento (la traducción) y Windows deja copiarlo o arrastrarlo a otro programa por su cuenta. Donde la persona
    /// escribe, en cambio, puede copiar lo suyo.
    /// </summary>
    private void RestrictedText_Copying(object sender, DataObjectCopyingEventArgs e)
    {
        if (Current is not { CanCopy: false } || e.OriginalSource is not TextBoxBase { IsReadOnly: true }) return;
        e.CancelCommand();
        StatusText.Text = L.T("No se copió: el autor de este PDF no permite copiar su contenido.");
    }
}
