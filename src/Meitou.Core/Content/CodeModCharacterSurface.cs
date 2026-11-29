using System.Text.Json;

namespace Meitou.Content;

/// <summary>
/// A code mod's character surface hook as its <c>meitou.json</c> declares it (docs/modding.md "Character surface hooks"):
/// <c>"characterSurface": { "file": "wounds.glsl" }</c>. <c>file</c> is GLSL in the mod's folder defining <c>hookSurface</c>, which the
/// characters' colour program runs on the parts the mod marks.
/// </summary>
public sealed record CodeModCharacterSurface(string File)
{
    /// <summary>
    /// The optional <c>characterSurface</c> field of a manifest's root; null when absent, <see cref="InvalidDataException"/> when it is not a hook.
    /// </summary>
    internal static CodeModCharacterSurface? Read(JsonElement root)
    {
        if (!root.TryGetProperty("characterSurface", out var value)) return null;
        if (value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("characterSurface: an object with a file is needed");

        bool named = value.TryGetProperty("file", out var field) && field.ValueKind == JsonValueKind.String;
        string? file = named ? field.GetString() : null;
        bool inside = !string.IsNullOrWhiteSpace(file) && !Path.IsPathRooted(file) && !file.Split('/', '\\').Contains("..");
        if (!inside) throw new InvalidDataException("characterSurface.file: a file in the mod's folder is needed");

        return new CodeModCharacterSurface(file!);
    }
}
