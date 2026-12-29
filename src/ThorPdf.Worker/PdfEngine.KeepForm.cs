using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Pdf;
using static ThorPdf.Worker.PdfiumNative;

namespace ThorPdf.Worker;

/// <summary>
/// Conservar el formulario al armar un documento nuevo. PDFium copia los recuadros de los campos con la página, pero no la lista de campos, que cuelga del documento, ni los datos que varios
/// recuadros comparten (el nombre, el tipo, lo escrito): se veían, y ningún programa los reconocía. Aquí se vuelve a armar esa lista con lo que tenía cada documento de origen.
/// </summary>
internal sealed partial class PdfEngine
{
    /// <summary>
    /// El mismo documento con el formulario de sus páginas. Se agrega al final, sin copiarlo; si no se puede, se reescribe entero. El que recibe queda en manos de este método: si falla, se suelta.
    /// </summary>
    private unsafe NativeBuffer WithForms(NativeBuffer built, PagePick[] picks)
    {
        int[] sources = [.. picks.Where(p => !p.IsBlank).Select(p => p.Source).Distinct().Order().Where(s => FPDF_GetFormType(DocumentOf(s)) != 0)]; // primero el abierto: sus campos conservan el nombre
        if (sources.Length == 0 || !QpdfNative.IsAvailable) return built;
        IntPtr q = QpdfNative.qpdf_init();
        try
        {
            QpdfNative.qpdf_silence_errors(q);
            Check(q, QpdfNative.qpdf_read_memory(q, Z("documento"), built.Pointer, built.Length, null), "leer el documento");
            var form = new FormJoiner(q);
            foreach (int source in sources) AddForm(form, source, picks);
            if (!form.HasFields) return built;
            form.Finish();
            if (QpdfNative.qpdf_has_error(q) != 0) throw FormLost();

            byte[]? tail = null;
            try
            {
                tail = ReplacedObjects.Tail(built.GetSpan(), form.Written(), added: true);
            }
            catch (FormatException)
            {
                // Una estructura poco común: la reescribe qpdf.
            }
            NativeBuffer whole;
            if (tail is null)
            {
                NoteWholeCopy("conservar el formulario", "la tabla de referencias no es de las conocidas");
                whole = WriteWithQpdf(q, built.Length + (nuint)form.StreamBytes, "escribir el documento");
                QpdfNative.qpdf_cleanup(ref q); // antes de soltar la memoria que está leyendo
                built.Wipe();
            }
            else
            {
                QpdfNative.qpdf_cleanup(ref q);
                nuint length = built.Length;
                IntPtr grown = Marshal.ReAllocHGlobal(built.Pointer, (nint)(length + (nuint)tail.Length));
                built.Take();
                Marshal.Copy(tail, 0, (IntPtr)((byte*)grown + length), tail.Length);
                whole = new NativeBuffer(grown, length + (nuint)tail.Length);
            }
            built = whole;
            RequireForm(built, picks.Length);
            return built;
        }
        catch
        {
            if (q != IntPtr.Zero) QpdfNative.qpdf_cleanup(ref q);
            built.Wipe();
            throw;
        }
        finally
        {
            if (q != IntPtr.Zero) QpdfNative.qpdf_cleanup(ref q);
        }
    }

    private static EngineException FormLost() => new(WorkerErrorCode.VerificationFailed, "No se guardó: el formulario no quedaría completo en la copia. El original no cambió.");

    /// <summary>Lo abre PDFium, que no escribió esa parte.</summary>
    private static void RequireForm(NativeBuffer pdf, int pages)
    {
        IntPtr document = FPDF_LoadMemDocument64(pdf.Pointer, pdf.Length, (byte[]?)null);
        if (document == IntPtr.Zero) throw FormLost();
        try
        {
            if (FPDF_GetPageCount(document) != pages || FPDF_GetFormType(document) == 0) throw FormLost();
        }
        finally
        {
            FPDF_CloseDocument(document);
        }
    }

    private IntPtr DocumentOf(int source) => source == 0 ? _document : _sources[source - 1].Document;

    /// <summary>Lee el formulario de un documento de origen y lo pone en el nuevo. El origen se suelta antes de seguir con otro: dos de cientos de MB a la vez no caben.</summary>
    private void AddForm(FormJoiner form, int source, PagePick[] picks)
    {
        IntPtr q = IntPtr.Zero;
        NativeBuffer? copy = null;
        try
        {
            IntPtr pdf;
            ulong length;
            if (source == 0) copy = SaveForRewriting(out _); // con lo que se escribió en los campos y todavía no se guarda
            else if (FPDF_GetSecurityHandlerRevision(DocumentOf(source)) != -1)
            {
                var (saved, size) = SaveNative(DocumentOf(source), FPDF_REMOVE_SECURITY, 0);
                copy = new NativeBuffer(saved, size);
            }
            (pdf, length) = copy is not null ? (copy.Pointer, copy.Length) : (_sources[source - 1].Memory.Pointer, (ulong)_sources[source - 1].Memory.Document);
            q = QpdfNative.qpdf_init();
            QpdfNative.qpdf_silence_errors(q);
            if ((QpdfNative.qpdf_read_memory(q, Z("documento"), pdf, length, null) & QpdfNative.QPDF_ERRORS) != 0) return; // muy dañado: ya se avisó de que no se conservaría (InspectLosses)
            form.Add(q, source, picks);
        }
        finally
        {
            if (q != IntPtr.Zero) QpdfNative.qpdf_cleanup(ref q);
            copy?.Wipe();
        }
    }

    /// <summary>Junta en un documento los campos que venían con sus páginas.</summary>
    private sealed partial class FormJoiner
    {
        private readonly IntPtr q;
        private readonly QpdfCleaner c;
        private readonly int _firstNew;
        private int _nextNew;
        private readonly uint _form, _fields;
        private readonly Dictionary<int, uint> _changed = [];
        private readonly Dictionary<int, byte[]> _streams = [];
        private readonly HashSet<int> _placed = [];
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);
        private bool _first = true;

        public FormJoiner(IntPtr qpdf)
        {
            q = qpdf;
            c = new QpdfCleaner(q);
            _form = QpdfNative.qpdf_make_indirect_object(q, QpdfNative.qpdf_oh_new_dictionary(q));
            _firstNew = QpdfNative.qpdf_oh_get_object_id(q, _form);
            _nextNew = _firstNew + 1;
            _fields = QpdfNative.qpdf_make_indirect_object(q, QpdfNative.qpdf_oh_new_array(q));
        }

        public bool HasFields { get; private set; }

        public long StreamBytes => _streams.Values.Sum(s => (long)s.Length);

        private static byte[] L1(string text) => [.. Encoding.Latin1.GetBytes(text), 0];

        // Byte por byte: un nombre con otra codificación cambiaría.
        private static unsafe string Text(IntPtr text) => text == IntPtr.Zero ? "" : Encoding.Latin1.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)text));

        private static bool Has(IntPtr d, uint dict, string key) => QpdfNative.qpdf_oh_is_dictionary(d, dict) != 0 && QpdfNative.qpdf_oh_has_key(d, dict, L1(key)) != 0;

        private static uint Get(IntPtr d, uint dict, string key) => QpdfNative.qpdf_oh_get_key(d, dict, L1(key));

        private static void Set(IntPtr d, uint dict, string key, uint value) => QpdfNative.qpdf_oh_replace_key(d, dict, L1(key), value);

        private static int Id(IntPtr d, uint oh) => QpdfNative.qpdf_oh_is_indirect(d, oh) != 0 ? QpdfNative.qpdf_oh_get_object_id(d, oh) : 0;

        private static List<string> Keys(IntPtr d, uint dict)
        {
            var keys = new List<string>();
            if (QpdfNative.qpdf_oh_is_dictionary(d, dict) == 0) return keys;
            QpdfNative.qpdf_oh_begin_dict_key_iter(d, dict);
            while (QpdfNative.qpdf_oh_dict_more_keys(d) != 0) keys.Add(Text(QpdfNative.qpdf_oh_dict_next_key(d)));
            return keys;
        }

        private static unsafe byte[]? Bytes(IntPtr d, uint oh)
        {
            if (QpdfNative.qpdf_oh_is_string(d, oh) == 0) return null;
            IntPtr p = QpdfNative.qpdf_oh_get_binary_string_value(d, oh, out UIntPtr length);
            return new ReadOnlySpan<byte>((void*)p, checked((int)length)).ToArray();
        }

        /// <summary>El nombre como lo ven las personas: el mismo se puede escribir de varias maneras.</summary>
        private static string? NameText(IntPtr d, uint oh) => Bytes(d, oh) is not { } bytes ? null
            : bytes is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2)
            : bytes is [0xEF, 0xBB, 0xBF, ..] ? Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3)
            : Encoding.Latin1.GetString(bytes);

        private static List<uint> Widgets(IntPtr d, uint page, out uint annots, out List<int> places)
        {
            annots = Get(d, page, "/Annots");
            var found = new List<uint>();
            places = [];
            if (QpdfNative.qpdf_oh_is_array(d, annots) == 0) return found;
            for (int i = 0, n = QpdfNative.qpdf_oh_get_array_n_items(d, annots); i < n; i++)
            {
                uint annot = QpdfNative.qpdf_oh_get_array_item(d, annots, i);
                if (!Has(d, annot, "/Subtype") || QpdfNative.qpdf_oh_is_name_and_equals(d, Get(d, annot, "/Subtype"), Z("/Widget")) == 0) continue;
                found.Add(annot);
                places.Add(i);
            }
            return found;
        }

        /// <param name="d">El documento de origen.</param>
        public void Add(IntPtr d, int source, PagePick[] picks)
        {
            uint root = QpdfNative.qpdf_get_root(d), old = Get(d, root, "/AcroForm");
            if (QpdfNative.qpdf_oh_is_dictionary(d, old) == 0) return;
            var from = new Origin(d, old);
            int count = QpdfNative.qpdf_get_num_pages(d);
            var copies = new Dictionary<int, int>();
            for (int i = 0; i < picks.Length; i++)
            {
                if (picks[i].IsBlank || picks[i].Source != source || picks[i].PageIndex >= count) continue;
                int copy = copies.GetValueOrDefault(picks[i].PageIndex);
                copies[picks[i].PageIndex] = copy + 1;
                uint page = QpdfNative.qpdf_get_page_n(q, (UIntPtr)i);
                var before = Widgets(d, QpdfNative.qpdf_get_page_n(d, (UIntPtr)picks[i].PageIndex), out _, out _);
                if (before.Count == 0) continue;
                var after = Widgets(q, page, out uint annots, out var places);
                if (after.Count != before.Count) throw FormLost(); // no se sabe cuál es cuál
                for (int w = 0; w < after.Count; w++)
                {
                    uint widget = after[w];
                    if (Id(q, widget) == 0) // escrito dentro de la lista: para que el formulario lo nombre, tiene que ser un objeto aparte
                    {
                        widget = QpdfNative.qpdf_make_indirect_object(q, widget);
                        QpdfNative.qpdf_oh_set_array_item(q, annots, places[w], widget);
                        Changed(Id(q, annots) != 0 ? annots : page);
                    }
                    if (_placed.Add(Id(q, widget))) Place(from, before[w], widget, copy);
                }
            }
            if (from.Placed) Merge(from);
            KeepStreams();
        }

        private void Changed(uint oh)
        {
            int id = Id(q, oh);
            if (id > 0 && id < _firstNew) _changed.TryAdd(id, oh);
        }

        /// <summary>Un documento de origen: sus datos compartidos ya copiados y con qué nombre quedó cada campo.</summary>
        private sealed class Origin(IntPtr d, uint form)
        {
            public IntPtr Document { get; } = d;
            public uint Form { get; } = form;
            public bool Placed { get; set; }

            /// <summary>Por copia de la página: duplicar una página da campos aparte, que se pueden rellenar distinto.</summary>
            public Dictionary<(int Copy, int Id), uint> Nodes { get; } = [];
            public Dictionary<(int Copy, string Name), string> Names { get; } = [];

            /// <summary>De la primera copia, para el orden de cálculo.</summary>
            public Dictionary<int, uint> ById { get; } = [];
            public List<uint> WithAppearance { get; } = [];
            public List<uint> Roots { get; } = [];
        }

        private void Place(Origin from, uint before, uint widget, int copy)
        {
            IntPtr d = from.Document;
            var chain = new List<uint> { before };
            var seen = new HashSet<int> { Id(d, before) };
            for (uint node = before; chain.Count < MaxFieldDepth && Has(d, node, "/Parent");)
            {
                node = Get(d, node, "/Parent");
                if (QpdfNative.qpdf_oh_is_dictionary(d, node) == 0 || !seen.Add(Id(d, node))) break;
                chain.Add(node);
            }
            Changed(widget);
            uint type = chain.Where(n => Has(d, n, "/FT")).Select(n => (uint?)Get(d, n, "/FT")).FirstOrDefault() ?? 0;
            bool signed = type != 0 && QpdfNative.qpdf_oh_is_name_and_equals(d, type, Z("/Sig")) != 0 && chain.Any(n => Has(d, n, "/V"));
            if (type == 0 || signed)
            {
                // Una firma ya no vale en el documento nuevo: queda su dibujo, y nada que un programa pueda presentar como firma.
                foreach (string key in (string[])["/Parent", "/FT", "/T", "/V", "/Ff", "/Lock", "/SV"]) c.Remove(widget, key);
                return;
            }

            if (chain.Count > 1)
            {
                uint parent = Node(from, chain, 1, copy);
                Set(q, widget, "/Parent", parent);
                QpdfNative.qpdf_oh_append_item(q, Get(q, parent, "/Kids"), widget);
            }
            else
            {
                c.Remove(widget, "/Parent");
                AddRoot(from, widget, copy);
            }
            if (Has(q, widget, "/DA")) from.WithAppearance.Add(widget);
            if (copy == 0 && Id(d, before) is > 0 and var id) from.ById.TryAdd(id, widget);
            from.Placed = HasFields = true;
        }

        /// <summary>El dato compartido, copiado una vez. Lleva todo lo suyo, menos sus recuadros: solo tendrá los de las páginas elegidas.</summary>
        private uint Node(Origin from, List<uint> chain, int level, int copy)
        {
            IntPtr d = from.Document;
            uint old = chain[level];
            int id = Id(d, old);
            if (from.Nodes.TryGetValue((copy, id), out uint known)) return known;
            uint loose = QpdfNative.qpdf_oh_new_dictionary(d);
            foreach (string key in Keys(d, old))
            {
                if (key is not ("/Kids" or "/Parent" or "/P" or "/AP" or "/AS")) Set(d, loose, key, Get(d, old, key));
            }
            uint node = Import(d, loose);
            Set(q, node, "/Kids", QpdfNative.qpdf_oh_new_array(q));
            from.Nodes[(copy, id)] = node;
            if (level + 1 < chain.Count)
            {
                uint parent = Node(from, chain, level + 1, copy);
                Set(q, node, "/Parent", parent);
                QpdfNative.qpdf_oh_append_item(q, Get(q, parent, "/Kids"), node);
            }
            else
            {
                AddRoot(from, node, copy);
            }
            if (Has(q, node, "/DA")) from.WithAppearance.Add(node);
            if (copy == 0) from.ById.TryAdd(id, node);
            return node;
        }

        private uint Import(IntPtr d, uint loose) => QpdfNative.qpdf_oh_copy_foreign_object(q, d, QpdfNative.qpdf_make_indirect_object(d, loose));

        /// <summary>Dos campos con el mismo nombre son el mismo campo: al juntar documentos, uno tomaría el valor del otro. El que llega después cambia de nombre.</summary>
        private void AddRoot(Origin from, uint field, int copy)
        {
            QpdfNative.qpdf_oh_append_item(q, _fields, field);
            from.Roots.Add(field);
            if (!Has(q, field, "/T") || NameText(q, Get(q, field, "/T")) is not { } name) return;
            if (!from.Names.TryGetValue((copy, name), out string? unique))
            {
                unique = name;
                for (int n = 2; !_names.Add(unique); n++) unique = $"{name}_{n}";
                from.Names[(copy, name)] = unique;
            }
            if (unique != name) Set(q, field, "/T", QpdfNative.qpdf_oh_new_unicode_string(q, Z(unique)));
        }

        /// <summary>Lo que el formulario entero comparte: las fuentes, el aspecto por omisión y el orden de cálculo.</summary>
        private void Merge(Origin from)
        {
            IntPtr d = from.Document;
            uint loose = QpdfNative.qpdf_oh_new_dictionary(d);
            foreach (string key in (string[])["/DR", "/DA", "/Q", "/NeedAppearances"])
            {
                if (Has(d, from.Form, key)) Set(d, loose, key, Get(d, from.Form, key));
            }
            uint old = Import(d, loose);
            if (_first)
            {
                foreach (string key in Keys(q, old)) Set(q, _form, key, Get(q, old, key));
                _first = false;
            }
            else
            {
                if (Has(q, old, "/NeedAppearances") && Written(Get(q, old, "/NeedAppearances")) == "true") Set(q, _form, "/NeedAppearances", Get(q, old, "/NeedAppearances"));
                from.WithAppearance.Add(old);
                if (Has(q, old, "/DR")) MergeResources(from, Get(q, old, "/DR"));
                // Los campos que no dicen su letra ni su alineación usaban las del formulario del que vienen.
                foreach (string key in (string[])["/DA", "/Q"])
                {
                    if (!Has(q, old, key) || Has(q, _form, key) && Written(Get(q, _form, key)) == Written(Get(q, old, key))) continue;
                    foreach (uint root in from.Roots.Where(r => !Has(q, r, key))) Set(q, root, key, Get(q, old, key));
                }
            }

            uint order = Get(d, from.Form, "/CO");
            for (int i = 0, n = QpdfNative.qpdf_oh_is_array(d, order) != 0 ? QpdfNative.qpdf_oh_get_array_n_items(d, order) : 0; i < n; i++)
            {
                if (!from.ById.TryGetValue(Id(d, QpdfNative.qpdf_oh_get_array_item(d, order, i)), out uint field)) continue;
                if (!Has(q, _form, "/CO")) Set(q, _form, "/CO", QpdfNative.qpdf_oh_new_array(q));
                QpdfNative.qpdf_oh_append_item(q, Get(q, _form, "/CO"), field);
            }
        }

        /// <summary>«F1» puede ser una letra en un documento y otra en el siguiente: si no son iguales, la segunda cambia de nombre, también donde se la nombra.</summary>
        private void MergeResources(Origin from, uint added)
        {
            if (!Has(q, _form, "/DR"))
            {
                Set(q, _form, "/DR", added);
                return;
            }
            uint all = Own(_form, "/DR");
            foreach (string kind in Keys(q, added))
            {
                uint items = Get(q, added, kind);
                if (QpdfNative.qpdf_oh_is_dictionary(q, items) == 0) continue;
                if (!Has(q, all, kind))
                {
                    Set(q, all, kind, items);
                    continue;
                }
                uint known = Own(all, kind);
                foreach (string name in Keys(q, items))
                {
                    uint item = Get(q, items, name);
                    if (!Has(q, known, name)) Set(q, known, name, item);
                    else if (kind == "/Font" && Shape(Get(q, known, name), 0) != Shape(item, 0))
                    {
                        int n = 2;
                        while (Has(q, known, $"{name}_{n}") || Has(q, items, $"{name}_{n}")) n++;
                        Set(q, known, $"{name}_{n}", item);
                        foreach (uint field in from.WithAppearance) Rename(field, name, $"{name}_{n}");
                    }
                }
            }
        }

        /// <summary>Un diccionario que se va a cambiar no puede ser el mismo que usa otra cosa.</summary>
        private uint Own(uint dict, string key)
        {
            uint own = QpdfNative.qpdf_oh_new_dictionary(q), shared = Get(q, dict, key);
            foreach (string k in Keys(q, shared)) Set(q, own, k, Get(q, shared, k));
            Set(q, dict, key, own);
            return Get(q, dict, key);
        }

        private void Rename(uint field, string font, string unique)
        {
            if (Bytes(q, Get(q, field, "/DA")) is not { } bytes) return;
            string text = Encoding.Latin1.GetString(bytes), renamed = Regex.Replace(text, Regex.Escape(font) + @"(?=[\s/\[\]()<>{}%]|$)", unique.Replace("$", "$$", StringComparison.Ordinal));
            if (renamed != text) Set(q, field, "/DA", QpdfNative.qpdf_oh_new_string(q, L1(renamed)));
        }

        /// <summary>Lo que es un objeto, con lo que nombra escrito en su lugar: dos iguales lo son aunque tengan otro número.</summary>
        private string Shape(uint oh, int depth)
        {
            if (depth > 8) return "…";
            if (QpdfNative.qpdf_oh_is_stream(q, oh) != 0) return "stream" + Shape(QpdfNative.qpdf_oh_get_dict(q, oh), depth + 1);
            if (QpdfNative.qpdf_oh_is_dictionary(q, oh) != 0) return "<<" + string.Join(' ', Keys(q, oh).Where(k => k != "/Name").Select(k => k + " " + Shape(Get(q, oh, k), depth + 1))) + ">>";
            if (QpdfNative.qpdf_oh_is_array(q, oh) == 0) return Written(oh);
            return "[" + string.Join(' ', Enumerable.Range(0, QpdfNative.qpdf_oh_get_array_n_items(q, oh)).Select(i => Shape(QpdfNative.qpdf_oh_get_array_item(q, oh, i), depth + 1))) + "]";
        }

        private string Written(uint oh) => Text(QpdfNative.qpdf_oh_unparse_resolved(q, oh));

        /// <summary>Los datos de los flujos copiados se leen recién al escribirlos, y para entonces su documento ya no está: se traen ahora.</summary>
        private unsafe void KeepStreams()
        {
            int end = QpdfNative.qpdf_oh_get_object_id(q, QpdfNative.qpdf_make_indirect_object(q, QpdfNative.qpdf_oh_new_null(q)));
            for (int id = _nextNew; id < end; id++)
            {
                uint oh = QpdfNative.qpdf_get_object_by_id(q, id, 0);
                if (QpdfNative.qpdf_oh_is_stream(q, oh) == 0) continue;
                IntPtr data = IntPtr.Zero;
                int code = QpdfNative.qpdf_oh_get_stream_data(q, oh, 0, null, ref data, out UIntPtr length);
                try
                {
                    if ((code & QpdfNative.QPDF_ERRORS) != 0) throw FormLost();
                    byte[] bytes = new ReadOnlySpan<byte>((void*)data, checked((int)length)).ToArray();
                    uint dict = QpdfNative.qpdf_oh_get_dict(q, oh);
                    QpdfNative.qpdf_oh_replace_stream_data(q, oh, bytes, length, Get(q, dict, "/Filter"), Get(q, dict, "/DecodeParms"));
                    Set(q, QpdfNative.qpdf_oh_get_dict(q, oh), "/Length", QpdfNative.qpdf_oh_new_integer(q, bytes.Length));
                    _streams[id] = bytes;
                }
                finally
                {
                    if (data != IntPtr.Zero) QpdfNative.qpdf_oh_free_buffer(ref data);
                }
            }
            _nextNew = end + 1;
        }

        public void Finish()
        {
            Set(q, _form, "/Fields", _fields);
            uint root = QpdfNative.qpdf_get_root(q);
            Set(q, root, "/AcroForm", _form);
            Changed(root);
        }

        /// <summary>Lo que cambió y lo que se agregó, listo para ir al final del archivo. De lo nuevo, solo lo que se usa.</summary>
        public IEnumerable<(int Number, int Generation, string Body)> Written()
        {
            var pending = new Queue<int>();
            var known = new HashSet<int>();
            foreach (var (id, oh) in _changed)
            {
                string body = Written(oh);
                Look(body);
                yield return (id, QpdfNative.qpdf_oh_get_generation(q, oh), body);
            }
            while (pending.TryDequeue(out int id))
            {
                uint oh = QpdfNative.qpdf_get_object_by_id(q, id, 0);
                bool stream = _streams.TryGetValue(id, out byte[]? data);
                string body = Written(stream ? QpdfNative.qpdf_oh_get_dict(q, oh) : oh);
                Look(body);
                yield return (id, 0, stream ? $"{body}\nstream\n{Encoding.Latin1.GetString(data!)}\nendstream" : body);
            }

            // Un texto que parezca una referencia solo agrega un objeto de más.
            void Look(string body)
            {
                foreach (Match m in Reference().Matches(body))
                {
                    if (int.TryParse(m.Groups[1].ValueSpan, out int id) && id >= _firstNew && id < _nextNew && known.Add(id)) pending.Enqueue(id);
                }
            }
        }

        [GeneratedRegex(@"(?<![0-9])([0-9]{1,9}) 0 R")]
        private static partial Regex Reference();
    }
}
