using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Population;

/// <summary>
/// The population's squad splits: an imprisoned or carried-off member's own squad, its way back, and the platoons that must be kept.
/// </summary>
public sealed partial class PopulationSystem
{
    /// <summary>
    /// The AI package an imprisoned member's own squad runs (<c>FUN_14079c1c0</c>, <b>Verified</b>): "captured NPC".
    /// </summary>
    internal const string CapturedPackage = "CAPTURED_NPC";

    /// <summary>
    /// The AI package that squad runs when the member is a slave (slave state 1): "Slave only squad".
    /// </summary>
    const string SlaveOnlyPackage = "5344-gamedata.base";

    /// <summary>
    /// What a split-off squad takes from the one it leaves: the platoon's origin town, template, faction, key and persistence.
    /// </summary>
    readonly record struct SplitFrom(int Origin, string TemplateId, int Faction, ulong Key, bool Persistent);

    /// <summary>
    /// The tick each squad with a member carried away (<see cref="LeftByCarried"/>) was first seen outside the loaded zones, by squad id.
    /// </summary>
    readonly Dictionary<int, long> _leftByCarried = [];

    /// <summary>
    /// The squads with a member carried away that this look found outside the loaded zones, by id.
    /// </summary>
    readonly SortedSet<int> _leftByCarriedNow = [];

    /// <summary>
    /// The split at unload of a platoon (<c>FUN_14079c1c0</c>, <b>Verified</b>; one with 2 or more members): see
    /// <see cref="SplitCaptives(World, Squad, SplitFrom)"/>, with the platoon's origin, template, faction, key and persistence.
    /// </summary>
    void SplitCaptives(World world, Platoon p, Squad squad, bool unloading = true) =>
        SplitCaptives(world, squad, new SplitFrom(p.Origin, p.TemplateId, p.Faction, p.Key, PersistentPlatoon(p)), unloading);

    /// <summary>
    /// Whether a member is a captive the split takes out of its squad (<c>FUN_14079c1c0</c>): imprisoned or carried away (<see cref="CarriedAway"/>).
    /// </summary>
    bool IsCaptive(World world, CharacterCold cold) => cold.IsImprisoned || CarriedAway(world, cold);

    /// <summary>
    /// Whether the squad has a captive (<see cref="IsCaptive"/>), the look <c>FUN_14079c600</c> takes before it runs the split.
    /// </summary>
    bool HoldsCaptive(World world, Squad squad)
    {
        var table = world.Characters;
        foreach (var m in squad.Members)
        {
            if (table.TryResolveNext(m, out int slot) && table.Cold(slot) is { } cold && IsCaptive(world, cold)) return true;
        }

        return false;
    }

    /// <summary>
    /// Entering a cage also runs the captive split (<c>FUN_140330600</c> → <c>FUN_14079c1c0</c>) so the squad can carry on immediately.
    /// Player squads keep their membership, and a lone captive has no squad mates to separate from.
    /// </summary>
    internal void SplitOnImprisonment(World world, CharacterCold captive)
    {
        if (captive.IsPlayer || world.Squads.Find(captive.SquadId) is not { Members.Count: > 1 } squad) return;
        if (squad.Faction >= 0 && _data.IsPlayerFaction(world, squad.Faction)) return;

        SplitCaptives(world, squad, FromOf(world, squad), unloading: false);
    }

    /// <summary>
    /// Splits the member carried away off each squad without a platoon whose own place has been outside the loaded zones for
    /// <see cref="OutOfZoneSeconds"/>, as the original does for every platoon (<c>FUN_1404febd0</c>, <c>FUN_14079c600</c>, <b>Verified</b>). Such a
    /// wild squad leaves with its site only, which the member carried beside the player keeps in the world (<see cref="AnyMemberActive"/>), and a
    /// save files him in it, far from his carrier (#4873). A squad with a platoon is tested in <see cref="StepLoaded"/>, a town's as its town
    /// unloads (<see cref="UnloadSquad"/>). Serial.
    /// </summary>
    void SplitCarriedAway(World world)
    {
        var table = world.Characters;
        _leftByCarriedNow.Clear();
        foreach (int slot in table.Slots(ColdColumn.Carried))
        {
            if (table.Next[slot].Alive && table.Cold(slot) is { } cold && LeftByCarried(world, cold)) _leftByCarriedNow.Add(cold.SquadId);
        }

        if (_leftByCarried.Count > 0)
            foreach (int id in _leftByCarried.Keys.Where(id => !_leftByCarriedNow.Contains(id)).ToList()) _leftByCarried.Remove(id);

        long grace = (long)Math.Ceiling(OutOfZoneSeconds / world.TickSeconds);
        foreach (int id in _leftByCarriedNow)
        {
            if (_leftByCarried.TryAdd(id, world.Tick) || world.Tick - _leftByCarried[id] < grace) continue;

            _leftByCarried.Remove(id);
            if (world.Squads.Find(id) is { Members.Count: > 1 } squad) SplitCaptives(world, squad, FromOf(world, squad), unloading: false);
        }
    }

    /// <summary>
    /// Whether <paramref name="cold"/> is carried away (<see cref="CarriedAway"/>) from a squad of no town and no platoon that stands outside the
    /// loaded zones, by its own place (<see cref="PlatoonPosition"/>), and is not held there by a player character it carries
    /// (<see cref="PlayerCarryKeepsLoaded"/>). Player squads keep their membership.
    /// </summary>
    bool LeftByCarried(World world, CharacterCold cold)
    {
        if (cold.IsPlayer || world.Squads.Find(cold.SquadId) is not { Members.Count: > 1, Town: < 0, PlatoonId: < 0 } squad) return false;
        if (squad.Faction >= 0 && _data.IsPlayerFaction(world, squad.Faction)) return false;
        if (!CarriedAway(world, cold) || PlayerCarryKeepsLoaded(world, squad)) return false;

        var at = PlatoonPosition(world, squad, new Vector2(squad.Position.X, squad.Position.Z));
        return !ZoneActivation.InLoadedBox(at.X, at.Y, _active);
    }

    /// <summary>
    /// A replaced shop vendor (the server's vendor respawn, <see cref="ShopVendorRespawn"/>) still in its shop squad, carried off or lying away,
    /// leaves it as a captive leaves (<see cref="SplitOff"/>): a squad and platoon of its own where it is, with the captured NPC package. Serial.
    /// </summary>
    internal void SplitOffMember(World world, Squad squad, CharacterId id)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold || !squad.Members.Contains(id)) return;

        SplitOff(world, squad, FromOf(world, squad), id, cold, table.Next[slot].Position);
    }

    /// <summary>
    /// What a split off a squad in the world takes from it: its platoon's origin, template, faction, key and persistence, or without a platoon its
    /// town, template, faction and pin.
    /// </summary>
    SplitFrom FromOf(World world, Squad squad) =>
        world.Platoons.Find(squad.PlatoonId) is { } p
            ? new SplitFrom(p.Origin, p.TemplateId, p.Faction, p.Key, PersistentPlatoon(p))
            : new SplitFrom(squad.Town, squad.TemplateId, squad.Faction, 0, squad.Pinned);

    /// <summary>
    /// The split at unload (<c>FUN_14079c1c0</c>, <b>Verified</b>; a squad with 2 or more members): each imprisoned member, and each one carried
    /// away (<see cref="CarriedAway"/>) or, under <see cref="KeepDowned"/>, left knocked out in the loaded zones (<see cref="LeftDown"/>), goes into a squad and platoon of its own, same faction and template, at its place, loaded (it then keeps or
    /// loses its zone by its own test), with the captured NPC package (the slave-only one for a slave); persistent when the old platoon is or the
    /// member is unique. A persistent platoon left with just that member keeps it (reused). With <paramref name="unloading"/> false (at caging, and
    /// before a platoon out of the zones is thinned or kept in view), read the current positions, skip slaves with a loaded master and leave downed
    /// members alone unless they are also captives; an unload skips the slaves of a pen (<see cref="InOwnPen"/>). Those left knocked out by a squad
    /// with no home town go together into one squad that goes on as theirs did (<see cref="SplitDowned"/>). Serial.
    /// </summary>
    void SplitCaptives(World world, Squad squad, SplitFrom from, bool unloading = true)
    {
        var table = world.Characters;
        Squad? downed = null;
        foreach (var id in squad.Members.ToArray())
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;
            if (cold.SlaveState == 1 && (unloading ? InOwnPen(world, squad, cold) : Kidnap.ObedientSlave.OwnerOf(world, cold) is not null))
                continue;

            var at = unloading ? table.Previous[slot].Position : table.Next[slot].Position;
            bool captive = IsCaptive(world, cold);
            if (!captive && !(unloading && LeftDown(cold, at))) continue;
            if (squad.Members.Count == 1 && from.Persistent) break;

            if (captive || squad.Town >= 0 || cold.SlaveState == 1) SplitOff(world, squad, from, id, cold, at);
            else downed = SplitDowned(world, squad, from, id, cold, at, downed);
        }
    }

    /// <summary>
    /// Whether <paramref name="cold"/>, a slave of <paramref name="squad"/>, sits caged in its squad's own town and has an owner, so its town's
    /// unload leaves it in its squad (#4344). The original skips every slave whose owner's platoon is active (<c>FUN_14079c1c0</c>, <b>Verified</b>)
    /// and its saves hold the pens whole after their town was left (<b>Observed</b>). Engine choices: an owner stored a moment earlier, or one of a
    /// save not made yet, still counts, as here the squads of a town leave one after another; and a slave carried off or caged elsewhere is split
    /// off, so it stays where the player has it when its town leaves.
    /// </summary>
    static bool InOwnPen(World world, Squad squad, CharacterCold cold)
    {
        if (squad.Town < 0 || !cold.IsImprisoned || !cold.CarriedBy.IsNone) return false;
        if (cold.InWhat is not { } cage || world.Fixtures.Find(cage)?.Site != squad.Town) return false;
        if (Kidnap.ObedientSlave.OwnerOf(world, cold) is not null || Crime.ArrestSystem.SavedOwnerPlatoon(world, cold) is not null) return true;

        return cold.SlaveMaster >= 0 && EveryStored(world).Any(s => s.SquadId == cold.SlaveMaster && s.Members.Count > 0);
    }

    /// <summary>
    /// Whether <paramref name="squad"/> is one slave of a pen that was taken apart: alone in the platoon it was split off into as a slave (it has the
    /// slave-only package, and once free it would go back to its pen's squad, <see cref="RejoinSeparated"/>), or left alone in the pen's own while
    /// others split off it live.
    /// </summary>
    internal bool OfSplitPen(World world, Squad squad)
    {
        if (squad.Members.Count != 1 || !world.Characters.TryResolveNext(squad.Members[0], out int slot)) return false;
        if (world.Characters.Cold(slot) is not { SlaveState: 1 } || world.Platoons.Find(squad.PlatoonId) is not { } p) return false;
        if (SplitOff(p)) return p.Package == SlaveOnlyPackage || squad.Ai?.Current?.Id == SlaveOnlyPackage;

        return p.SlaveCreated && world.Platoons.All.Any(q => SeparatedPlatoon(world, q) == p.Id && RunsHeld(q) && LivingOf(world, q) > 0);
    }

    /// <summary>
    /// Removes <paramref name="squad"/> and its platoon after its last member left it for a squad of its own (<see cref="OfSplitPen"/>).
    /// </summary>
    internal void RemoveEmptied(World world, Squad squad)
    {
        if (squad.Members.Count == 0 && world.Platoons.Find(squad.PlatoonId) is { } p) Despawn(world, p, release: false, why: PlatoonGone.NoMembers);
    }

    /// <summary>
    /// The bodies of a wiped town squad leaving the world that only the server's vendor or boss respawn keeps to be made afresh: each one in the
    /// loaded zones or in view goes into a squad of its own, a last one too (engine choice). They stay in the world by their own places, as the
    /// original leaves those of a platoon it declared dead (<see cref="ThinOutOfZone"/>), and the emptied home can leave, which the respawn waits
    /// for (<see cref="BossRespawn"/>): a body held in a cage never decays. Serial.
    /// </summary>
    void SplitBodies(World world, Squad squad)
    {
        var table = world.Characters;
        var from = FromOf(world, squad);
        foreach (var id in squad.Members.ToArray())
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;

            var at = table.Next[slot].Position;
            if (!OutOfZone(at) || InView(world, slot)) SplitOff(world, squad, from, id, cold, at);
        }
    }

    /// <summary>
    /// The Meitou <see cref="KeepDowned"/> clause of the split: a living member lying knocked out inside the loaded zones (<see cref="OutOfZone"/>),
    /// such as a guard carried off and put down, is split off as a carried one is instead of leaving with his squad (#1085; the original keeps
    /// him only while he is on screen, <see cref="MemberInView"/>).
    /// </summary>
    bool LeftDown(CharacterCold cold, Vector3 at) =>
        KeepDowned && cold.DiedTick < 0 && cold.Medical is { Incapacitated: true, Dead: false } && !OutOfZone(at);

    /// <summary>
    /// The carried clause of the split (<c>FUN_14079c1c0</c>, <b>Verified</b>): a member carried by a character it does not regard as friendly (vfunc
    /// <c>0x3f0</c>; here the same faction or an allied one), or by one of the player's faction, whatever the relation. A squad mate carrying a
    /// wounded mate home is not split.
    /// </summary>
    internal bool CarriedAway(World world, CharacterCold c)
    {
        var table = world.Characters;
        if (c.CarriedBy.IsNone || !table.TryResolveNext(c.CarriedBy, out int slot) || table.Cold(slot) is not { } carrier) return false;

        if (carrier.IsPlayer || carrier.Faction >= 0 && _data.IsPlayerFaction(world, carrier.Faction)) return true;

        var relations = _data.Relations;
        bool friend = carrier.Faction == c.Faction
            || relations.Knows(carrier.Faction) && relations.Knows(c.Faction) && relations.IsAlly(c.Faction, carrier.Faction);
        return !friend;
    }

    /// <summary>
    /// Splits off a member left knocked out by a squad with no home town (<see cref="LeftDown"/>): into a squad of its own, or into
    /// <paramref name="downed"/>, the one its mates left behind with it are in already. That squad runs its template's packages, as the one it left
    /// did (engine choice, as the switch is Meitou's own): nobody holds these, and a homeless squad that is not kept leaves them no squad to go back
    /// to, so with the captured NPC package they stood where they woke for ever (#3652). Returns the squad they are in.
    /// </summary>
    Squad SplitDowned(World world, Squad squad, SplitFrom from, CharacterId id, CharacterCold cold, Vector3 at, Squad? downed)
    {
        if (downed is null) return SplitOff(world, squad, from, id, cold, at, captured: false);

        Leave(world, squad, id, cold);
        cold.SquadId = downed.Id;
        cold.Role = (int)SquadRole.Squad1;
        cold.Ai = null;
        downed.Members.Add(id);
        downed.SpawnSize++;
        if (world.Platoons.Find(downed.PlatoonId) is { } p)
        {
            p.Size++;
            p.Persistent |= UniqueCharacters.IsUnique(_data.Db.Find(cold.RecordId));
        }

        return downed;
    }

    /// <summary>
    /// Whether <paramref name="p"/> is a squad <see cref="SplitDowned"/> made this session, no captive's: a homeless squad as those of its sector
    /// are, so the sector's limit counts it (<see cref="SectorKeepsAnother"/>), as it does once a save has been loaded.
    /// </summary>
    bool LeftBehind(Platoon p) =>
        p is { Saved: null, Origin: < 0, SlaveCreated: false, Captive: false, Campaign: null } && SplitOff(p)
            && !RunsHeld(p);

    /// <summary>
    /// Whether <paramref name="p"/> is someone a player laid in a bed: every living member is in one, and it was split off its squad or dialogue gave
    /// it its AI (<see cref="PlatoonContracts.AiOf"/>: bought, bailed or freed, also once that contract is over). Out of the world it lies there until
    /// a player is back (#4759). A squad that went to bed by itself is none. Any thread: reads this platoon and its squad only.
    /// </summary>
    static bool LaidInBed(World world, Platoon p)
    {
        if (!SplitOff(p) && PlatoonContracts.AiOf(world, p) is null) return false;
        if (p.SquadId >= 0 && world.Squads.Find(p.SquadId) is { } squad) return AllInBed(world, squad);
        if (p.Stored is { } stored) return AllInBed(stored);

        return p.Saved is { } saved && AllInBed(saved.Members.Where(m => !m.Gone && !m.IsDead)
            .Select(m => m.Cold?.InSomething ?? Saving.HeldSave.StateOf(m.Source.GameState)));
    }

    /// <summary>
    /// Whether every living member of a squad in the world lies in a bed.
    /// </summary>
    static bool AllInBed(World world, Squad squad) =>
        AllInBed(squad.Members.Where(m => Living(world, m)).Select(m => world.Characters.Cold(m.Slot)!.InSomething));

    /// <summary>
    /// The same for a squad kept as its characters.
    /// </summary>
    static bool AllInBed(StoredSquad stored) =>
        AllInBed(stored.Members.Where(m => m.Cold.Medical is not { Dead: true }).Select(m => m.Cold.InSomething));

    /// <summary>
    /// Whether <paramref name="living"/>, what each living member is held in, holds someone and nothing but beds.
    /// </summary>
    static bool AllInBed(IEnumerable<Locks.HeldState> living)
    {
        bool someone = false;
        foreach (var held in living)
        {
            if (held != Locks.HeldState.Bed) return false;
            someone = true;
        }

        return someone;
    }

    /// <summary>
    /// Whether <paramref name="p"/> runs the captured NPC package, by its name as a split gives it or by its id as an unload notes it.
    /// </summary>
    bool RunsCaptured(Platoon p) => p.Package is { } package && (package == CapturedPackage || package == PackageNamed(CapturedPackage));

    /// <summary>
    /// Whether <paramref name="p"/> was split off as a captive or a slave and still runs the package it got then: the captured NPC one, or the
    /// slave-only one a slave got.
    /// </summary>
    bool RunsHeld(Platoon p) => RunsCaptured(p) || p.Package == SlaveOnlyPackage && SplitOff(p);

    /// <summary>
    /// Whether <paramref name="squad"/> has the captured NPC package or the slave-only one as its current package. The platoon of a loaded save
    /// notes one of its template's until it unloads.
    /// </summary>
    bool RunsHeldNow(Squad squad) =>
        squad.Ai?.Current is { } running && (running.Id == SlaveOnlyPackage || running.Id == PackageNamed(CapturedPackage));

    /// <summary>
    /// Whether <paramref name="cold"/> is away from its squad: still in the one a captive or slave was split off into (<see cref="RunsHeld"/>), held
    /// or not, or with most of its living squad mates in the world farther off than <see cref="RejoinDistanceSquared"/> (two taken together are
    /// both away), or without any, or in a squad split off another, and outside its home town (engine choice). The server's rules that refit NPCs
    /// wait until it is back.
    /// </summary>
    internal bool AwayFromSquad(World world, CharacterCold cold)
    {
        var table = world.Characters;
        if (world.Squads.Find(cold.SquadId) is not { } squad || !table.TryResolveNext(cold.Id, out int slot)) return false;
        var platoon = world.Platoons.Find(squad.PlatoonId);
        if (platoon is not null && SplitOff(platoon))
            return RunsHeld(platoon) || RunsHeldNow(squad) || !Crime.CrimeSystem.StandsInHomeTown(world, cold);

        int near = 0, far = 0;
        foreach (var id in squad.Members)
        {
            if (id == cold.Id || !table.TryResolveNext(id, out int mate) || table.Cold(mate) is not { Medical.Dead: false }) continue;
            if (Vector3.DistanceSquared(table.Next[slot].Position, table.Next[mate].Position) < RejoinDistanceSquared) near++;
            else far++;
        }

        return near + far > 0 ? far > near : !Crime.CrimeSystem.StandsInHomeTown(world, cold);
    }

    /// <summary>
    /// Takes member <paramref name="id"/> off the squad it is split from, which gets a new leader when it was the leader.
    /// </summary>
    static void Leave(World world, Squad squad, CharacterId id, CharacterCold cold)
    {
        squad.Members.Remove(id);
        if (squad.Leader == id) squad.Leader = SquadRegistry.Successor(squad.Members, world.Characters);
        world.Saved?.Leave(cold);
    }

    /// <summary>
    /// Moves member <paramref name="id"/> out of <paramref name="squad"/> into a new loaded squad and platoon at <paramref name="at"/> running the
    /// captured NPC package (the slave-only one for a slave), or without <paramref name="captured"/> its template's. Returns the new squad.
    /// </summary>
    Squad SplitOff(World world, Squad squad, SplitFrom from, CharacterId id, CharacterCold cold, Vector3 at, bool captured = true)
    {
        var np = new Platoon
        {
            Id = world.Platoons.NextId(),
            Origin = from.Origin,
            TemplateId = from.TemplateId,
            Faction = from.Faction,
            Key = from.Key ^ (ulong)(squad.Members.Count + 1) * 0x9E3779B97F4A7C15UL,
            Size = 1,
            Position = new Vector2(at.X, at.Z),
            State = PlatoonState.Loaded,
            DwellLeft = 5,
            Persistent = from.Persistent || UniqueCharacters.IsUnique(_data.Db.Find(cold.RecordId)),
        };
        NoteSeparated(np, squad, world.Platoons.Find(squad.PlatoonId));
        string? package = !captured ? squad.Ai?.Current?.Id : cold.SlaveState == 1 ? SlaveOnlyPackage : CapturedPackage;
        var made = new Squad
        {
            Id = world.Squads.NextId(),
            TemplateId = squad.TemplateId,
            Name = squad.Name,
            Faction = squad.Faction,
            Town = squad.Town,
            PlatoonId = np.Id,
            Position = at,
            HomeCentre = new Vector2(at.X, at.Z),
            HomeRadius = squad.HomeRadius,
            SpawnSize = 1,
            SavedAi = captured && PackageNamed(package!) is { } found ? new Saving.AiSave(null, 0, found) : null,
        };

        Leave(world, squad, id, cold);

        cold.SquadId = made.Id;
        cold.Ai = null;
        made.Members.Add(id);
        made.Leader = id;
        np.SquadId = made.Id;
        np.Package = package;
        world.Squads.Add(made);
        world.Platoons.Add(np);
        return made;
    }

    /// <summary>
    /// Whether <paramref name="squad"/>, leaving the world, is a split-off captive's or slave's that nobody holds any more and that has no squad to
    /// go back to: it runs the package of the split (<see cref="RunsHeld"/>), the platoon it was split from is gone, and its members are free
    /// (<see cref="Free"/>). It would stand where it is for ever, and the original despawns it as it leaves (it keeps no such platoon), so the
    /// Meitou switches do not keep it either (#3652: saves hold members of homeless squads that were left behind knocked out; #3911: slaves that
    /// escaped). A persistent platoon and one a code mod holds stay.
    /// </summary>
    bool Stranded(World world, Platoon p, Squad squad)
    {
        if (!RunsHeld(p) || p.ModSpawned || OriginalKeeps(p) || DespawnVetoed(world, p)) return false;
        if (p.SeparatedFromSquad >= 0 && world.Squads.Find(p.SeparatedFromSquad) is not null) return false;
        if (world.Platoons.Find(SeparatedPlatoon(world, p)) is not null) return false;

        var table = world.Characters;
        return squad.Members.TrueForAll(m => !table.TryResolveNext(m, out int slot) || table.Cold(slot) is not { } cold || Free(cold));
    }

    /// <summary>
    /// The squared distance within which a separated squad's members go back to the squad they were split from (<c>DAT_1416e3210</c>,
    /// <b>Verified</b>; about 3226).
    /// </summary>
    public const float RejoinDistanceSquared = 1.0404496e7f;

    /// <summary>
    /// The merge of the separated squads (<c>ActivePlatoon::periodicUpdate</c> <c>FUN_1404ff060</c>, <b>Verified</b>): a loaded platoon split from
    /// another squad that is in the world within <see cref="RejoinDistanceSquared"/> gives it back each member that is free (see
    /// <see cref="Rejoins"/>), clearing its escaped-prisoner and kidnap victim flags; a platoon left empty is removed. Not modelled: what the
    /// original queues when the parent is gone or a unique member moved (<b>Unknown</b>). Serial.
    /// </summary>
    void RejoinSeparated(World world)
    {
        foreach (var p in world.Platoons.All.ToArray())
        {
            if (p.State != PlatoonState.Loaded || world.Squads.Find(p.SquadId) is not { } squad) continue;
            if (SeparatedParent(world, p) is not { } parent || parent.Id == squad.Id) continue;
            if (PlaceOf(world, squad) is not { } here || PlaceOf(world, parent) is not { } there) continue;
            if (Vector3.DistanceSquared(here, there) >= RejoinDistanceSquared) continue;

            foreach (var id in squad.Members.ToArray())
            {
                if (!world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold || !Rejoins(cold)) continue;

                Rejoin(world, squad, parent, id, cold);
            }

            if (squad.Members.Count == 0) Despawn(world, p, release: false, why: PlatoonGone.NoMembers);
        }
    }

    /// <summary>
    /// Notes on a split-off platoon what it was split from: the old squad's platoon (or its squad when it has none), or what that one was itself
    /// split from (<c>FUN_14079c1c0</c> copies the old platoon's separated hand when it has one).
    /// </summary>
    static void NoteSeparated(Platoon made, Squad squad, Platoon? old)
    {
        if (old is { SeparatedFrom: >= 0 } or { SeparatedFromSquad: >= 0 })
        {
            (made.SeparatedFrom, made.SeparatedFromSquad) = (old.SeparatedFrom, old.SeparatedFromSquad);
            return;
        }

        if (old is not null) made.SeparatedFrom = old.Id;
        else made.SeparatedFromSquad = squad.Id;
    }

    /// <summary>
    /// A town's first unload gives its squads platoons. Keep their new ids even for members split during this unload or still in a cage elsewhere.
    /// </summary>
    static void BindSeparatedParents(World world, Dictionary<int, int> parents)
    {
        if (parents.Count == 0) return;

        foreach (var child in world.Platoons.All)
        {
            if (child.SeparatedFromSquad < 0 || !parents.TryGetValue(child.SeparatedFromSquad, out int parent)) continue;

            child.SeparatedFrom = parent;
            child.SeparatedFromSquad = -1;
        }
    }

    /// <summary>
    /// The platoon a platoon was split from: the one noted at the split, or the one a save's <c>separated</c> hand names; -1 for none.
    /// </summary>
    internal static int SeparatedPlatoon(World world, Platoon p)
    {
        if (p.SeparatedFrom >= 0) return p.SeparatedFrom;
        if (p.Saved is not { } saved || world.Saved is not { } population) return -1;

        return population.PlatoonOf(world, saved.Separated, wild: false)?.Id ?? -1;
    }

    /// <summary>
    /// The squad a platoon was split from, when it is in the world.
    /// </summary>
    static Squad? SeparatedParent(World world, Platoon p)
    {
        if (p.SeparatedFromSquad >= 0) return world.Squads.Find(p.SeparatedFromSquad);

        return world.Platoons.Find(SeparatedPlatoon(world, p)) is { State: PlatoonState.Loaded } parent ? world.Squads.Find(parent.SquadId) : null;
    }

    /// <summary>
    /// Where a squad is: its leader, else its first member in the world (engine reading of the platoon's position).
    /// </summary>
    static Vector3? PlaceOf(World world, Squad squad)
    {
        var table = world.Characters;
        if (table.TryResolveNext(squad.Leader, out int leader)) return table.Next[leader].Position;

        foreach (var id in squad.Members)
            if (table.TryResolveNext(id, out int slot)) return table.Next[slot].Position;

        return null;
    }

    /// <summary>
    /// Whether a separated squad's member goes back (<c>FUN_1404ff060</c>, <b>Verified</b>): not carried, in nothing (<c>+0x2f8</c> = 0), not down
    /// (<see cref="CharacterFacts.Down"/>) and no slave (state 1); nor (Meitou) a vendor the server's vendor respawn replaced, whose shop has a new one
    /// (<see cref="CharacterCold.FormerVendor"/>), or a unique's old body the server's boss respawn replaced
    /// (<see cref="CharacterCold.FormerUnique"/>).
    /// </summary>
    static bool Rejoins(CharacterCold cold) => Free(cold) && !Replaced(cold);

    /// <summary>
    /// Whether a separated squad's member is free to go: not carried, in nothing, not down and no slave (see <see cref="Rejoins"/>).
    /// </summary>
    static bool Free(CharacterCold cold) =>
        cold.CarriedBy.IsNone && cold.InSomething == Locks.HeldState.None && !CharacterFacts.Down(cold) && cold.SlaveState != 1;

    /// <summary>
    /// Whether the server's vendor or boss respawn put another character in this one's place (Meitou).
    /// </summary>
    static bool Replaced(CharacterCold cold) => cold.FormerVendor || cold.FormerUnique;

    /// <summary>
    /// Takes the replaced vendors and uniques that got free out of the world for good, once nobody sees them (Meitou): with no squad to go back to
    /// (<see cref="Rejoins"/>) and only the captive package, they stood where they were freed for ever, and the save kept them. One still held,
    /// carried or down stays, and so does one in a fight, or under a contract (<see cref="Ai.Blackboard.Contract"/>): bought from slavery, bailed or
    /// freed, it follows the player who did it until that ends. Serial.
    /// </summary>
    void RemoveReplaced(World world)
    {
        if (world.Settings.Server is null) return;

        foreach (var p in world.Platoons.All.ToArray())
        {
            if (p.State != PlatoonState.Loaded || world.Squads.Find(p.SquadId) is not { Members.Count: > 0 } squad) continue;
            if (PlatoonContracts.ContractOf(world, p) is not null || !squad.Members.TrueForAll(id => LeavesForGood(world, id))) continue;

            Log($"{squad.Name}: {world.Characters.Cold(squad.Members[0].Slot)?.Name}, replaced and free, leaves the world");
            Despawn(world, p, release: false);
        }
    }

    /// <summary>
    /// Whether <see cref="RemoveReplaced"/> may take the character away: a living replaced NPC, free, not fighting and out of every player's view.
    /// </summary>
    static bool LeavesForGood(World world, CharacterId id)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || !table.Next[slot].Alive) return false;
        if (table.Cold(slot) is not { IsPlayer: false, InCombat: false, DiedTick: < 0 } cold) return false;

        return Replaced(cold) && Free(cold) && Bodies.MedicalClock.CameraSees(world, cold, table.Next[slot].Position, gigantic: false) != true;
    }

    /// <summary>
    /// Moves a separated squad's member back into the squad it was split from, without its escaped-prisoner and kidnap victim flags; its AI mind
    /// is made again for that squad.
    /// </summary>
    void Rejoin(World world, Squad squad, Squad parent, CharacterId id, CharacterCold cold)
    {
        cold.Escaped = false;
        cold.KidnapVictim = false;

        squad.Members.Remove(id);
        if (squad.Leader == id) squad.Leader = SquadRegistry.Successor(squad.Members, world.Characters);
        world.Saved?.Leave(cold);

        // A saved squad otherwise writes only its original members on the next save or unload.
        AdoptSaved(world, parent);
        cold.SquadId = parent.Id;
        cold.Ai = null;
        parent.Members.Add(id);
        if (parent.Leader.IsNone || cold.Role == (int)SquadRole.Leader && !cold.FormerUnique) parent.Leader = id;
    }

    /// <summary>
    /// Whether a platoon is persistent: set by the engine or its saved record, unless cleared since (a sale of its house clears it too).
    /// </summary>
    bool PersistentPlatoon(Platoon p) => !p.PersistentCleared && !p.MovedOut && Saving.PackageSave.OwnPersistent(p);

    /// <summary>
    /// The id of the AI_PACKAGE the original looks up by name (<c>FUN_1406bfe60</c>); null when the data has none.
    /// </summary>
    string? PackageNamed(string name) =>
        _data.Db.Find(name) is { Type: FcsRecordType.AiPackage } r
            ? r.StringId
            : _data.Db.OfType(FcsRecordType.AiPackage).FirstOrDefault(x => x.BaseName == name)?.StringId;
}
