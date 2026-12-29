using System.Text.Json;
using System.Text.Json.Serialization;
using ThorPdf.Core.Reading;

namespace ThorPdf.Core.Storage;

public enum RecentState
{
    /// <summary>Se anotan los documentos.</summary>
    Remembering,

    /// <summary>La persona eligió no recordar.</summary>
    Off,

    /// <summary>Todavía no se le ha preguntado. No se anota nada.</summary>
    Unasked,

    /// <summary>Había una lista y no se pudo leer. No se anota nada hasta que lo decida.</summary>
    Damaged,

    /// <summary>La lista está, pero no se pudo abrir. No se anota ni se escribe; se intenta otra vez al abrir THOR.</summary>
    Unavailable,
}

/// <summary>La misma elección, guardada en otro archivo: si uno se daña, el otro todavía la sabe.</summary>
public interface IRememberChoice
{
    /// <summary>Null si no se sabe.</summary>
    bool? Remember { get; }

    /// <summary>False si no quedó guardado.</summary>
    bool SetRemember(bool remember);
}

/// <summary>
/// La lista de documentos recientes y si se quiere tenerla. <b>Ante cualquier duda no se anota nada:</b> solo se anota si la lista se leyó
/// bien y dice que sí, y la otra copia de la elección no dice que no. Lo que no se pudo leer no se pisa.
/// </summary>
public sealed class RecentStore(string path, IRememberChoice other)
{
    public const int Capacity = 20;
    private const long MaxBytes = 1024 * 1024;

    private RecentData _data = new();

    public string FilePath => path;

    public RecentState State { get; private set; } = RecentState.Unasked;

    /// <summary>Los más recientes primero. Vacía si no se está recordando.</summary>
    public IReadOnlyList<RecentItem> Items => State == RecentState.Remembering ? _data.Items : [];

    public RecentStore Load()
    {
        _data = new RecentData();
        var file = LocalFile.Read(path, MaxBytes, out byte[] content);
        var data = file == LocalFileState.Read ? Parse(content) : null;
        if (file == LocalFileState.Read && data is null) file = LocalFileState.Damaged;
        if (file == LocalFileState.Damaged && !LocalFile.SetAside(path)) file = LocalFileState.Unavailable;

        bool? choice = other.Remember;
        State = file switch
        {
            LocalFileState.Read => data!.Enabled == true && choice != false ? RecentState.Remembering : RecentState.Off,
            _ when choice == false => RecentState.Off,
            LocalFileState.Unavailable => RecentState.Unavailable,
            // Lo apartado cuenta aunque THOR se haya cerrado sin que la persona contestara.
            _ when file == LocalFileState.Damaged || File.Exists(LocalFile.AsidePath(path)) => RecentState.Damaged,
            _ => choice == true ? RecentState.Remembering : RecentState.Unasked,
        };
        if (file == LocalFileState.Read)
        {
            _data = data!;
            // Quien viene de una versión anterior: su elección pasa también a la otra copia.
            if (choice is null) _ = other.SetRemember(State == RecentState.Remembering);
        }
        return this;
    }

    /// <summary>
    /// Anota la elección. Devuelve si quedará así al volver a abrir THOR. «No recordar» vale de inmediato aunque no se pueda guardar; «recordar»,
    /// solo si se guardó, porque si no se estaría escribiendo encima de algo que no se pudo leer.
    /// </summary>
    public bool SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            _data = new RecentData { Enabled = false };
            bool listed = State != RecentState.Unavailable && Save();
            State = RecentState.Off;
            bool copied = other.SetRemember(false);
            LocalFile.Delete(LocalFile.AsidePath(path)); // nombra documentos
            return listed || copied; // basta una de las dos para que no se vuelva a anotar
        }
        if (State == RecentState.Unavailable)
        {
            // Quizá ya se puede: si trae una lista, se conserva.
            Load();
            if (State == RecentState.Unavailable) return false;
            if (State == RecentState.Remembering) return true;
        }
        var before = _data;
        _data = new RecentData { Enabled = true, Items = before.Items };
        if (!Save() || !other.SetRemember(true) && other.Remember == false)
        {
            _data = before;
            return false;
        }
        State = RecentState.Remembering;
        return true;
    }

    public bool Add(string document, DateTime now)
    {
        if (State != RecentState.Remembering) return false;
        var item = Find(document) ?? new RecentItem(); // conserva por dónde iba la lectura
        _data.Items.Remove(item);
        item.Path = document;
        item.Opened = now;
        _data.Items.Insert(0, item);
        if (_data.Items.Count > Capacity) _data.Items.RemoveRange(Capacity, _data.Items.Count - Capacity);
        Save();
        return true;
    }

    public RecentItem? Find(string document) => _data.Items.Find(i => string.Equals(i.Path, document, StringComparison.OrdinalIgnoreCase));

    public bool Remove(string document)
    {
        if (State != RecentState.Remembering || _data.Items.RemoveAll(i => string.Equals(i.Path, document, StringComparison.OrdinalIgnoreCase)) == 0) return false;
        Save();
        return true;
    }

    /// <summary>Borra la lista y lo que se haya apartado. False si no se pudo quitar del disco.</summary>
    public bool Clear()
    {
        _data.Items.Clear();
        bool aside = LocalFile.Delete(LocalFile.AsidePath(path));
        return State != RecentState.Remembering ? aside : Save() && aside;
    }

    /// <summary>Guarda lo que se haya cambiado en los elementos.</summary>
    public bool Save()
    {
        _data.Enabled ??= State == RecentState.Remembering;
        return LocalFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(_data, RecentStoreJson.Default.RecentData));
    }

    /// <summary>Null si no dice con claridad si se quiere recordar: sin eso, el resto no sirve.</summary>
    private static RecentData? Parse(byte[] json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("enabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return null;
            }
            var data = new RecentData { Enabled = enabled.GetBoolean() };
            if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return data;
            foreach (var element in items.EnumerateArray())
            {
                if (data.Items.Count == Capacity) break;
                // Solo rutas absolutas y bien formadas; lo demás se descarta.
                if (ReadItem(element) is not { } item || string.IsNullOrWhiteSpace(item.Path) || item.Path.Length >= 32_767 || !Path.IsPathFullyQualified(item.Path)) continue;
                if (data.Items.Exists(i => string.Equals(i.Path, item.Path, StringComparison.OrdinalIgnoreCase))) continue;
                data.Items.Add(item);
            }
            return data;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Un documento con un dato que no se entiende conserva los demás.</summary>
    private static RecentItem? ReadItem(JsonElement element)
    {
        try
        {
            return element.Deserialize(RecentStoreJson.Default.RecentItem);
        }
        catch (JsonException)
        {
            byte[]? kept = LocalFile.KeepReadable(System.Text.Encoding.UTF8.GetBytes(element.GetRawText()), one => TryItem(one) is not null);
            return kept is null ? null : TryItem(kept);
        }
    }

    private static RecentItem? TryItem(byte[] json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, RecentStoreJson.Default.RecentItem);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal sealed class RecentData
{
    public bool? Enabled { get; set; }
    public List<RecentItem> Items { get; set; } = [];
}

public sealed class RecentItem
{
    public string Path { get; set; } = "";
    public DateTime Opened { get; set; }

    /// <summary>Por dónde iba la lectura, y cómo era el archivo entonces.</summary>
    public ReadingPlace? Place { get; set; }
    public long Length { get; set; }
    public DateTime Written { get; set; }
}

[JsonSerializable(typeof(RecentData))]
[JsonSerializable(typeof(RecentItem))]
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal sealed partial class RecentStoreJson : JsonSerializerContext;
