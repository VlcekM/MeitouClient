using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Crime;

/// <summary>
/// The arrest system's disguises (docs/game/perception.md "Disguise"): the clothing level of the player's characters, the lookers that see through
/// it, and the faction a disguised character passes for.
/// </summary>
public sealed partial class ArrestSystem
{
    /// <summary>
    /// A disguise counts while its level is above this and it is not blown (<c>FUN_1407c0520</c>, <b>Verified</b>).
    /// </summary>
    public const float DisguiseWorks = 0.6f;
    /// <summary>
    /// A looker sees through a disguise within this distance (<c>SensoryData::disguiseMods</c>: 160000 squared, <b>Verified</b>).
    /// </summary>
    public const float DisguiseRange = 400;
    /// <summary>
    /// The seconds a looker's tooltip mark lasts (<c>disguiseMods</c>' 14.0, <b>Verified</b>).
    /// </summary>
    public const float MarkSeconds = 14;
    /// <summary>
    /// The marks: the uniform is the looker's faction's, the looker's faction owns the slave, the looker's squad knows the character (a grudge).
    /// </summary>
    public const int SameFactionMark = 0, SlaveOwnerMark = 1, KnowsMeMark = 2;
    /// <summary>
    /// The base seconds <c>a</c> of <c>SensoryData::disguiseMods</c> (<c>FUN_140856f00</c>, <b>Verified</b>): 5 for a working uniform disguise, 1 for
    /// an escaped or ex-slave.
    /// </summary>
    const float DisguiseBaseSeconds = 5, SlaveBaseSeconds = 1;

    /// <summary>
    /// The towns the location tests read (null: no town tests, every factor that needs one is left out).
    /// </summary>
    public PopulationData? Towns { get; set; }

    /// <summary>
    /// Reused set of <c>(looker, target)</c> pairs seen during one <see cref="Disguise"/> pass.
    /// </summary>
    readonly HashSet<(CharacterId, CharacterId)> _disguiseSeen = [];

    /// <summary>
    /// Per looker and disguised target: the see-through meter (through at above 1), filled while the looker sees the target and drained otherwise.
    /// </summary>
    readonly Dictionary<(CharacterId Looker, CharacterId Target), float> _disguiseMeters = [];

    /// <summary>
    /// The faction a looker takes <paramref name="c"/> for: its uniform's while the disguise works (<see cref="DisguiseWorks"/>, not blown), else its
    /// own.
    /// </summary>
    public static int SeenFaction(CharacterCold c) => WorkingDisguise(c) ? c.DisguiseFaction : c.Faction;

    /// <summary>
    /// Whether <paramref name="c"/>'s disguise works: a uniform faction, a level above <see cref="DisguiseWorks"/> and not blown.
    /// </summary>
    internal static bool WorkingDisguise(CharacterCold c) => c.DisguiseFaction >= 0 && c.DisguiseLevel > DisguiseWorks && c.RecentlyWanted <= 0;

    /// <summary>
    /// The clothing disguise (<c>AI::vfunc_9</c> <c>FUN_1405a51e0</c>, <b>Observed</b>): a uniform hat 0.4, a uniform body armour 0.4 (its faction
    /// replaces the hat's), uniform legs of that same faction 0.2; the faction is the last uniform piece's. No body armour, no legs, or two pieces of
    /// different uniforms make it a tenth.
    /// </summary>
    public (float Level, int Faction) DisguiseOf(Inventory? inv)
    {
        if (inv is null) return (0, -1);

        ItemInstance? headItem = null, bodyItem = null, legsItem = null;
        var items = inv.Items;
        for (int k = 0; k < items.Count; k++)
        {
            var item = items[k];
            if (headItem is null && item.Section == "head") headItem = item;
            else if (bodyItem is null && item.Section == "armour") bodyItem = item;
            else if (legsItem is null && item.Section == "legs") legsItem = item;
        }

        float level = 0;
        int faction = -1;
        bool mixed = false;
        int Uniform(ItemInstance? i) => i is null || i.Uniform.Length == 0 ? -1 : Crimes.Relations.IndexOf(i.Uniform);
        int hat = Uniform(headItem);
        if (hat >= 0) (level, faction) = (level + 0.4f, hat);
        if (bodyItem is null) mixed = true;
        else
        {
            int body = Uniform(bodyItem);
            if (faction >= 0 && faction != body) mixed = true;
            if (body >= 0) (level, faction) = (level + 0.4f, body);
        }
        if (legsItem is null) mixed = true;
        else
        {
            int legs = Uniform(legsItem);
            if (faction >= 0 && legs >= 0 && legs != faction) mixed = true;
            if (legs >= 0 && legs == faction) level += 0.2f;
        }
        return (mixed ? level * 0.1f : level, faction);
    }

    /// <summary>
    /// Once a scan: the player's characters' disguise levels, the marks' countdown, and every NPC looker within <see cref="DisguiseRange"/>, not in
    /// combat mode, that sees a working uniform disguise or a hidden-identity escaped/ex-slave (<c>FUN_140856f00</c>) filling its meter on it
    /// (<see cref="SeeThroughSeconds"/>; the original's spot meter, <c>FUN_140856cb0</c>). A meter that was full before this look, or a hidden-identity
    /// slave whose blown cooldown already runs, sees through it: with a bounty of the looker's faction the looker fires event 44 BOUNTY_SPOTTED, else
    /// the cover is blown for 250 s (<see cref="CharacterCold.RecentlyWanted"/>, the same status field). Unseen meters empty by dt / 260.
    /// </summary>
    void Disguise(World world, float seconds)
    {
        var table = world.Characters;
        var next = table.Next;
        var factions = table.FactionColumn;
        var seen = _disguiseSeen;
        seen.Clear();
        for (int s = 0; s < factions.Length; s++)
        {
            int f = factions[s];
            if (f < 0 || world.Players.Of(f) is null || !next[s].Alive || table.Cold(s) is not { } c) continue;

            (c.DisguiseLevel, c.DisguiseFaction) = c.Medical is { Dead: true } ? (0, -1) : DisguiseOf(c.Inventory);
            if (c.DisguiseMarks is { } marks)
                for (int m = 0; m < marks.Length; m++) marks[m] = MathF.Max(0, marks[m] - seconds);

            ScanSeeThrough(world, s, c, seconds, seen);
        }

        DrainDisguiseMeters(world, seconds, seen);
    }

    /// <summary>
    /// Scans all eligible NPC lookers around <paramref name="s"/> for the working-disguise and escaped/ex-slave branches of <c>FUN_140856f00</c>.
    /// </summary>
    void ScanSeeThrough(World world, int s, CharacterCold c, float seconds, HashSet<(CharacterId, CharacterId)> seen)
    {
        bool disguised = WorkingDisguise(c);
        float slaveLook = HiddenSlaveLevel(c);
        bool hiddenSlave = slaveLook > 0;
        if ((!disguised && !hiddenSlave) || !Spottable(world, s)) return;

        var table = world.Characters;
        var next = table.Next;
        var at = next[s].Position;
        var target = table.IdOf(s);
        bool secure = SecureLocation(world, c, at);

        var near = _nearLookers.Find(world, at, DisguiseRange);
        for (int k = 0; k < near.Count; k++)
        {
            int w = near[k];
            if (!CanSeeThroughLooker(world, s, w, at, out var wc)) continue;

            bool inFriendlyTown = InFriendlyTown(world, wc, next[w].Position);
            bool spotsSlave = hiddenSlave && SpotsHiddenSlave(world, w, wc, c, inFriendlyTown);
            if (!disguised && !spotsSlave) continue;

            float v = SuspectView(world, w, s, c, DisguiseRange);
            if (v <= 0 || Orders.Alertness(wc) <= 0) continue;   // no alertness: the meter empties (FUN_140856cb0)

            // Branch 2 (escaped / ex-slave) overwrites m and b even over a working uniform disguise (FUN_140856f00, 0x1408571a6).
            float level = spotsSlave ? 1 - slaveLook : c.DisguiseLevel;
            float baseSeconds = spotsSlave ? SlaveBaseSeconds : DisguiseBaseSeconds;
            float duration = SeeThroughSeconds(world, wc, target, c, v, secure, inFriendlyTown, level, baseSeconds);

            if (c.RecentlyWanted > 0)
            {
                SeeThrough(world, w, s, c, wc);
                if (!Spottable(world, s)) break;
                continue;
            }

            var key = (table.IdOf(w), target);
            seen.Add(key);
            float meter = _disguiseMeters.GetValueOrDefault(key);
            if (meter > 1)
            {
                SeeThrough(world, w, s, c, wc);
                _disguiseMeters.Remove(key);
                break;
            }

            _disguiseMeters[key] = meter + seconds / duration;
        }
    }

    /// <summary>
    /// Whether slot <paramref name="w"/> is an eligible awake, non-animal, non-player, non-combat looker within <see cref="DisguiseRange"/> of
    /// <paramref name="at"/> (<c>FUN_140856f00</c> entry guards).
    /// </summary>
    bool CanSeeThroughLooker(World world, int s, int w, Vector3 at, out CharacterCold wc)
    {
        wc = null!;
        var table = world.Characters;
        var next = table.Next;
        if (w == s || !next[w].Alive || next[w].Task == (byte)CharacterTask.Rest) return false;

        if (table.Cold(w) is not { IsPlayer: false, IsImprisoned: false, Medical.Incapacitated: false, CarriedBy.IsNone: true } cold
            || world.Players.Of(cold.Faction) is not null || !Crimes.Relations.Knows(cold.Faction) || SquadRegistry.IsAnimal(cold))
        {
            return false;
        }

        if (Vector3.DistanceSquared(next[w].Position, at) > DisguiseRange * DisguiseRange) return false;
        if (InCombatMode(world, w, cold)) return false;   // FUN_140856f00 returns at once: no look, the meter empties as unseen

        wc = cold;
        return true;
    }

    /// <summary>
    /// <c>StateBroadcastData::isHiddenIdentitySlave</c> (<c>0x140851a60</c>, <b>Verified</b> by disassembly): an owned escaped or ex-slave
    /// (<c>SlaveOwner >= 0</c>, <c>SlaveState > 1</c>) whose looks-like-slave level (<c>+0xf4</c>) is above 0; returns that level, or 0 otherwise.
    /// </summary>
    float HiddenSlaveLevel(CharacterCold c) =>
        c is { SlaveOwner: >= 0, SlaveState: > 1, Medical.Dead: not true } && Captives is { } captives
            ? captives.LooksLikeSlaveLevel(c)
            : 0;

    /// <summary>
    /// The escaped/ex-slave branch gate of <c>FUN_140856f00</c> (<c>0x14085710d..0x140857198</c>, <b>Verified</b> by disassembly): the looker's
    /// faction is not <c>anti slavery</c>, and either the target is an ex-slave (state 3) while the looker stands in a friendly non-player real town
    /// and holds event 40 (<c>Dialogue::hasDialogueEvent</c>, <c>0x140672a30</c>), or it is an escaped slave (state 2) and the looker holds event 36.
    /// </summary>
    bool SpotsHiddenSlave(World world, int w, CharacterCold wc, CharacterCold c, bool inFriendlyTown)
    {
        if (Crimes.Relations.Record(wc.Faction).AntiSlavery) return false;
        if (c.SlaveState == 3) return inFriendlyTown && HasSlaveEvent(world, w, EscapedExSlaveSpotted);

        return c.SlaveState == 2 && HasSlaveEvent(world, w, EscapingSlaveSpotted);
    }

    /// <summary>
    /// Whether the looker's dialogue set contains a line for <paramref name="ev"/> (<c>Dialogue::hasDialogueEvent</c>, <c>0x140672a30</c>); true in a
    /// world without a dialogue system.
    /// </summary>
    bool HasSlaveEvent(World world, int w, int ev) => Talk is null || Talk.SetOf(world, w).For(ev).Count > 0;

    /// <summary>
    /// Drains see-through meters not refreshed this sweep by <c>dt / 260</c> and drops empty or dead entries.
    /// </summary>
    void DrainDisguiseMeters(World world, float seconds, HashSet<(CharacterId, CharacterId)> seen)
    {
        var table = world.Characters;
        foreach (var key in _disguiseMeters.Keys.ToList())
        {
            if (seen.Contains(key)) continue;

            float left = _disguiseMeters[key] - seconds / Orders.SpotForgetSeconds;
            if (left <= 0 || !table.IsAlive(key.Looker) || !table.IsAlive(key.Target)) _disguiseMeters.Remove(key);
            else _disguiseMeters[key] = left;
        }
    }

    /// <summary>
    /// The seconds a looker takes to see through a disguise or hidden-identity slave (<c>disguiseMods</c>, <b>Verified</b> by disassembly):
    /// <c>a = baseSeconds + 40 x lerp(stealth, 1, 2) x level x factors</c> (the uniform is the looker's faction's x 0.6, its faction owns the slave
    /// x 0.5, its squad has a grudge on the character x 0.5, the character is inside the walls of a town that is not public x 0.75, the looker stands
    /// outside a friendly town of a real faction x 2); then the spot meter's time <c>lerp(v, 5a, a) x lerp(f, 4, 1)</c> with the looker's alertness f
    /// (<see cref="Orders.Alertness"/>). The looker's marks go on the character for the tooltip.
    /// </summary>
    float SeeThroughSeconds(
        World world, CharacterCold wc, CharacterId target, CharacterCold c, float v, bool secure, bool inFriendlyTown, float level, float baseSeconds)
    {
        float stealth = c.Stats is { } stats ? Math.Clamp(stats[StatsEnumerated.Stealth] * stats.Scale * 0.01f, 0, 1) : 0;
        float k = (1 + stealth) * level;
        if (Talk?.Memory.Find(world, wc.SquadId, target) is { } e && (e.Long & Dialogue.MemoryTag.HateMask) != 0)
        {
            k *= 0.5f;
            Mark(c, KnowsMeMark);
        }

        if (c.DisguiseFaction == wc.Faction)
        {
            k *= 0.6f;
            Mark(c, SameFactionMark);
        }

        if (c.SlaveOwner >= 0 && c.SlaveOwner == wc.Faction)
        {
            k *= 0.5f;
            Mark(c, SlaveOwnerMark);
        }

        if (secure) k *= 0.75f;
        if (!inFriendlyTown) k *= 2;

        float a = baseSeconds + 40 * k;
        return (5 * a + (a - 5 * a) * Math.Clamp(v, 0, 1)) * (4 + (1 - 4) * Orders.Alertness(wc));
    }

    /// <summary>
    /// Sets the looker tooltip mark <paramref name="mark"/> of <paramref name="c"/> to <see cref="MarkSeconds"/>.
    /// </summary>
    static void Mark(CharacterCold c, int mark) => (c.DisguiseMarks ??= new float[3])[mark] = MarkSeconds;

    /// <summary>
    /// A looker has seen through the disguise: event 44 when the character is wanted by the looker's faction, else blown for 250 s; neither when the
    /// looker regards the character as friendly by its real faction (slot 126 with the disguise unread, its love included; <c>FUN_140856f00</c>).
    /// </summary>
    void SeeThrough(World world, int w, int s, CharacterCold c, CharacterCold wc)
    {
        if (Crimes.RegardsFriendly(world, w, s)) return;

        if (CrimeSystem.BountyWith(world, s, wc.Faction, Crimes.Factions) > 0)
        {
            if (!FreeGuard(world, w)) return;
            if (Talks) Spotted(world, w, s, BountySpotted);
            else EngineArrest(world, w, s, c);
            return;
        }
        c.RecentlyWanted = CrimeSystem.RecentlyWantedSeconds;
    }

    /// <summary>
    /// "In secure location" (<b>engine reading</b> of <c>disguiseMods</c>' test on the status object's town: the town is not public,
    /// <c>Town::isPublic</c>, and the character is inside its walls, <c>amInsideTownWalls</c>): the town the point stands in is a placed one that is
    /// not public, or a player town that is not, and the point is inside its walls (the gate regions where known, else the town).
    /// </summary>
    public bool SecureLocation(World world, Vector3 at) =>
        Towns is { } data && Secure(world, data, Ai.AiSystem.TownAt(data, world, at), at);

    /// <summary>
    /// <see cref="SecureLocation(World, Vector3)"/> for <paramref name="c"/> standing at <paramref name="at"/>, by its status town as the original
    /// reads it (<see cref="Ai.AiSystem.HeldStatusTown(PopulationData, World, CharacterCold, Vector3)"/>).
    /// </summary>
    internal bool SecureLocation(World world, CharacterCold c, Vector3 at) =>
        Towns is { } data && Secure(world, data, Ai.AiSystem.HeldStatusTown(data, world, c, at), at);

    /// <summary>
    /// Whether <paramref name="town"/> is one that is not public and <paramref name="at"/> is inside its walls.
    /// </summary>
    static bool Secure(World world, PopulationData data, CampaignTown town, Vector3 at)
    {
        if (town.IsNone) return false;
        bool open = Population.TownTwins.IsPublic(world, data, town) ?? true;
        if (open) return false;
        var regions = world.Systems.OfType<Locks.LockSystem>().FirstOrDefault()?.Regions;
        return regions?.CodeAt(at) is not { } code || code < 0 || code > 0;
    }

    /// <summary>
    /// The looker is in a town of a real faction that is not the player's and is no nest, and is not hostile to that faction
    /// (<c>disguiseMods</c>' second test; the town is the looker's status town, <c>+0x88</c>).
    /// </summary>
    bool InFriendlyTown(World world, CharacterCold looker, Vector3 at)
    {
        if (Towns is not { } data) return true;
        int faction = looker.Faction;
        var town = Ai.AiSystem.HeldStatusTown(data, world, looker, at);
        if (town.Site < 0 || data.Sites[town.Site].Town.Type == TownType.Nest) return false;
        int owner = data.FactionOfSite(town.Site);
        var relations = Crimes.Relations;
        if (!relations.Knows(owner) || world.Players.Of(owner) is not null || relations.Record(owner).NotReal) return false;
        return owner == faction || !relations.Knows(faction) || !relations.IsHostile(faction, owner);
    }

    /// <summary>
    /// Adds the see-through meters in looker and target slot order to the world hash, only while there are any.
    /// </summary>
    void HashDisguise(ref StateHasher hasher)
    {
        if (_disguiseMeters.Count == 0) return;   // only while a looker watches a disguise, so worlds without them hash as before
        hasher.Add(0x4D747273);
        hasher.Add(_disguiseMeters.Count);
        foreach (var ((looker, target), meter) in _disguiseMeters.OrderBy(k => k.Key.Looker.Slot).ThenBy(k => k.Key.Target.Slot))
        {
            hasher.Add(looker);
            hasher.Add(target);
            hasher.Add(meter);
        }
    }
}