using System.Runtime.InteropServices;
using ThorPdf.Core;

namespace ThorPdf.Worker;

/// <summary>Lo que qpdf encuentra en la estructura del documento (antes y después de limpiar).</summary>
internal sealed record StructureReport(
    bool HasXmp, int PrivateData, int FilledFields, int Signatures, int Layers, int HiddenLayers, int[] LayerPages,
    bool HasXfa, int Warnings, bool HasInfo, bool HasJavaScript, bool HasEmbeddedFiles, bool HasForm, int MaxDepthHits, ObjectScan Objects)
{
    public bool HasOutline { get; init; }
    public bool HasStructure { get; init; }

    /// <summary>Datos escritos en casillas de las páginas que el formulario no nombra.</summary>
    public int LooseValues { get; init; }

    /// <summary>Falso si no se pudo seguir todo lo que usan las páginas: puede haber capas sin detectar.</summary>
    public bool LayersComplete { get; init; } = true;
}

/// <summary>
/// Lo que aparece al mirar todos los objetos del archivo, estén donde estén: los adjuntos y los metadatos no cuelgan solo de los lugares
/// habituales (una factura electrónica va en /AF, una foto lleva sus propios metadatos).
/// </summary>
/// <param name="Complete">Falso si quedó algo sin mirar: demasiados objetos, o uno anidado a demasiada profundidad.</param>
/// <param name="Comments">Comentarios de cualquier clase, también los que ninguna página muestra. No cuentan los campos ni los enlaces.</param>
/// <param name="Layers">Definiciones de capas, y contenido que pertenece a una.</param>
internal sealed record ObjectScan(int Metadata, int PrivateData, int EmbeddedFiles, int Scripts, int Comments, int Layers, bool Complete);

internal sealed partial class PdfEngine
{
    private const int MaxFieldDepth = 32;

    /// <summary>Objetos que se miran uno por uno. Con más, el informe dice que no se revisaron todos.</summary>
    private const int MaxScannedObjects = 1_000_000;

    /// <summary>
    /// Recorre el catálogo, las páginas y el formulario con qpdf. Cuenta lo que la limpieza puede quitar y lo que el
    /// usuario debe saber (firmas, capas ocultas, avisos de estructura). Nunca modifica el documento.
    /// </summary>
    private static StructureReport InspectStructure(NativeBuffer pdf, int maxObjects = MaxScannedObjects)
    {
        IntPtr q = QpdfNative.qpdf_init();
        try
        {
            QpdfNative.qpdf_silence_errors(q);
            Check(q, QpdfNative.qpdf_read_memory(q, Z("documento"), pdf.Pointer, pdf.Length, null), "leer el documento");
            var c = new QpdfCleaner(q);
            uint root = QpdfNative.qpdf_get_root(q);

            bool hasXmp = c.Has(root, "/Metadata");
            int privateData = c.Has(root, "/PieceInfo") ? 1 : 0;

            int layers = 0, hidden = 0;
            if (c.Has(root, "/OCProperties"))
            {
                uint ocp = c.Get(root, "/OCProperties");
                layers = c.Count(c.Get(ocp, "/OCGs"));
                hidden = c.HiddenLayers(ocp, layers);
            }

            bool hasForm = c.Has(root, "/AcroForm"), hasXfa = false;
            int filled = 0, signatures = 0, depthHits = 0;
            if (hasForm)
            {
                uint form = c.Get(root, "/AcroForm");
                hasXfa = c.Has(form, "/XFA");
                if (c.Has(form, "/Fields")) c.CountFields(c.Get(form, "/Fields"), null, 0, ref filled, ref signatures, ref depthHits);
            }

            bool js = false, embedded = false;
            if (c.Has(root, "/Names"))
            {
                uint names = c.Get(root, "/Names");
                js = c.Has(names, "/JavaScript");
                embedded = c.Has(names, "/EmbeddedFiles");
            }

            var layerPages = new List<int>();
            bool layered = c.Has(root, "/OCProperties"), hasOutline = c.Has(root, "/Outlines"), hasStructure = c.Has(root, "/StructTreeRoot");
            int loose = 0, pages = QpdfNative.qpdf_get_num_pages(q);
            for (int i = 0; i < pages; i++)
            {
                uint page = QpdfNative.qpdf_get_page_n(q, (UIntPtr)i);
                if (c.Has(page, "/PieceInfo")) privateData++;
                if (layered && c.PageUsesLayers(page)) layerPages.Add(i);
                loose += c.ValuesOn(page);
            }

            var objects = c.ScanObjects(maxObjects);

            int warnings = 0;
            while (QpdfNative.qpdf_more_warnings(q) != 0 && warnings < 10_000)
            {
                _ = QpdfNative.qpdf_next_warning(q);
                warnings++;
            }
            QpdfNative.qpdf_oh_release_all(q);
            return new StructureReport(hasXmp, privateData, filled, signatures, layers, hidden, [.. layerPages], hasXfa, warnings, c.Has(QpdfNative.qpdf_get_trailer(q), "/Info"), js, embedded,
                hasForm, depthHits, objects) { HasOutline = hasOutline, HasStructure = hasStructure, LooseValues = loose, LayersComplete = c.LayersComplete };
        }
        finally
        {
            QpdfNative.qpdf_cleanup(ref q);
        }
    }

    /// <summary>Recorridos de lectura sobre objetos de qpdf (se suman a <see cref="QpdfCleaner"/>).</summary>
    private sealed partial class QpdfCleaner
    {
        public int Count(uint array) => QpdfNative.qpdf_oh_is_array(q, array) != 0 ? QpdfNative.qpdf_oh_get_array_n_items(q, array) : 0;

        private const int MaxKeys = 10_000;

        /// <summary>Claves de un diccionario (se copian antes de usarlas: el iterador de qpdf es único).</summary>
        public List<string> Keys(uint dict)
        {
            var keys = new List<string>();
            if (QpdfNative.qpdf_oh_is_dictionary(q, dict) == 0) return keys;
            QpdfNative.qpdf_oh_begin_dict_key_iter(q, dict);
            while (QpdfNative.qpdf_oh_dict_more_keys(q) != 0 && keys.Count < MaxKeys)
            {
                if (Marshal.PtrToStringUTF8(QpdfNative.qpdf_oh_dict_next_key(q)) is { } key) keys.Add(key);
            }
            return keys;
        }

        /// <summary>Capas ocultas al abrir: las apagadas o, si todas parten apagadas, las que nadie enciende.</summary>
        public int HiddenLayers(uint properties, int layers)
        {
            if (!Has(properties, "/D")) return 0;
            uint initial = Get(properties, "/D");
            int count = IsName(Get(initial, "/BaseState"), "/OFF") ? layers - Count(Get(initial, "/ON")) : Count(Get(initial, "/OFF"));
            return Math.Clamp(count, 0, layers);
        }

        /// <summary>Recorre los objetos numerados del archivo. La acción recibe el diccionario de cada uno (también el de los flujos).</summary>
        /// <returns>Falso si no se recorrieron todos.</returns>
        public bool ForEachObject(Action<uint> action, int maxObjects = MaxScannedObjects)
        {
            uint size = Get(QpdfNative.qpdf_get_trailer(q), "/Size");
            int last = QpdfNative.qpdf_oh_get_int_value_as_int(q, size) - 1;
            for (int id = 1; id <= Math.Min(last, maxObjects); id++)
            {
                uint oh = QpdfNative.qpdf_get_object_by_id(q, id, 0);
                bool stream = QpdfNative.qpdf_oh_is_stream(q, oh) != 0;
                uint dictionary = stream ? QpdfNative.qpdf_oh_get_dict(q, oh) : oh;
                if (QpdfNative.qpdf_oh_is_dictionary(q, dictionary) != 0) action(dictionary);
                if (stream) QpdfNative.qpdf_oh_release(q, dictionary);
                QpdfNative.qpdf_oh_release(q, oh);
            }
            return last >= 1 && last <= maxObjects; // sin un total creíble no se puede decir que se miraron todos
        }

        /// <summary>Lo que se busca, tal como qpdf lo escribe. Sirve para no recorrer por dentro los objetos que no lo tienen.</summary>
        private static readonly byte[][] Traces = ["/Metadata"u8.ToArray(), "/PieceInfo"u8.ToArray(), "/EF"u8.ToArray(), "/EmbeddedFile"u8.ToArray(), "/J"u8.ToArray(), "/Rect"u8.ToArray(), "/OC"u8.ToArray()];

        public ObjectScan ScanObjects(int maxObjects)
        {
            int metadata = 0, privateData = 0, files = 0, specs = 0, scripts = 0, comments = 0, layers = 0;
            bool deep = false;
            // Un dato puede ir dentro de otro objeto, sin número propio: también se mira ahí.
            void Look(uint o, int depth)
            {
                if (depth > MaxFieldDepth) { deep = true; return; }
                if (QpdfNative.qpdf_oh_is_array(q, o) != 0)
                {
                    for (int i = 0, n = QpdfNative.qpdf_oh_get_array_n_items(q, o); i < n; i++) Inside(QpdfNative.qpdf_oh_get_array_item(q, o, i), depth);
                    return;
                }
                if (Has(o, "/Metadata") && (depth == 0 || IsXmp(Get(o, "/Metadata")))) metadata++;
                if (Has(o, "/PieceInfo") && depth == 0) privateData++;
                if (IsFileSpec(o)) specs++;
                if ((Has(o, "/S") && Has(o, "/JS")) || (Has(o, "/S") && IsName(Get(o, "/S"), "/JavaScript"))) scripts++;
                if (Has(o, "/Type") && IsName(Get(o, "/Type"), "/EmbeddedFile")) files++;
                if (IsComment(o)) comments++;
                if (Has(o, "/OC") && depth == 0 || Has(o, "/Type") && Get(o, "/Type") is var type && (IsName(type, "/OCG") || IsName(type, "/OCMD"))) layers++;
                var keys = Keys(o);
                if (keys.Count >= MaxKeys) deep = true;
                foreach (string key in keys) Inside(Get(o, key), depth);
            }
            void Inside(uint child, int depth)
            {
                bool container = QpdfNative.qpdf_oh_is_dictionary(q, child) != 0 || QpdfNative.qpdf_oh_is_array(q, child) != 0;
                if (container && QpdfNative.qpdf_oh_is_indirect(q, child) == 0) Look(child, depth + 1); // los numerados tienen su propio turno
                QpdfNative.qpdf_oh_release(q, child);
            }
            bool complete = ForEachObject(o =>
            {
                if (HasTrace(o)) Look(o, 0);
            }, maxObjects);
            return new ObjectScan(metadata, privateData, Math.Max(files, specs), scripts, comments, layers, complete && !deep);
        }

        private unsafe bool HasTrace(uint o)
        {
            var text = MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)QpdfNative.qpdf_oh_unparse_resolved(q, o));
            foreach (byte[] trace in Traces)
            {
                if (text.IndexOf(trace) >= 0) return true;
            }
            return false;
        }

        /// <summary>/EF con un archivo dentro: una fuente de la página también puede llamarse «EF».</summary>
        private bool IsFileSpec(uint oh)
        {
            if (!Has(oh, "/EF")) return false;
            uint files = Get(oh, "/EF");
            return new[] { "/F", "/UF", "/DOS", "/Mac", "/Unix" }.Any(k => Has(files, k));
        }

        /// <summary>Por su contenido y no solo por el nombre: una imagen de la página también puede llamarse «Metadata».</summary>
        private bool IsXmp(uint oh)
        {
            if (QpdfNative.qpdf_oh_is_stream(q, oh) == 0) return false;
            uint dictionary = QpdfNative.qpdf_oh_get_dict(q, oh);
            return IsName(Get(dictionary, "/Type"), "/Metadata") || IsName(Get(dictionary, "/Subtype"), "/XML");
        }

        /// <summary>Tipo de campo (/Tx, /Btn, /Ch, /Sig), heredado del padre si el campo no lo dice.</summary>
        public string? FieldType(uint field, string? inherited)
        {
            if (!Has(field, "/FT")) return inherited;
            uint ft = Get(field, "/FT");
            foreach (string t in new[] { "/Tx", "/Btn", "/Ch", "/Sig" })
            {
                if (IsName(ft, t)) return t;
            }
            return inherited;
        }

        /// <summary>El campo tiene algo escrito, marcado o elegido (o una firma).</summary>
        public bool HasValue(uint field)
        {
            if (!Has(field, "/V")) return false;
            uint v = Get(field, "/V");
            if (QpdfNative.qpdf_oh_is_null(q, v) != 0) return false;
            if (QpdfNative.qpdf_oh_is_string(q, v) != 0)
            {
                _ = QpdfNative.qpdf_oh_get_binary_string_value(q, v, out UIntPtr length);
                return length != UIntPtr.Zero;
            }
            if (QpdfNative.qpdf_oh_is_name(q, v) != 0) return !IsName(v, "/Off");
            if (QpdfNative.qpdf_oh_is_array(q, v) != 0) return Count(v) > 0;
            return QpdfNative.qpdf_oh_is_dictionary(q, v) != 0; // firma
        }

        public void CountFields(uint array, string? inherited, int depth, ref int filled, ref int signatures, ref int depthHits)
        {
            if (QpdfNative.qpdf_oh_is_array(q, array) == 0) return;
            if (depth > MaxFieldDepth) { depthHits++; return; }
            int count = Math.Min(Count(array), Limits.MaxFormFields * 4);
            for (int i = 0; i < count; i++)
            {
                uint field = QpdfNative.qpdf_oh_get_array_item(q, array, i);
                if (QpdfNative.qpdf_oh_is_dictionary(q, field) == 0) continue;
                string? ft = FieldType(field, inherited);
                if (HasValue(field))
                {
                    if (ft == "/Sig") signatures++;
                    else filled++;
                }
                if (Has(field, "/Kids")) CountFields(Get(field, "/Kids"), ft, depth + 1, ref filled, ref signatures, ref depthHits);
            }
        }

        /// <summary>Un comentario: anotación que no es un campo, un enlace ni la ventana emergente de otra.</summary>
        public bool IsComment(uint o)
        {
            if (!Has(o, "/Rect") || !Has(o, "/Subtype")) return false;
            uint subtype = Get(o, "/Subtype");
            return CommentTypes.Any(t => IsName(subtype, t));
        }

        private static readonly string[] CommentTypes = ["/Text", "/FreeText", "/Line", "/Square", "/Circle", "/Polygon", "/PolyLine", "/Highlight", "/Underline", "/Squiggly",
            "/StrikeOut", "/Stamp", "/Caret", "/Ink", "/FileAttachment", "/Redact", "/Sound", "/Movie"];

        /// <summary>Lo que dice o muestra un comentario. Algo que aún lo nombre, como la estructura de accesibilidad, no debe conservarlo.</summary>
        public void EmptyComment(uint o)
        {
            foreach (string key in Keys(o))
            {
                if (key is not ("/Type" or "/Subtype" or "/Rect")) Remove(o, key);
            }
            QpdfNative.qpdf_oh_replace_key(q, o, Z("/Subtype"), QpdfNative.qpdf_oh_new_name(q, Z("/Popup"))); // sin contenido ni dueño: no se ve
        }

        private HashSet<int>? _groups;
        private readonly HashSet<int> _withoutLayers = [], _withLayers = [];
        private int _steps;

        /// <summary>Tope de recursos que se siguen, por si un documento dañado los multiplica.</summary>
        private const int MaxLayerSteps = 2_000_000, MaxLayerDepth = 100;

        public bool LayersComplete { get; private set; } = true;

        /// <summary>
        /// La página usa capas: en sus recursos, propios o heredados del documento, o en sus anotaciones; en ella misma o en cualquier dibujo, trama, máscara o
        /// letra dibujada que use. Lo ya mirado no se repite: las páginas suelen compartir recursos.
        /// </summary>
        public bool PageUsesLayers(uint page) => UsesLayers(Inherited(page, "/Resources"), 0) || AnnotationsUseLayers(page);

        /// <summary>El valor de la página o, si no lo tiene, el que hereda.</summary>
        private uint Inherited(uint page, string key)
        {
            uint node = page;
            for (int depth = 0; depth < 64 && !Has(node, key) && Has(node, "/Parent"); depth++) node = Get(node, "/Parent"); // uno dañado puede apuntarse a sí mismo
            return Has(node, key) ? Get(node, key) : QpdfNative.qpdf_oh_new_null(q);
        }

        /// <summary>De unos recursos o de algo que los tenga.</summary>
        private bool UsesLayers(uint o, int depth)
        {
            int id = QpdfNative.qpdf_oh_get_object_id(q, o);
            if (id != 0)
            {
                if (_withLayers.Contains(id)) return true;
                if (!_withoutLayers.Add(id)) return false;
            }
            if (++_steps > MaxLayerSteps || depth > MaxLayerDepth)
            {
                LayersComplete = false;
                return false;
            }
            if (!Look()) return false;
            if (id != 0)
            {
                _withoutLayers.Remove(id);
                _withLayers.Add(id);
            }
            return true;

            bool Look()
            {
                uint dictionary = QpdfNative.qpdf_oh_is_stream(q, o) != 0 ? QpdfNative.qpdf_oh_get_dict(q, o) : o;
                if (QpdfNative.qpdf_oh_is_dictionary(q, dictionary) == 0) return false;
                if (Has(dictionary, "/OC")) return true;
                if (Has(dictionary, "/Resources") && UsesLayers(Get(dictionary, "/Resources"), depth + 1)) return true;
                if (Has(dictionary, "/G") && UsesLayers(Get(dictionary, "/G"), depth + 1)) return true; // el dibujo de una máscara
                if (Has(dictionary, "/Alternates"))
                {
                    uint images = Get(dictionary, "/Alternates");
                    for (int i = 0, n = Count(images); i < n; i++) if (UsesLayers(QpdfNative.qpdf_oh_get_array_item(q, images, i), depth + 1)) return true;
                }
                if (Has(dictionary, "/Properties"))
                {
                    uint properties = Get(dictionary, "/Properties");
                    foreach (string key in All(properties)) if (IsLayer(Get(properties, key))) return true;
                }
                foreach (string kind in new[] { "/XObject", "/Pattern", "/ExtGState", "/Font" })
                {
                    if (!Has(dictionary, kind)) continue;
                    uint group = Get(dictionary, kind);
                    foreach (string key in All(group))
                    {
                        uint item = Get(group, key);
                        if (kind == "/Font" && !IsName(Get(item, "/Subtype"), "/Type3")) continue;
                        if (kind == "/ExtGState")
                        {
                            if (Has(item, "/SMask") && UsesLayers(Get(item, "/SMask"), depth + 1)) return true;
                            continue;
                        }
                        if (UsesLayers(item, depth + 1)) return true;
                    }
                }
                return false;
            }
        }

        private List<string> All(uint dictionary)
        {
            var keys = Keys(dictionary);
            if (keys.Count >= MaxKeys) LayersComplete = false;
            return keys;
        }

        /// <summary>Lo es si lo dice, si agrupa a otras o si el documento la tiene en su lista de capas.</summary>
        private bool IsLayer(uint o)
        {
            if (QpdfNative.qpdf_oh_is_dictionary(q, o) == 0) return false;
            uint type = Get(o, "/Type");
            if (IsName(type, "/OCG") || IsName(type, "/OCMD") || Has(o, "/OCGs")) return true;
            if (_groups is null)
            {
                _groups = [];
                uint root = QpdfNative.qpdf_get_root(q);
                if (Has(root, "/OCProperties"))
                {
                    uint list = Get(Get(root, "/OCProperties"), "/OCGs");
                    for (int i = 0, n = Count(list); i < n; i++) _groups.Add(QpdfNative.qpdf_oh_get_object_id(q, QpdfNative.qpdf_oh_get_array_item(q, list, i)));
                    _groups.Remove(0);
                }
            }
            return _groups.Contains(QpdfNative.qpdf_oh_get_object_id(q, o));
        }

        private bool AnnotationsUseLayers(uint page)
        {
            if (!Has(page, "/Annots")) return false;
            uint annots = Get(page, "/Annots");
            int n = Math.Min(Count(annots), Limits.MaxListedAnnotations * 4);
            for (int i = 0; i < n; i++)
            {
                uint annot = QpdfNative.qpdf_oh_get_array_item(q, annots, i);
                if (Has(annot, "/OC")) return true;
                if (!Has(annot, "/AP")) continue;
                uint looks = Get(annot, "/AP");
                foreach (string state in Keys(looks))
                {
                    uint look = Get(looks, state);
                    if (QpdfNative.qpdf_oh_is_stream(q, look) != 0)
                    {
                        if (UsesLayers(look, 0)) return true;
                        continue;
                    }
                    foreach (string name in Keys(look)) if (UsesLayers(Get(look, name), 0)) return true;
                }
            }
            if (Count(annots) > n) LayersComplete = false;
            return false;
        }

        /// <summary>Campos de la página con algo escrito, estén o no en el formulario.</summary>
        public int ValuesOn(uint page)
        {
            int values = 0;
            uint annots = Get(page, "/Annots");
            for (int i = 0, n = Math.Min(Count(annots), Limits.MaxListedAnnotations * 4); i < n; i++)
            {
                uint annot = QpdfNative.qpdf_oh_get_array_item(q, annots, i);
                if (Has(annot, "/V") && IsName(Get(annot, "/Subtype"), "/Widget") && HasValue(annot)) values++;
            }
            return values;
        }

        /// <summary>El tipo de un campo suelto, que puede estar en uno de sus padres.</summary>
        private string? OwnFieldType(uint field)
        {
            uint node = field;
            for (int depth = 0; depth < MaxFieldDepth; depth++)
            {
                if (FieldType(node, null) is { } type) return type;
                if (!Has(node, "/Parent")) break;
                node = Get(node, "/Parent");
            }
            return null;
        }

        /// <summary>
        /// Vacía el formulario: borra lo escrito y lo elegido, desmarca casillas y quita las firmas. Las apariencias
        /// de texto se quitan para que no muestren el valor anterior; el lector las vuelve a dibujar vacías.
        /// </summary>
        public void ClearFieldValues(uint array, string? inherited, int depth)
        {
            if (depth > MaxFieldDepth || QpdfNative.qpdf_oh_is_array(q, array) == 0) return;
            int count = Math.Min(Count(array), Limits.MaxFormFields * 4);
            for (int i = 0; i < count; i++)
            {
                uint node = QpdfNative.qpdf_oh_get_array_item(q, array, i);
                if (QpdfNative.qpdf_oh_is_dictionary(q, node) == 0) continue;
                ClearField(node, FieldType(node, inherited), depth);
            }
        }

        public void ClearField(uint field) => ClearField(field, OwnFieldType(field), 0);

        private void ClearField(uint node, string? ft, int depth)
        {
            bool widget = IsName(Get(node, "/Subtype"), "/Widget") || Has(node, "/Rect");
            if (ft == "/Btn")
            {
                if (Has(node, "/V")) QpdfNative.qpdf_oh_replace_key(q, node, Z("/V"), QpdfNative.qpdf_oh_new_name(q, Z("/Off")));
                if (Has(node, "/DV")) QpdfNative.qpdf_oh_replace_key(q, node, Z("/DV"), QpdfNative.qpdf_oh_new_name(q, Z("/Off")));
                // Solo se desmarca si la casilla tiene dibujo para «apagada»; así no desaparecen los botones.
                if (Has(node, "/AS") && Has(node, "/AP") && Has(Get(Get(node, "/AP"), "/N"), "/Off"))
                {
                    QpdfNative.qpdf_oh_replace_key(q, node, Z("/AS"), QpdfNative.qpdf_oh_new_name(q, Z("/Off")));
                }
            }
            else
            {
                Remove(node, "/V");
                Remove(node, "/DV"); // valor por defecto: también puede contener lo escrito
                Remove(node, "/RV");
                Remove(node, "/I");
                if (widget) Remove(node, "/AP");
            }
            if (Has(node, "/Kids")) ClearFieldValues(Get(node, "/Kids"), ft, depth + 1);
        }
    }
}
