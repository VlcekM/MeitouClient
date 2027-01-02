using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Publishing;

/// <summary>
/// Squad tabs in census order. A faction's worker checks the live members and permissions before allocating a replacement.
/// Published arrays remain immutable while earlier sends use them.
/// </summary>
internal sealed class SquadViewCache
{
    /// <summary>
    /// Maximum number of members or seats to filter on the stack, including in worlds with modded squad sizes.
    /// </summary>
    const int StackLimit = 128;

    /// <summary>
    /// Last views of each faction, kept separately because an independent squad shows no control or formation fields.
    /// </summary>
    readonly ConcurrentDictionary<(int Faction, bool Independent), SquadView[]> _previous = [];

    /// <summary>
    /// Builds both lists from the same ordered census without intermediate filters or delegate captures.
    /// </summary>
    internal (SquadView[] Led, SquadView[] Independent) Of(World world, PlayerFaction faction, List<Squad> squads)
    {
        int independent = 0;
        foreach (var squad in squads)
        {
            if (squad.Independent) independent++;
        }

        return (Views(world, faction, squads, false, squads.Count - independent), Views(world, faction, squads, true, independent));
    }

    /// <summary>
    /// Copies the array only at the first changed slot or when its length changes.
    /// </summary>
    SquadView[] Views(World world, PlayerFaction faction, List<Squad> squads, bool independent, int count)
    {
        var key = (faction.Index, independent);
        _previous.TryGetValue(key, out var previous);

        if (count == 0)
        {
            if (previous is not null) _previous.TryRemove(key, out _);

            return [];
        }

        SquadView[]? changed = previous?.Length == count ? null : new SquadView[count];
        int index = 0;
        foreach (var squad in squads)
        {
            if (squad.Independent != independent) continue;

            var old = previous is not null && index < previous.Length ? previous[index] : null;
            var view = View(world, faction, squad, old);

            if (changed is null && !ReferenceEquals(view, old)) changed = (SquadView[])previous!.Clone();
            if (changed is not null) changed[index] = view;
            index++;
        }

        if (changed is null) return previous!;

        return _previous[key] = changed;
    }

    /// <summary>
    /// All squads show their members except the departed. The ones the faction leads also show formation and current seat rights.
    /// </summary>
    static SquadView View(World world, PlayerFaction faction, Squad squad, SquadView? old)
    {
        var members = ShownMembers(world, squad, old?.Members);
        if (old is not null && (old.Id != squad.Id || old.Name != squad.Name || old.TemplateId != squad.TemplateId
            || old.Leader != squad.Leader || !ReferenceEquals(members, old.Members)))
        {
            old = null;
        }

        if (squad.Independent)
        {
            return old ?? new SquadView(squad.Id, squad.Name, members) { TemplateId = squad.TemplateId, Leader = squad.Leader };
        }

        var keys = faction.Roles.ControllersOf(squad.Id);
        var controllers = ControllersOf(world, faction, keys, old?.Controllers);
        int offline = OfflineControllersOf(world, faction, keys);
        bool steppedBack = faction.Roles.OwnerSteppedBack(squad.Id);
        bool ownersOwn = keys is not null && ClanMembership.IsOwnersOwn(world, faction, squad.Id);
        var joined = JoinedSeats(world, faction, members, old?.JoinedWithSeats);
        if (old is not null && old.Shape == squad.Shape && old.LeaderAhead == squad.LeaderAhead && old.OwnerSteppedBack == steppedBack
            && old.OwnersOwn == ownersOwn && old.OfflineControllers == offline && ReferenceEquals(old.Controllers, controllers)
            && ReferenceEquals(old.JoinedWithSeats, joined))
        {
            return old;
        }

        return new SquadView(squad.Id, squad.Name, members)
        {
            TemplateId = squad.TemplateId,
            Shape = squad.Shape,
            LeaderAhead = squad.LeaderAhead,
            Leader = squad.Leader,
            Controllers = controllers,
            OfflineControllers = offline,
            OwnerSteppedBack = steppedBack,
            OwnersOwn = ownersOwn,
            JoinedWithSeats = joined,
        };
    }

    /// <summary>
    /// Members listed in squad order except those away with their players.
    /// </summary>
    static CharacterId[] ShownMembers(World world, Squad squad, IReadOnlyList<CharacterId>? previous)
    {
        var members = CollectionsMarshal.AsSpan(squad.Members);
        if (!world.Departures.Any) return Keep(members, previous);

        Span<CharacterId> shown = members.Length <= StackLimit ? stackalloc CharacterId[members.Length] : new CharacterId[members.Length];
        var table = world.Characters;
        int count = 0;
        foreach (var id in members)
        {
            if ((uint)id.Slot < (uint)table.HighWater && table.Cold(id.Slot) is { Departed: true }) continue;
            shown[count++] = id;
        }

        return Keep(shown[..count], previous);
    }

    /// <summary>
    /// Only seat numbers enter the snapshot. An offline member keeps the right to leave with their characters after reconnecting.
    /// </summary>
    static int[]? JoinedSeats(World world, PlayerFaction faction, CharacterId[] members, IReadOnlyList<int>? previous)
    {
        if (world.Players.Mode != PlayerMode.FreeClans) return null;

        Span<int> joined = members.Length <= StackLimit ? stackalloc int[members.Length] : new int[members.Length];
        joined.Clear();
        bool any = false;
        for (int i = 0; i < members.Length; i++)
        {
            if (!world.Characters.TryResolveNext(members[i], out int slot) || world.Characters.Cold(slot) is not { } cold) continue;
            if (Clans.ClaimOf(faction, cold) is not { } key) continue;

            joined[i] = world.Players.RemoteSeatOf(faction, key)?.Id ?? -1;
            any = true;
        }

        return any ? Keep(joined, previous) : null;
    }

    /// <summary>
    /// Players besides the owner who may control the squad, in seat order. Null grants control to everyone, empty to no one else.
    /// </summary>
    static int[]? ControllersOf(World world, PlayerFaction faction, IReadOnlyList<string>? keys, IReadOnlyList<int>? previous)
    {
        if (keys is null) return null;
        if (keys.Count == 0) return [];

        var seats = world.Players.SeatsPlaying(faction);
        Span<int> ids = seats.Count <= StackLimit ? stackalloc int[seats.Count] : new int[seats.Count];
        int count = 0;
        for (int i = 0; i < seats.Count; i++)
        {
            var seat = seats[i];
            if (keys.Contains(seat.MemberKey)) ids[count++] = seat.Id;
        }

        return Keep(ids[..count], previous);
    }

    /// <summary>
    /// Current members besides the owner on the control list while holding no seat.
    /// </summary>
    static int OfflineControllersOf(World world, PlayerFaction faction, IReadOnlyList<string>? keys)
    {
        if (keys is not { Count: > 0 }) return 0;

        var players = world.Players;
        bool hostPlays = ClanMembership.IsPlayed(world, players.Seats[0]);
        int count = 0;
        for (int i = 0; i < keys.Count; i++)
        {
            string key = keys[i];
            if (key == faction.Roles.Owner) continue;
            if (players.IsMember(faction, key, hostPlays) && !players.HasSeatOn(faction, key, hostPlays)) count++;
        }

        return count;
    }

    /// <summary>
    /// Keeps the published array while its ids match. Only a new array escapes the temporary span when they differ.
    /// </summary>
    static T[] Keep<T>(ReadOnlySpan<T> values, IReadOnlyList<T>? previous) where T : struct, IEquatable<T> =>
        previous is T[] kept && values.SequenceEqual(kept) ? kept : values.ToArray();
}
