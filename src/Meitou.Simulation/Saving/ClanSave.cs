using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The clans in a save (docs/formats/save.md "Clans"; <b>Engine</b>): <see cref="Capture"/> writes the clans, their treaties and their faction state
/// into the save's <see cref="SaveGame.Clans"/> once the capture has written their squads, and the load restores them (<see cref="AddClans"/> before
/// anything resolves a faction id, <see cref="LoadState"/> once the player's own state is read). The squads and characters are the platoon writer's and
/// reader's (<see cref="SaveCapture"/>, <see cref="SaveLoader"/>).
/// </summary>
static class ClanSave
{
    #region Capture

    /// <summary>
    /// The faction ids of the world's clans.
    /// </summary>
    internal static HashSet<string> ClanIds(PopulationData data)
    {
        var relations = data.Relations;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int clan = relations.Count; clan < relations.Total; clan++) ids.Add(relations.Record(clan).Id);

        return ids;
    }

    /// <summary>
    /// Makes the save's clans from the world (none, as <see cref="SaveGame.Clans"/> null, while the world has no clan and shares one faction) and
    /// files the clans' platoons, written like the player's, out of <c>quick.save</c> into them. Last in a capture.
    /// </summary>
    internal static void Capture(SaveGame game, World world, PopulationData data)
    {
        bool any = data.Relations.ClanCount > 0 || world.Players.Mode != PlayerMode.SharedCoop;
        game.Clans = any ? Model(world, data) : null;
        game.ShelveClanPlatoons(ClanIds(data));
    }

    /// <summary>
    /// The clans in the order they were founded, the treaties by id pair and the player faction's met clans.
    /// </summary>
    static SaveClans Model(World world, PopulationData data)
    {
        var relations = data.Relations;
        var clans = new SaveClans { Mode = (int)world.Players.Mode };
        for (int clan = relations.Count; clan < relations.Total; clan++)
        {
            if (world.Players.Of(clan) is { } faction) clans.Clans.Add(ClanOf(faction, data));
        }

        foreach (var ((a, b), treaty) in relations.Treaties.OrderBy(t => t.Key))
            clans.Treaties.Add(new SaveTreaty(relations.Record(a).Id, relations.Record(b).Id, treaty));

        var metByPlayer = world.Players.Factions[0].KnownFactions.Where(relations.IsClan).Order();
        clans.PlayerKnown.AddRange(metByPlayer.Select(f => relations.Record(f).Id));
        return clans;
    }

    /// <summary>
    /// One clan: what the capture keeps of the player faction (its money, rename, squad AI options, "Bandits loot the player" option, the factions
    /// met and the town knowledge; its home is found again at every load) and its row for each game data faction.
    /// </summary>
    static SaveClan ClanOf(PlayerFaction faction, PopulationData data)
    {
        var relations = data.Relations;
        var record = relations.Record(faction.Index);
        var clan = new SaveClan
        {
            Id = record.Id,
            Name = record.Name,
            FactionName = faction.FactionName,
            Money = faction.Money,
            SquadAi = (int)faction.SquadAi,
            BanditsLoot = faction.BanditsLoot,
        };

        clan.Known.AddRange(faction.KnownFactions.Order().Where(f => relations.FactionOf(f) is not null).Select(f => relations.Record(f).Id));
        for (int site = 0; site < faction.Towns.Length && site < data.Sites.Count; site++)
        {
            if (faction.Towns[site] != 0 && data.Sites[site].InstanceId.Length > 0)
                clan.Towns.Add(new SaveClanTown(data.Sites[site].InstanceId, (int)faction.Towns[site]));
        }

        for (int other = 0; other < relations.Count; other++)
        {
            if (!relations.IsHuman(other)) clan.Rows.Add(RowOf(data, faction.Index, other));
        }

        return clan;
    }

    /// <summary>
    /// The clan's row for game data faction <paramref name="other"/>.
    /// </summary>
    static SaveClanRow RowOf(PopulationData data, int clan, int other)
    {
        var relations = data.Relations;
        return new SaveClanRow(data.FactionRecord(other).Id, relations.Get(other, clan), relations.AtWar(other, clan),
            relations.GlobalTrustOf(clan, other), relations.RankOf(clan, other));
    }

    #endregion

    #region Load

    /// <summary>
    /// Founds the saved clans again, in the order they were saved, through the entry <see cref="Clans.Found"/> uses (the relation table and the
    /// roster together), then puts back their state, their rows of the relation table and the treaties. Right after the relation table dropped the
    /// previous game's clans, before anything resolves a faction id. Nothing when the load does not take the save's relations
    /// (<see cref="SaveLoadOptions.ApplyRelations"/>, <see cref="SaveLoadOptions.ResetRelations"/>), as for the factions' own. A clan whose id a
    /// faction of the game data now has is left out, with a note, and its squads with it.
    /// </summary>
    internal static void AddClans(World world, SaveGame save, PopulationData data, SaveLoadOptions options, LoadedSave loaded)
    {
        if (save.Clans is not { } saved || !options.ApplyRelations || options.ResetRelations) return;

        var relations = data.Relations;
        if (Enum.IsDefined((PlayerMode)saved.Mode)) world.Players.Mode = (PlayerMode)saved.Mode;

        var added = new List<(SaveClan Saved, PlayerFaction Faction)>();
        foreach (var clan in saved.Clans)
        {
            if (Clans.Add(world, data, clan.Id, clan.Name) is { } faction) added.Add((clan, faction));
            else loaded.Notes.Add($"Clan {clan.Id} ({clan.Name}) could not be restored: the game has a faction with that id, or no player faction.");
        }

        foreach (var (clan, faction) in added)
        {
            RestoreOptions(clan, faction);
            RestoreRows(clan, faction.Index, data);
        }

        foreach (var treaty in saved.Treaties)
            relations.SetTreaty(relations.IndexOf(treaty.A), relations.IndexOf(treaty.B), treaty.Treaty);

        foreach (var (clan, faction) in added)
        {
            faction.KnownFactions = new HashSet<int>(clan.Known.Select(relations.IndexOf).Where(f => f >= 0));
            RestoreTowns(clan, faction, data);
        }
    }

    /// <summary>
    /// The clan's money, rename, squad AI options and "Bandits loot the player" option.
    /// </summary>
    static void RestoreOptions(SaveClan clan, PlayerFaction faction)
    {
        faction.FactionName = clan.FactionName;
        faction.Money = clan.Money;
        faction.SquadAi = (SquadAi)clan.SquadAi;
        faction.BanditsLoot = clan.BanditsLoot;
    }

    /// <summary>
    /// The clan's rows; one naming a faction the game data lacks, or the player faction, is skipped.
    /// </summary>
    static void RestoreRows(SaveClan clan, int index, PopulationData data)
    {
        var relations = data.Relations;
        foreach (var row in clan.Rows)
        {
            int other = data.FactionIndex(row.Faction);
            if (!relations.Contains(other) || relations.IsHuman(other)) continue;

            relations.Set(other, index, row.Relation);
            relations.SetWar(other, index, row.War);
            relations.SetGlobalTrustOf(index, other, row.Trust);
            relations.SetRankOf(index, other, row.Rank);
        }
    }

    /// <summary>
    /// What the clan knows of the placed towns, matched by instance id; a town this game does not place is skipped.
    /// </summary>
    static void RestoreTowns(SaveClan clan, PlayerFaction faction, PopulationData data)
    {
        var sites = data.Sites.Where(s => s.InstanceId.Length > 0).ToDictionary(s => s.InstanceId, s => s.Index, StringComparer.Ordinal);
        foreach (var town in clan.Towns)
        {
            if (sites.TryGetValue(town.Instance, out int site)) faction.Know(site, (TownKnowledge)town.Flags);
        }
    }

    /// <summary>
    /// Adds the clans the player faction (the game data's) had met to its met list, which the load read from the original's own file (it knows no
    /// clan). After the player's state is loaded.
    /// </summary>
    internal static void LoadState(World world, SaveGame save, PopulationData data, SaveLoadOptions options)
    {
        if (save.Clans is not { PlayerKnown.Count: > 0 } saved || !options.ApplyRelations || options.ResetRelations) return;

        var player = world.Players.Factions[0];
        var known = new HashSet<int>(player.KnownFactions);
        foreach (int clan in saved.PlayerKnown.Select(data.Relations.IndexOf).Where(data.Relations.IsClan)) known.Add(clan);

        player.KnownFactions = known;
    }

    #endregion
}
