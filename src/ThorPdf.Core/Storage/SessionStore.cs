using System.Text.Json;
using System.Text.Json.Serialization;

namespace ThorPdf.Core.Storage;

/// <summary>Las pestañas de la última vez: solo rutas, en su orden, y cuál estaba a la vista.</summary>
public sealed record SavedSession(IReadOnlyList<string> Files, int Active);

/// <summary>Dónde se anotan las pestañas abiertas. No van contraseñas, páginas ni cambios. Algo que no se entienda vale como que no hay nada: no vale la pena preguntar por esto.</summary>
public sealed class SessionStore(string path)
{
    public const int MaxFiles = 100;
    private const long MaxBytes = 1024 * 1024;

    public SavedSession? Load()
    {
        if (LocalFile.Read(path, MaxBytes, out byte[] content) != LocalFileState.Read) return null;
        try
        {
            var data = JsonSerializer.Deserialize(content, SessionJson.Default.SessionData);
            if (data?.Files is not { } all) return null;
            var files = new List<string>();
            int active = 0;
            for (int i = 0; i < all.Count && files.Count < MaxFiles; i++)
            {
                // Lo mismo que se acepta de otra copia de THOR: rutas completas a un PDF, una vez cada una.
                if (all[i] is not { Length: > 0 and < 32_768 } file || !Path.IsPathFullyQualified(file) || !file.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) continue;
                if (files.Contains(file, StringComparer.OrdinalIgnoreCase)) continue;
                if (i <= data.Active) active = files.Count;
                files.Add(file);
            }
            return files.Count == 0 ? null : new SavedSession(files, active);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Sin pestañas, no queda archivo.</summary>
    public bool Save(SavedSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Files.Count == 0) return Delete();
        var data = new SessionData { Files = [.. session.Files.Take(MaxFiles)], Active = Math.Clamp(session.Active, 0, Math.Min(session.Files.Count, MaxFiles) - 1) };
        return LocalFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(data, SessionJson.Default.SessionData));
    }

    public bool Delete() => LocalFile.Delete(path + ".tmp") & LocalFile.Delete(path) & End();

    /// <summary>Se empiezan a abrir las pestañas. Si no se llega a <see cref="End"/>, es que eso hizo caer a THOR.</summary>
    /// <returns>Falso si la vez anterior no llegó.</returns>
    public bool Begin()
    {
        bool cut = File.Exists(path + Opening);
        _ = LocalFile.Write(path + Opening, []);
        return !cut;
    }

    public bool End() => LocalFile.Delete(path + Opening + ".tmp") & LocalFile.Delete(path + Opening);

    private const string Opening = ".abriendo";

    internal sealed class SessionData
    {
        public List<string?>? Files { get; set; }
        public int Active { get; set; }
    }
}

[JsonSerializable(typeof(SessionStore.SessionData))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
internal sealed partial class SessionJson : JsonSerializerContext;
