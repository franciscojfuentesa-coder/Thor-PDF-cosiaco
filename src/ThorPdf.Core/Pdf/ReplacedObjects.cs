using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace ThorPdf.Core.Pdf;

/// <summary>
/// Versiones nuevas de objetos que ya existen, y si hace falta otros nuevos, para agregarlas al final de un PDF sin copiarlo ni tocar lo que había. La tabla de referencias es de la misma clase que la última del
/// archivo: mezclarlas confunde a los lectores estrictos.
/// </summary>
public static class ReplacedObjects
{
    /// <param name="objects">Número, generación y contenido de cada objeto, como se escribe entre «obj» y «endobj».</param>
    /// <param name="added">También puede haber objetos nuevos, con números que el archivo no usaba.</param>
    /// <returns>Lo que va a continuación del PDF.</returns>
    /// <exception cref="FormatException">La estructura del archivo no se entiende: no hay que agregarle nada.</exception>
    public static byte[] Tail(ReadOnlySpan<byte> pdf, IEnumerable<(int Number, int Generation, string Body)> objects, bool added = false)
    {
        ArgumentNullException.ThrowIfNull(objects);
        try
        {
            int previous = IncrementalTrim.StartXref(pdf);
            var table = IncrementalTrim.ReadTable(pdf, previous);
            int size = IncrementalTrim.Number(table.Dictionary, "Size") ?? throw new FormatException("Falta /Size.");
            if (table.Encrypted) throw new FormatException("Está cifrado.");

            using var tail = new MemoryStream();
            void Write(string text) => tail.Write(Encoding.Latin1.GetBytes(text));
            var rows = new SortedDictionary<int, (int Offset, int Generation)>();
            Write("\n");
            foreach (var (number, generation, body) in objects)
            {
                if (added) size = Math.Max(size, checked(number + 1));
                if (number <= 0 || number >= size || !rows.TryAdd(number, (checked(pdf.Length + (int)tail.Position), generation))) throw new FormatException("Número de objeto inválido.");
                Write(string.Create(CultureInfo.InvariantCulture, $"{number} {generation} obj\n{body}\nendobj\n"));
            }
            int start = checked(pdf.Length + (int)tail.Position);
            // Lo demás del final del archivo (catálogo, información, identificador) sigue igual.
            var rest = new StringBuilder();
            foreach (var (key, value) in table.Dictionary)
            {
                if (key is not ("Type" or "Length" or "Index" or "W" or "Filter" or "DecodeParms" or "Size" or "Prev")) rest.Append('/').Append(key).Append(' ').Append(value);
            }
            rest.Append(CultureInfo.InvariantCulture, $"/Prev {previous}");

            if (table.IsStream)
            {
                rows.Add(size, (start, 0)); // la tabla se cuenta a sí misma
                byte[] data = new byte[rows.Count * 7];
                int at = 0;
                foreach (var (offset, generation) in rows.Values)
                {
                    data[at] = 1;
                    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(at + 1), offset);
                    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at + 5), checked((ushort)generation));
                    at += 7;
                }
                string index = string.Join(' ', rows.Keys.Select(n => string.Create(CultureInfo.InvariantCulture, $"{n} 1")));
                Write(string.Create(CultureInfo.InvariantCulture, $"{size} 0 obj\n<</Type/XRef/W[1 4 2]/Index[{index}]/Length {data.Length}/Size {size + 1}{rest}>>\nstream\n"));
                tail.Write(data);
                Write("\nendstream\nendobj\n");
            }
            else
            {
                Write("xref\n");
                foreach (var (number, (offset, generation)) in rows) Write(string.Create(CultureInfo.InvariantCulture, $"{number} 1\n{offset:D10} {generation:D5} n \n"));
                Write(string.Create(CultureInfo.InvariantCulture, $"trailer\n<</Size {size}{rest}>>\n"));
            }
            Write(string.Create(CultureInfo.InvariantCulture, $"startxref\n{start}\n%%EOF\n"));
            return tail.ToArray();
        }
        catch (Exception ex) when (IncrementalTrim.IsUnreadable(ex))
        {
            throw new FormatException("La estructura del archivo no se entiende.", ex);
        }
    }
}
