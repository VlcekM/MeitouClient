using System.Globalization;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Trading;

/// <summary>
/// A tracked Meitou copy as the world holds it (<see cref="MeitouReturns.Find"/>).
/// </summary>
/// <param name="Id">The copy's id, the one its item mark holds.</param>
/// <param name="Kind">The copy's kind, as the register keeps it.</param>
/// <param name="Item">The weapon; null when it is on a saved character not made yet (<paramref name="Saved"/>) or was not found.</param>
/// <param name="Saved">The weapon in a saved character's record, a character not made yet; null otherwise.</param>
/// <param name="Holder">What holds the weapon, as <see cref="ItemCensus"/> names it; null when it was not found.</param>
sealed record MeitouCopy(ulong Id, ItemKind Kind, ItemInstance? Item, SaveItem? Saved, object? Holder);

/// <summary>
/// A server admin's returns of Meitou copies to the pool (docs/simulation.md "Meitou limit", Meitou only): a copy returned leaves the register at
/// once, so its kind may be made at Meitou grade again, and its weapon is made an Edge Type 3, as the limit makes a second of a kind: now when the
/// world holds it, else when it is next found (<see cref="Sweep"/> at a load and a player's join, and the limit's reads). The players of the human
/// faction that held it (its character, container, machine or shop) are told once their client has the world, with "while you were offline" when
/// they were not there. The returns not found yet and the notices owed are saved with the limit's state (<see cref="SaveMeitouLimit"/>). Serial.
/// </summary>
sealed class MeitouReturns
{
    #region Returns

    /// <summary>
    /// The copies returned before their weapons were found, by id (saved).
    /// </summary>
    readonly HashSet<ulong> _returned = [];

    /// <summary>
    /// Every tracked copy (<see cref="MeitouLimit.Copies"/>) with where the world holds it, by id in ascending order.
    /// </summary>
    internal static List<MeitouCopy> Find(World world)
    {
        var limit = world.MeitouLimit;
        var found = new Dictionary<ulong, (ItemInstance? Item, SaveItem? Saved, object Holder)>();
        ItemCensus.Walk(world, (item, holder) => NoteItem(limit, found, item, holder), (saved, holder) => NoteSaved(limit, found, saved, holder));

        return [.. limit.Copies.Select(c => found.TryGetValue(c.Key, out var f)
            ? new MeitouCopy(c.Key, c.Value, f.Item, f.Saved, f.Holder)
            : new MeitouCopy(c.Key, c.Value, null, null, null))];
    }

    /// <summary>
    /// Returns the copy <paramref name="id"/> to the pool: a weapon the world holds is made an Edge Type 3 now (<see cref="Settle(World,
    /// PopulationData, ItemInstance, object?, bool)"/>); one it does not (on a saved character not made yet, in a container not loaded, on a
    /// player's mouse) leaves the register now and is made one when next found. The copy as it was found (its <see cref="MeitouCopy.Item"/> null
    /// for a weapon not at hand), or null with the reason in <paramref name="error"/>. Serial phases only (an operator step).
    /// </summary>
    internal MeitouCopy? Return(World world, PopulationData data, ulong id, out string error)
    {
        error = "";
        var copy = Find(world).Find(c => c.Id == id);
        if (copy is null)
        {
            error = $"no tracked Meitou copy {id:x}";
            return null;
        }

        if (copy.Item is not { } item)
        {
            world.MeitouLimit.Forget(id);
            _returned.Add(id);
            return copy;
        }

        if (Settle(world, data, item, copy.Holder, deferred: false)) return copy;

        error = "the game data has no PLAYER_WEAPONS model to give it";
        return null;
    }

    /// <summary>
    /// Whether <paramref name="id"/> is a copy returned before its weapon was found (false for none).
    /// </summary>
    internal bool IsReturned(ulong? id) => id is { } copy && _returned.Contains(copy);

    /// <summary>
    /// Makes the returned copies the world holds now Edge Type 3: after a load and when a player joins (their characters are back); nothing while
    /// no return waits. Serial phases or between ticks.
    /// </summary>
    internal void Sweep(World world)
    {
        if (_returned.Count == 0 || world.SystemOf<PopulationSystem>()?.Data is not { } data) return;

        var limit = world.MeitouLimit;
        var found = new List<(ItemInstance Item, object Holder)>();
        ItemCensus.Walk(world, (item, holder) => NoteReturned(limit, found, item, holder), static (_, _) => { });
        Settle(world, data, found);
    }

    /// <summary>
    /// Makes the returned copies <paramref name="found"/> (each with its holder) Edge Type 3, found after their return.
    /// </summary>
    internal void Settle(World world, PopulationData data, List<(ItemInstance Item, object Holder)> found)
    {
        foreach (var (item, holder) in found) Settle(world, data, item, holder, deferred: true);
    }

    /// <summary>
    /// The human faction whose <paramref name="holder"/> holds a copy: a player character's, or the owner of the container, machine or shop; null
    /// for an NPC's, the ground's and a saved character's.
    /// </summary>
    internal static PlayerFaction? OwnerOf(World world, object? holder) => holder switch
    {
        CharacterCold c => world.Players.OfCharacter(c),
        Fixture f => world.Players.Of(f.Owner),
        Machine m => world.Players.Of(world.Buildings.Find(m.Site)?.Owner ?? -1),
        Squad s => world.Players.Of(s.Faction),
        _ => null,
    };

    /// <summary>
    /// The copy id <paramref name="text"/> names (hex, as the item mark and <see cref="Find"/>'s ids are shown); null when it is none.
    /// </summary>
    internal static ulong? ParseId(string text) =>
        ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong id) ? id : null;

    /// <summary>
    /// The returns not found yet, for the save.
    /// </summary>
    internal IReadOnlyList<ulong> WriteReturned() => [.. _returned.Order()];

    /// <summary>
    /// Takes a loaded save's returns not found yet and notices owed (none for an older file).
    /// </summary>
    internal void Load(IEnumerable<ulong> returned, IEnumerable<SaveMeitouLimit.Notice> notices)
    {
        _returned.Clear();
        _returned.UnionWith(returned);
        _owed.Clear();
        _owed.AddRange(notices);
    }

    /// <summary>
    /// Makes one copy's weapon an Edge Type 3 (<see cref="MeitouLimit.Release"/>): a worn one's fighter is made again, a ground item's change is
    /// published, and the human faction that held it is told (<see cref="Tell"/>); <paramref name="deferred"/>: found after its return. False when
    /// the data has no model to give.
    /// </summary>
    bool Settle(World world, PopulationData data, ItemInstance item, object? holder, bool deferred)
    {
        var limit = world.MeitouLimit;
        ulong? id = limit.CopyIdOf(item.Tags);
        if (limit.Release(data.Db, item) is not { } model) return false;

        if (id is { } copy) _returned.Remove(copy);
        Republish(world, data, holder);
        if (OwnerOf(world, holder) is { } owner) Tell(world, owner, item.Name, model, deferred);
        return true;
    }

    /// <summary>
    /// Notes a weapon of the world that carries a copy's mark.
    /// </summary>
    static void NoteItem(MeitouLimit limit, Dictionary<ulong, (ItemInstance?, SaveItem?, object)> found, ItemInstance item, object holder)
    {
        if (item.Type == FcsRecordType.Weapon && limit.CopyIdOf(item.Tags) is { } id) found[id] = (item, null, holder);
    }

    /// <summary>
    /// Notes a saved character's item that carries a copy's mark.
    /// </summary>
    static void NoteSaved(MeitouLimit limit, Dictionary<ulong, (ItemInstance?, SaveItem?, object)> found, SaveItem item, object holder)
    {
        if (limit.CopyIdOf(item.ModTag) is { } id) found[id] = (null, item, holder);
    }

    /// <summary>
    /// Notes a weapon of the world that is a copy returned before it was found.
    /// </summary>
    static void NoteReturned(MeitouLimit limit, List<(ItemInstance, object)> found, ItemInstance item, object holder)
    {
        if (item.Type == FcsRecordType.Weapon && limit.Returns.IsReturned(limit.CopyIdOf(item.Tags))) found.Add((item, holder));
    }

    /// <summary>
    /// Makes what shows the returned weapon again: a character's fighter (a worn weapon fights as its new model), or the ground's published list.
    /// </summary>
    static void Republish(World world, PopulationData data, object? holder)
    {
        if (holder is CharacterCold c) CharacterRefresh.Refresh(data, c, CharacterRefreshKind.Equipment);
        else if (holder is GroundItem) world.GroundItems.NoteItemChanged();
    }

    #endregion

    #region Notices

    /// <summary>
    /// The returns players are still to be told of, oldest first (saved).
    /// </summary>
    readonly List<SaveMeitouLimit.Notice> _owed = [];

    /// <summary>
    /// Posts the notices owed to the players of <paramref name="ready"/>, seats whose client has the world (a client just seated gets no message
    /// before its first whole frame), each text once to a faction.
    /// </summary>
    internal void Deliver(World world, IEnumerable<PlayerSeat> ready)
    {
        if (_owed.Count == 0) return;

        var posted = new HashSet<(int Faction, string Text)>();
        foreach (var seat in ready)
        {
            if (seat.PlayerId is not { } player) continue;

            foreach (var notice in _owed.Where(n => n.Player == player))
            {
                string text = Text(notice);
                if (posted.Add((seat.Faction.Index, text))) world.Post(seat.Faction, text);
            }

            _owed.RemoveAll(n => n.Player == player);
        }
    }

    /// <summary>
    /// The notices owed, for the save.
    /// </summary>
    internal IReadOnlyList<SaveMeitouLimit.Notice> WriteNotices() => [.. _owed];

    /// <summary>
    /// Owes each player bound to <paramref name="owner"/> a notice that its <paramref name="weapon"/> was returned and made <paramref name="model"/>,
    /// "while offline" for a player not there or a return found later (<paramref name="deferred"/>); a faction no player is bound to gets it posted
    /// now.
    /// </summary>
    void Tell(World world, PlayerFaction owner, string weapon, string model, bool deferred)
    {
        var seats = world.Players.Seats;
        var players = world.Players.Bindings
            .Where(b => b.Faction == owner)
            .Select(b => b.PlayerId)
            .ToList();
        if (players.Count == 0)
        {
            world.Post(owner, Text(new SaveMeitouLimit.Notice("", weapon, model, deferred)));
            return;
        }

        foreach (string player in players)
        {
            bool here = seats.Any(s => s.PlayerId == player && !s.Away);
            _owed.Add(new SaveMeitouLimit.Notice(player, weapon, model, deferred || !here));
        }
    }

    /// <summary>
    /// The text of a notice.
    /// </summary>
    static string Text(SaveMeitouLimit.Notice notice) => notice.Offline
        ? Loc.Tr("While you were offline, a server admin returned your Meitou {1} to the pool: it is now {2}.", notice.Weapon, notice.Model)
        : Loc.Tr("A server admin returned your Meitou {1} to the pool: it is now {2}.", notice.Weapon, notice.Model);

    #endregion
}
