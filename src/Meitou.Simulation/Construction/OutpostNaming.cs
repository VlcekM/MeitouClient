using Meitou.Simulation.Player;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Resolves the default name for a newly founded player outpost: the original's <see cref="PlayerTown.DefaultName"/> in single-player, and an
/// owner-based name in multiplayer so different players' outposts can be told apart.
/// </summary>
internal static class OutpostNaming
{
    /// <summary>
    /// The default name for a new outpost founded by <paramref name="faction"/> (optionally on behalf of <paramref name="seat"/>):
    /// <see cref="PlayerTown.DefaultName"/> in single-player, or <c>"{1}'s outpost"</c> in multiplayer from the seat's player name, the faction's
    /// owner seat's name, any other named seat of the faction, or the faction's custom name (falling back to <see cref="PlayerTown.DefaultName"/>).
    /// </summary>
    internal static string DefaultName(World world, int faction, PlayerSeat? seat = null)
    {
        if (!IsMultiplayer(world)) return PlayerTown.DefaultName;
        if (ResolveOwnerName(world, faction, seat) is not { } owner) return PlayerTown.DefaultName;

        string formatted = RenameTown.Clean(Loc.Tr("{1}'s outpost", owner));
        return formatted.Length > 0 ? formatted : PlayerTown.DefaultName;
    }

    /// <summary>
    /// Whether <paramref name="world"/> is a multiplayer session (a dedicated server or more than one seat).
    /// </summary>
    static bool IsMultiplayer(World world) => world.Settings.Server is not null || world.Players.Seats.Count > 1;

    /// <summary>
    /// Resolves the best non-empty display name for the founder of an outpost belonging to <paramref name="faction"/>:
    /// <paramref name="seat"/>'s player name, else the faction's owner seat (or first named seat), else the faction's custom name.
    /// </summary>
    static string? ResolveOwnerName(World world, int faction, PlayerSeat? seat)
    {
        if (Clean(seat?.PlayerName) is { } seatName) return seatName;
        if (world.Players.Of(faction) is not { } played) return null;

        return SeatNameOf(world, played) ?? Clean(played.FactionName);
    }

    /// <summary>
    /// The cleaned player name of <paramref name="played"/>'s owner seat, else the first seat of <paramref name="played"/> with a non-empty player
    /// name; null when none has one.
    /// </summary>
    static string? SeatNameOf(World world, PlayerFaction played)
    {
        string? fallback = null;
        string? ownerKey = played.Roles.Owner;
        foreach (var candidate in world.Players.Seats)
        {
            if (candidate.Faction != played || Clean(candidate.PlayerName) is not { } name) continue;
            if (ownerKey is not null && candidate.MemberKey == ownerKey) return name;

            fallback ??= name;
        }

        return fallback;
    }

    /// <summary>
    /// Strips control characters, trims surrounding whitespace, and clamps to <see cref="RenameTown.MaxLength"/>; null when nothing remains.
    /// </summary>
    static string? Clean(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        string cleaned = RenameTown.Clean(raw).Trim();
        return cleaned.Length > 0 ? cleaned : null;
    }
}
