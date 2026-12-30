using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation.Dialogue;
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
    /// What the sidecar takes from the world when a capture begins: its clans, bindings, treaties and the clans the player has met (null as
    /// <see cref="Model"/>: the world has no clan and shares one faction), with the ids <see cref="Finish"/> needs for the rows that depend on the
    /// save.
    /// </summary>
    internal sealed class Frozen
    {
        /// <summary>
        /// The clans' faction ids, for the memory rows.
        /// </summary>
        public required HashSet<string> ClanIds { get; init; }

        /// <summary>
        /// The sidecar's world part; null when the save has no clans.
        /// </summary>
        public required SaveClans? Model { get; init; }

        /// <summary>
        /// The faction id of each roster faction, by its ordinal (what a platoon's memory names a human faction by).
        /// </summary>
        public required string[] RosterIds { get; init; }

        /// <summary>
        /// The faction ids of dissolved clans, omitted from memory rows.
        /// </summary>
        public required HashSet<string> DissolvedClanIds { get; init; }
    }

    /// <summary>
    /// Reads the world's part of the clans' sidecar; <paramref name="loaded"/> is the sidecar of the save the capture starts from (null: none). First
    /// in a capture's last part, on the tick thread.
    /// </summary>
    internal static Frozen Freeze(World world, PopulationData data, SaveClans? loaded)
    {
        var players = world.Players;
        bool any = data.Relations.ClanCount > 0 || players.Mode != PlayerMode.SharedCoop || players.MutualWar || players.Bindings.Count > 0
            || RolesOf(world, data).Any() || HaulReachesOf(world, data).Any() || players.Pins.All.Count > 0;
        var dissolvedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in players.Factions)
        {
            if (f.Dissolved && f.Index >= 0 && data.Relations.IsClan(f.Index)) dissolvedIds.Add(data.Relations.Record(f.Index).Id);
        }

        return new Frozen
        {
            ClanIds = ClanIds(data),
            Model = any ? Model(world, data, loaded) : null,
            RosterIds = [.. world.Players.Factions.Select(f => f.Index >= 0 ? data.FactionRecord(f.Index).Id : "")],
            DissolvedClanIds = dissolvedIds,
        };
    }

    /// <summary>
    /// Makes the save's clans from what the world held (none, as <see cref="SaveGame.Clans"/> null, while the world has no clan and shares one
    /// faction) and files the clans' platoons, written like the player's, out of <c>quick.save</c> into them. Last in a capture; reads no world.
    /// </summary>
    internal static void Finish(SaveGame game, Frozen frozen, ClanCaptureExtras extras)
    {
        if (frozen.Model is { } clans) AddSaveRows(game, clans, frozen, extras);

        game.Clans = frozen.Model;
        game.ShelveClanPlatoons(frozen.ClanIds);
    }

    /// <summary>
    /// The clans in the order they were founded, the treaties by id pair and the player faction's met clans.
    /// </summary>
    static SaveClans Model(World world, PopulationData data, SaveClans? loaded)
    {
        var relations = data.Relations;
        var players = world.Players;
        var clans = new SaveClans { Mode = (int)players.Mode, MutualWar = players.MutualWar, Start = players.StartId };
        var clanFactions = new List<PlayerFaction>();
        for (int clan = relations.Count; clan < relations.Total; clan++)
        {
            if (world.Players.Of(clan) is { } faction) clanFactions.Add(faction);
        }

        if (clanFactions.Count > 0)
        {
            var index = new ClanBuildingSave.CaptureIndex(world, data);
            var lineUses = world.Systems.OfType<DialogueSystem>().FirstOrDefault()?.ClanLastUses();
            Dictionary<string, SaveClan>? loadedById = null;
            if (loaded is { Clans.Count: > 0 })
            {
                loadedById = new Dictionary<string, SaveClan>(loaded.Clans.Count, StringComparer.Ordinal);
                foreach (var c in loaded.Clans) loadedById.TryAdd(c.Id, c);
            }

            var captured = new SaveClan[clanFactions.Count];
            if (clanFactions.Count >= 2)
            {
                world.ParallelFor(clanFactions.Count, i =>
                {
                    var faction = clanFactions[i];
                    var loadedClan = loadedById is not null ? loadedById.GetValueOrDefault(relations.Record(faction.Index).Id) : null;
                    captured[i] = ClanOf(faction, data, world, loadedClan, index, lineUses);
                });
            }
            else
            {
                var faction = clanFactions[0];
                var loadedClan = loadedById is not null ? loadedById.GetValueOrDefault(relations.Record(faction.Index).Id) : null;
                captured[0] = ClanOf(faction, data, world, loadedClan, index, lineUses);
            }

            var characterFactions = CharacterFactions(world.Characters);
            for (int i = 0; i < clanFactions.Count; i++)
            {
                if (!CanCompactDissolved(world, clanFactions[i], captured[i], characterFactions)) clans.Clans.Add(captured[i]);
            }
        }

        foreach (var (playerId, faction) in world.Players.Bindings)
        {
            string id = data.FactionRecord(faction.Index).Id;
            clans.Bindings.Add(new SaveBinding(playerId, id) { Alias = world.Players.Logins.AliasOf(playerId) });
        }

        clans.Roles.AddRange(RolesOf(world, data));
        clans.HaulReaches.AddRange(HaulReachesOf(world, data));

        foreach (var ((a, b), treaty) in relations.Treaties.OrderBy(t => t.Key))
        {
            if (IsDissolved(players, a) || IsDissolved(players, b)) continue;

            clans.Treaties.Add(new SaveTreaty(relations.Record(a).Id, relations.Record(b).Id, treaty));
        }

        var metByPlayer = world.Players.Factions[0].KnownFactions
            .Where(f => relations.IsClan(f) && !IsDissolved(players, f))
            .Order();
        clans.PlayerKnown.AddRange(metByPlayer.Select(f => relations.Record(f).Id));

        foreach (var pin in players.Pins.All)
        {
            if (!relations.Knows(pin.Faction) || IsDissolved(players, pin.Faction)) continue;

            clans.Pins.Add(new SaveMapPin(pin.Name, pin.X, pin.Z, (int)pin.Scope, relations.Record(pin.Faction).Id, pin.OwnerKey, pin.OwnerName,
                pin.ColourIndex));
        }

        foreach (var coal in players.Coalitions.All)
        {
            if (!relations.Knows(coal.LeadFaction) || IsDissolved(players, coal.LeadFaction)) continue;

            var members = coal.Members
                .Where(f => relations.Knows(f) && !IsDissolved(players, f))
                .Select(f => relations.Record(f).Id)
                .ToArray();
            if (members.Length == 0) continue;

            clans.Coalitions.Add(new SaveCoalition(coal.Id, coal.Name, relations.Record(coal.LeadFaction).Id, members));
        }

        foreach (var war in players.Wars.All)
        {
            if (!relations.Knows(war.LeaderA) || !relations.Knows(war.LeaderB)) continue;
            if (IsDissolved(players, war.LeaderA) || IsDissolved(players, war.LeaderB)) continue;

            var sideA = war.SideA
                .Where(f => relations.Knows(f) && !IsDissolved(players, f))
                .Select(f => relations.Record(f).Id)
                .ToArray();
            var sideB = war.SideB
                .Where(f => relations.Knows(f) && !IsDissolved(players, f))
                .Select(f => relations.Record(f).Id)
                .ToArray();
            if (sideA.Length == 0 || sideB.Length == 0) continue;

            var casualties = war.Casualties
                .Where(kv => relations.Knows(kv.Key) && !IsDissolved(players, kv.Key))
                .Select(kv => new SaveWarCasualty(relations.Record(kv.Key).Id, kv.Value))
                .ToArray();
            clans.Wars.Add(new SaveActiveWar(war.Id, war.Name, relations.Record(war.LeaderA).Id, relations.Record(war.LeaderB).Id,
                sideA, sideB, war.StartedHours, casualties));
        }

        return clans;
    }

    /// <summary>
    /// Whether <paramref name="faction"/> is a dissolved human clan.
    /// </summary>
    static bool IsDissolved(PlayerRoster players, int faction) => players.Of(faction) is { Dissolved: true };

    /// <summary>
    /// The faction indexes that still have at least one kept character (living or dead) in <paramref name="table"/>.
    /// </summary>
    static HashSet<int> CharacterFactions(CharacterTable table)
    {
        var factions = new HashSet<int>();
        foreach (int i in table.Slots(ColdColumn.Player))
        {
            if (table.IsKept(i) && table.Cold(i) is { IsPlayer: true } cold) factions.Add(cold.Faction);
        }

        return factions;
    }

    /// <summary>
    /// Whether a dissolved clan has no remaining seats, bindings, characters, non-empty squads, buildings, properties, camps or reclaims and can be
    /// omitted from the save.
    /// </summary>
    static bool CanCompactDissolved(World world, PlayerFaction faction, SaveClan saved, HashSet<int> characterFactions)
    {
        if (!faction.Dissolved) return false;
        if (world.Players.SeatsOf(faction) > 0 || world.Players.Bindings.Any(b => b.Faction == faction)) return false;
        if (characterFactions.Contains(faction.Index)) return false;
        if (world.Squads.OfFaction(faction.Index).Any(s => s.Members.Count > 0)) return false;
        if (saved.Sites.Count > 0 || saved.Outposts.Count > 0 || saved.Properties.Count > 0 || saved.Camps.Count > 0) return false;

        return !world.Players.Reclaims.References(saved.Id);
    }

    /// <summary>
    /// The roles of each started human faction whose owner or leaders say more than a single player's game (the host's seat owning the first).
    /// </summary>
    static IEnumerable<SaveFactionRoles> RolesOf(World world, PopulationData data)
    {
        var players = world.Players;
        foreach (var faction in players.Factions)
        {
            var roles = faction.Roles;
            string? usual = faction == players.Factions[0] ? players.Seats[0].MemberKey : null;
            if (!faction.Exists || !roles.LeadersChanged(usual)) continue;

            yield return new SaveFactionRoles(data.FactionRecord(faction.Index).Id, roles.Owner, [.. roles.Leaders]);
        }
    }

    /// <summary>
    /// The Haul to storage of each started human faction whose setting is not the default Private.
    /// </summary>
    static IEnumerable<SaveHaulReach> HaulReachesOf(World world, PopulationData data)
    {
        foreach (var faction in world.Players.Factions)
        {
            if (!faction.Exists || faction.HaulReach == HaulReach.Private) continue;

            yield return new SaveHaulReach(data.FactionRecord(faction.Index).Id, (int)faction.HaulReach);
        }
    }

    /// <summary>
    /// The sidecar's rows that come from what the capture wrote: the slaves clans own and what the squads remember of the clans.
    /// </summary>
    static void AddSaveRows(SaveGame game, SaveClans clans, Frozen frozen, ClanCaptureExtras extras)
    {
        clans.SlaveOwners.AddRange(extras.SlaveOwners);
        clans.SlaveOwners.AddRange(KeptSlaveRows(game, extras));
        KeepUnloadedCarries(game, clans, extras);
        clans.DialogueLocks.AddRange(extras.DialogueLocks);
        clans.DialogueLocks.AddRange(KeptDialogueLockRows(game, extras));
        clans.Memory.AddRange(MemoryRows(game, frozen, extras));
        clans.Contracts.AddRange(extras.Contracts);
    }

    /// <summary>
    /// A partner whose platoon has yet to spawn keeps its end of a pending carry across another save.
    /// </summary>
    static void KeepUnloadedCarries(SaveGame game, SaveClans clans, ClanCaptureExtras extras)
    {
        if (game.Clans is not { Carries.Count: > 0 } loaded) return;

        var present = game.Platoons
            .SelectMany(p => p.Characters)
            .Select(c => c.Handle)
            .ToHashSet();

        foreach (var (character, link) in loaded.Carries)
        {
            if (extras.WrittenCharacters.Contains((character.C, character.I))) continue;
            if (present.Contains(character) && present.Contains(link.Partner)) clans.Carries.TryAdd(character, link);
        }
    }

    /// <summary>
    /// The dialogue-lock rows the loaded save held for characters this capture did not write (their platoon was never made in the world, so their
    /// locks stand) that are still in the save.
    /// </summary>
    static IEnumerable<SaveClanDialogueLock> KeptDialogueLockRows(SaveGame game, ClanCaptureExtras extras)
    {
        if (game.Clans is not { DialogueLocks.Count: > 0 } loaded) return [];

        var present = game.Platoons.SelectMany(p => p.Characters).Select(c => (c.Handle.C, c.Handle.I)).ToHashSet();
        return loaded.DialogueLocks.Where(r =>
            !extras.WrittenCharacters.Contains((r.Character.C, r.Character.I)) && present.Contains((r.Character.C, r.Character.I)));
    }

    /// <summary>
    /// The slave rows the loaded save held for a slave this capture did not write (its platoon never made in the world, so the slave's owner stands)
    /// that is still in the save.
    /// </summary>
    static IEnumerable<SaveClanSlave> KeptSlaveRows(SaveGame game, ClanCaptureExtras extras)
    {
        if (game.Clans is not { SlaveOwners.Count: > 0 } loaded) return [];

        var present = game.Platoons.SelectMany(p => p.Characters).Select(c => (c.Handle.C, c.Handle.I)).ToHashSet();
        return loaded.SlaveOwners.Where(r => !extras.WrittenCharacters.Contains((r.Slave.C, r.Slave.I)) && present.Contains((r.Slave.C, r.Slave.I)));
    }

    /// <summary>
    /// The clans' memory rows: those this capture wrote (what the platoons written remember of each clan), and the ones the loaded save held for a
    /// platoon this capture did not write (never made in the world, so its clan memory stands) that is still in the save.
    /// </summary>
    static IEnumerable<SaveClanMemory> MemoryRows(SaveGame game, Frozen frozen, ClanCaptureExtras extras)
    {
        var rows = new List<SaveClanMemory>();
        foreach (var (platoon, others) in extras.Memory)
        {
            foreach (var other in others)
            {
                if (other.Faction >= frozen.RosterIds.Length) continue;

                string clanId = frozen.RosterIds[other.Faction];
                if (frozen.DissolvedClanIds.Contains(clanId)) continue;

                rows.Add(MemoryRowOf(platoon, clanId, other));
            }
        }

        var present = game.Platoons.Select(p => p.Record.StringId).ToHashSet(StringComparer.Ordinal);
        rows.AddRange((game.Clans?.Memory ?? [])
            .Where(r => !extras.NotedPlatoons.Contains(r.Platoon) && present.Contains(r.Platoon) && !frozen.DissolvedClanIds.Contains(r.Clan)));
        return rows;
    }

    /// <summary>
    /// One memory row: what the platoon's squad keeps for the clan <paramref name="clan"/>.
    /// </summary>
    static SaveClanMemory MemoryRowOf(string platoon, string clan, SquadMemoryData.FactionItem other) =>
        other.Entry is { } e
            ? new SaveClanMemory(platoon, clan, true, e.Time, e.Long, e.Short, other.TempAlly)
            : new SaveClanMemory(platoon, clan, false, 0, 0, 0, other.TempAlly);

    /// <summary>
    /// One clan: what the capture keeps of the player faction (its money, rename, squad AI options, "Bandits loot the player" option, the factions
    /// met, the maps read and the town knowledge; its home is found again at every load) and its row for each game data faction, its research,
    /// formation and camps. <paramref name="lineUses"/> is <see cref="DialogueSystem.ClanLastUses"/>, null in a world without dialogue.
    /// </summary>
    static SaveClan ClanOf(PlayerFaction faction, PopulationData data, World world, SaveClan? loadedClan,
        ClanBuildingSave.CaptureIndex index, ILookup<int, (string Id, double Hours)>? lineUses)
    {
        var relations = data.Relations;
        var record = relations.Record(faction.Index);
        var clan = new SaveClan
        {
            Id = record.Id,
            Name = record.Name,
            FactionName = faction.FactionName,
            FactionTag = faction.FactionTag,
            FactionColour = faction.FactionColour,
            Dissolved = faction.Dissolved,
            LastOnlineUtc = faction.LastOnlineUtc,
            DissolvedUtc = faction.DissolvedUtc,
            Money = faction.Money,
            SquadAi = (int)faction.SquadAi,
            BanditsLoot = faction.BanditsLoot,
            DismantleStash = faction.DismantleStash.HasNotice ? faction.DismantleStash.EncodeJson() : null,
        };

        clan.Formation = faction.Formation;
        clan.Research = ResearchOf(faction, data);
        clan.Camps.AddRange(faction.Camps.Select(c => new SaveClanCamp(c.Site, c.TownId, (int)c.Known)
        {
            Place = c.Position is { } p ? new Vector2(p.X, p.Z) : null,
        }));
        ClanBuildingSave.Capture(world, data, faction, clan, loadedClan, index);
        clan.Known.AddRange(faction.KnownFactions
            .Order()
            .Where(f => relations.FactionOf(f) is not null && !IsDissolved(world.Players, f))
            .Select(f => relations.Record(f).Id));
        clan.MapsRead.AddRange(faction.MapsRead);
        for (int site = 0; site < faction.Towns.Length && site < data.Sites.Count; site++)
        {
            if (faction.Towns[site] != 0 && data.Sites[site].InstanceId.Length > 0)
                clan.Towns.Add(new SaveClanTown(data.Sites[site].InstanceId, (int)faction.Towns[site]));
        }

        for (int other = 0; other < relations.Count; other++)
        {
            if (!relations.IsHuman(other)) clan.Rows.Add(RowOf(data, faction.Index, other));
        }

        if (lineUses is not null)
        {
            foreach (var (id, hours) in lineUses[faction.Ordinal])
            {
                if (hours > -1 && data.Dialogue.Node(id) is { CooldownHours: > 0 }) clan.LineUses[id] = (float)hours;
            }
        }

        return clan;
    }

    /// <summary>
    /// The clan's research as the sidecar holds it (null for one that holds nothing).
    /// </summary>
    static SaveClanResearch? ResearchOf(PlayerFaction faction, PopulationData data)
    {
        var lists = ResearchSave.ListsOf(faction.Research, data.Db);
        if (lists.IsEmpty) return null;

        var saved = new SaveClanResearch();
        saved.Finished.AddRange(lists.Finished);
        saved.Queue.AddRange(lists.Queue);
        saved.Paid.AddRange(lists.Paid);
        return saved;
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
    /// (<see cref="SaveLoadOptions.ApplyRelations"/>); when <see cref="SaveLoadOptions.ResetRelations"/> is set, the clans, their options, research,
    /// towns and camps are still restored while their relation rows, treaties and met factions start fresh. A clan whose id a faction of the game
    /// data now has is left out, with a note, and its squads with it.
    /// </summary>
    internal static void AddClans(World world, SaveGame save, PopulationData data, SaveLoadOptions options, LoadedSave loaded)
    {
        if (save.Clans is not { } saved || !options.ApplyRelations) return;

        var relations = data.Relations;
        if (Enum.IsDefined((PlayerMode)saved.Mode)) world.Players.Mode = (PlayerMode)saved.Mode;
        world.Players.MutualWar = saved.MutualWar;
        world.Players.StartId = saved.Start;

        var added = new List<(SaveClan Saved, PlayerFaction Faction)>();
        foreach (var clan in saved.Clans)
        {
            if (Clans.Add(world, data, clan.Id, clan.Name) is { } faction) added.Add((clan, faction));
            else loaded.Notes.Add($"Clan {clan.Id} ({clan.Name}) could not be restored: the game has a faction with that id, or no player faction.");
        }

        foreach (var (clan, faction) in added)
        {
            RestoreOptions(clan, faction);
            if (!options.ResetRelations) RestoreRows(clan, faction.Index, data);
            RestoreResearch(clan, faction, data);
        }

        if (!options.ResetRelations)
        {
            foreach (var treaty in saved.Treaties)
                relations.SetTreaty(relations.IndexOf(treaty.A), relations.IndexOf(treaty.B), treaty.Treaty);
        }

        foreach (var (clan, faction) in added)
        {
            faction.KnownFactions = options.ResetRelations
                ? data.KnownAtSetup()
                : new HashSet<int>(clan.Known.Select(relations.IndexOf).Where(f => f >= 0));
            RestoreTowns(clan, faction, data);
            RestoreCamps(clan, faction, data);
        }
    }

    /// <summary>
    /// Hands the saved population what the sidecar holds of the clans that the original's records cannot: the clan-owned slaves, what squads
    /// remember of the clans, the clans' dialogue locks and the clans' characters that hired squads. A row naming a clan this world does not have
    /// is skipped.
    /// </summary>
    internal static void ReadExtras(World world, SaveGame save, PopulationData data, SavedPopulation context)
    {
        if (save.Clans is not { } saved) return;

        context.ClanCarries = saved.Carries;
        context.JoinedWith = saved.JoinedWith;

        foreach (var slave in saved.SlaveOwners)
        {
            if (!slave.Slave.IsNull && FactionOf(world, data, slave.Clan) is { } faction)
                context.ClanSlaves[(slave.Slave.C, slave.Slave.I)] = (faction.Index, slave.Slaver);
        }

        foreach (var row in saved.Memory)
        {
            if (FactionOf(world, data, row.Clan) is not { } faction) continue;

            SquadMemoryData.Item? entry = row.HasEntry ? new SquadMemoryData.Item(CharacterId.None, row.Time, row.Long, row.Short) : null;
            if (!context.ClanMemory.TryGetValue(row.Platoon, out var rows)) context.ClanMemory[row.Platoon] = rows = [];
            rows.Add(new SquadMemoryData.FactionItem(faction.Ordinal, entry, row.TempAlly));
        }

        foreach (var row in saved.DialogueLocks)
        {
            if (row.Character.IsNull || row.Dialogue.Length == 0 || FactionOf(world, data, row.Clan) is not { } faction) continue;

            var key = (row.Character.C, row.Character.I);
            if (!context.ClanDialogueLocks.TryGetValue(key, out var locks)) context.ClanDialogueLocks[key] = locks = [];
            locks.Add((faction.Ordinal, row.Dialogue, row.Locked));
        }

        foreach (var row in saved.Contracts)
        {
            if (row.Character.IsNull || row.Key is not (AiSave.TargetKey or AiSave.EmployerKey)) continue;

            var (target, employer) = context.ClanContracts.GetValueOrDefault(row.Platoon, (Hand.Null, Hand.Null));
            context.ClanContracts[row.Platoon] = row.Key == AiSave.TargetKey ? (row.Character, employer) : (target, row.Character);
        }
    }

    /// <summary>
    /// The faction of a saved clan that this load restored (null: it was left out, as a clan whose id a game data faction has, or the load takes
    /// none of the save's clans).
    /// </summary>
    internal static PlayerFaction? FactionOf(World world, PopulationData data, string clanId) =>
        data.FactionIndex(clanId) is var index && data.Relations.IsClan(index) ? world.Players.Of(index) : null;

    /// <summary>
    /// The clan's money, rename, dissolution, squad AI options, "Bandits loot the player" option and maps read.
    /// </summary>
    static void RestoreOptions(SaveClan clan, PlayerFaction faction)
    {
        faction.FactionName = clan.FactionName;
        faction.FactionTag = clan.FactionTag;
        faction.FactionColour = clan.FactionColour;
        faction.Dissolved = clan.Dissolved;
        faction.LastOnlineUtc = clan.LastOnlineUtc;
        faction.DissolvedUtc = clan.DissolvedUtc;
        faction.Money = clan.Money;
        faction.SquadAi = (SquadAi)clan.SquadAi;
        faction.BanditsLoot = clan.BanditsLoot;
        faction.Formation = clan.Formation;
        faction.SetMapsRead(clan.MapsRead);
        faction.DismantleStash.DecodeJson(clan.DismantleStash);
    }

    /// <summary>
    /// The clan's research; an id the game data lacks is dropped, as the player's.
    /// </summary>
    static void RestoreResearch(SaveClan clan, PlayerFaction faction, PopulationData data)
    {
        if (clan.Research is not { } saved) return;

        ResearchSave.Load(new ResearchSave.ResearchLists(saved.Finished, saved.Queue, saved.Paid), faction.Research, data.Db);
    }

    /// <summary>
    /// The camps and nests the clan knows, as its towns are; one whose TOWN record the data lacks is skipped. One saved with its place gets its nest's
    /// site when the wild sites are laid out (<see cref="PlayerFaction.RefindCamps"/>); an older save's has its number alone, and its place is
    /// found once that nest loads.
    /// </summary>
    static void RestoreCamps(SaveClan clan, PlayerFaction faction, PopulationData data)
    {
        foreach (var camp in clan.Camps)
        {
            var flags = (TownKnowledge)camp.Flags;
            if (SaveLoader.SavedCamp(data, camp.Site, camp.Town, flags) is not { } view) continue;

            faction.KnowCamp(view with { Position = camp.Place is { } p ? new Vector3(p.X, 0, p.Y) : null }, flags);
        }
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
    /// clan), and binds the saved player ids to their factions. After the player's state is loaded.
    /// </summary>
    internal static void LoadState(World world, SaveGame save, PopulationData data, SaveLoadOptions options)
    {
        if (save.Clans is not { } saved || !options.ApplyRelations) return;

        if (!options.ResetRelations)
        {
            var player = world.Players.Factions[0];
            var known = new HashSet<int>(player.KnownFactions);
            foreach (int clan in saved.PlayerKnown.Select(data.Relations.IndexOf).Where(data.Relations.IsClan)) known.Add(clan);

            player.KnownFactions = known;
        }

        foreach (var (playerId, factionId) in saved.Bindings)
        {
            if (world.Players.Of(data.FactionIndex(factionId)) is { } faction) world.Players.Bind(playerId, faction);
        }

        world.Players.Logins.Restore(world.Players, saved.Bindings);

        foreach (var roles in saved.Roles)
        {
            if (world.Players.Of(data.FactionIndex(roles.Faction)) is { } faction) faction.Roles.Restore(roles.Owner, roles.Leaders);
        }

        foreach (var (factionId, reach) in saved.HaulReaches)
        {
            if (world.Players.Of(data.FactionIndex(factionId)) is { } faction && Enum.IsDefined((HaulReach)reach))
                faction.HaulReach = (HaulReach)reach;
        }

        foreach (var pin in saved.Pins)
        {
            int factionIdx = data.FactionIndex(pin.Faction);
            if (world.Players.Of(factionIdx) is null) continue;

            var scope = Enum.IsDefined((MapPinScope)pin.Scope) ? (MapPinScope)pin.Scope : MapPinScope.Private;
            world.Players.Pins.Restore(pin.Name, pin.X, pin.Z, scope, factionIdx, pin.OwnerKey, pin.OwnerName, pin.ColourIndex);
        }

        RestoreCoalitionsAndWars(world, data, saved, options.ResetRelations);

        if (world.Systems.OfType<DialogueSystem>().FirstOrDefault() is { } talk)
        {
            foreach (var clan in saved.Clans)
            {
                if (clan.LineUses.Count == 0 || FactionOf(world, data, clan.Id) is not { } faction) continue;

                foreach (var (id, hours) in clan.LineUses)
                    if (data.Dialogue.Node(id) is { CooldownHours: > 0 }) talk.SetClanLastUse(faction.Ordinal, id, hours);
            }
        }
    }

    /// <summary>
    /// Restores saved temporary coalitions and active N-to-N wars (plus backward-compatible migration of raw saved war treaties); clears both when
    /// <paramref name="resetRelations"/> is set (an import without Relations).
    /// </summary>
    static void RestoreCoalitionsAndWars(World world, PopulationData data, SaveClans saved, bool resetRelations)
    {
        world.Players.Relations = data.Relations;
        if (resetRelations)
        {
            world.Players.Coalitions.Restore([], data.Relations);
            world.Players.Wars.Restore(world, data, []);
            return;
        }
        var coalitions = new List<Coalition>(saved.Coalitions.Count);
        foreach (var c in saved.Coalitions)
        {
            var members = new List<int>();
            foreach (string fid in c.Members)
            {
                int idx = data.FactionIndex(fid);
                if (world.Players.Of(idx) is { Exists: true, Dissolved: false }) members.Add(idx);
            }

            if (members.Count == 0) continue;

            int lead = data.FactionIndex(c.LeadFaction);
            var coal = new Coalition { Id = c.Id, Name = c.Name, LeadFaction = members.Contains(lead) ? lead : members[0] };
            coal.Members.AddRange(members);
            coalitions.Add(coal);
        }

        world.Players.Coalitions.Restore(coalitions, data.Relations);

        var wars = new List<ActiveWar>(saved.Wars.Count);
        foreach (var w in saved.Wars)
        {
            var sideA = new List<int>();
            foreach (string fid in w.SideA)
            {
                int idx = data.FactionIndex(fid);
                if (world.Players.Of(idx) is { Exists: true, Dissolved: false }) sideA.Add(idx);
            }

            var sideB = new List<int>();
            foreach (string fid in w.SideB)
            {
                int idx = data.FactionIndex(fid);
                if (world.Players.Of(idx) is { Exists: true, Dissolved: false }) sideB.Add(idx);
            }

            if (sideA.Count == 0 || sideB.Count == 0) continue;

            int la = data.FactionIndex(w.LeaderA);
            int lb = data.FactionIndex(w.LeaderB);
            var war = new ActiveWar
            {
                Id = w.Id,
                Name = w.Name,
                LeaderA = sideA.Contains(la) ? la : sideA[0],
                LeaderB = sideB.Contains(lb) ? lb : sideB[0],
                StartedHours = w.StartedHours,
            };
            war.SideA.AddRange(sideA);
            war.SideB.AddRange(sideB);
            foreach (var cas in w.Casualties)
            {
                int idx = data.FactionIndex(cas.Faction);
                if (idx >= 0) war.Casualties[idx] = cas.Count;
            }

            wars.Add(war);
        }

        world.Players.Wars.Restore(world, data, wars);
    }

    #endregion
}
