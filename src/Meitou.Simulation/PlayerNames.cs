using System.Globalization;
using System.Text;

namespace Meitou.Simulation;

/// <summary>
/// Checks newly assigned faction and building names. Save restoration bypasses these rules.
/// </summary>
static class PlayerNames
{
    /// <summary>
    /// The refusal for a faction name, counting visible text elements after trimming padding.
    /// </summary>
    internal static string? FactionError(World world, string name)
    {
        if (ScriptError(world, name) is { } error) return error;

        if (StringInfo.ParseCombiningCharacters(name.Trim()).Length < 3 || !name.EnumerateRunes().Any(Rune.IsLetterOrDigit))
            return Loc.Tr("Faction names need at least 3 characters including a letter or digit.");

        return null;
    }

    /// <summary>
    /// Clans servers restrict new names by default. Single player and Co-op allow any script. A null building name restores the original.
    /// </summary>
    internal static string? ScriptError(World world, string? name)
    {
        if (world.Settings.Server is not { AllowNonLatinNames: false } || world.Players.Mode != Player.PlayerMode.FreeClans || name is null)
            return null;

        // Reject malformed UTF-16 before normalizing decomposed accents.
        if (!name.EnumerateRunes().Contains(Rune.ReplacementChar) && name.Normalize().EnumerateRunes().All(Allowed)) return null;

        return Loc.Tr("Use Latin letters, digits, spaces and punctuation only.");
    }

    /// <summary>
    /// Printable ASCII, common typography and letters from the Latin blocks, including Vietnamese and extended Latin.
    /// </summary>
    static bool Allowed(Rune rune)
    {
        int c = rune.Value;
        if (c is >= 32 and <= 126 or 0xA1 or 0xAB or 0xB7 or 0xBB or 0xBF or >= 0x2010 and <= 0x2027) return true;

        return Rune.IsLetter(rune) && c is >= 0xC0 and <= 0x24F or >= 0x1E00 and <= 0x1EFF or >= 0x2C60 and <= 0x2C7F
            or >= 0xA720 and <= 0xA7FF or >= 0xAB30 and <= 0xAB64 or >= 0xFB00 and <= 0xFB06 or >= 0x10780 and <= 0x107BF
            or >= 0x1DF00 and <= 0x1DFFF;
    }
}
