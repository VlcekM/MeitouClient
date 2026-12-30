using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Weather;

/// <summary>
/// What the weather does to characters (docs/formats/weather.md "Effects on characters"; the character's weather update <c>FUN_1405cf790</c>,
/// <b>Verified</b> by decompilation). For each living person with a body (an animal has no weather update) every <see cref="EveryTicks"/> ticks, in
/// the slow-world phase (serial), with that many ticks of character time:
/// <list type="number">
/// <item>Acid, unless the race is immune to it: swimming (water state 3) in a region with <c>acidic water</c> burns every part; otherwise, outdoors,
/// standing (not down or carried), not in a bed or cage and with an empty boots slot, <c>acidic ground</c> burns the legs.</item>
/// <item>Local effects: an outdoor character within an affecting unit's radius takes its burning or gas (dust units do nothing here).</item>
/// <item>The region's weather, while exposed (outdoors or on top of a building) and not immune: its kind and strength go on the character for sight
/// and hearing (<see cref="CharacterCold.Weather"/>); a dust storm sets the medical dust value (accuracy), acid rain burns every part. Rain, burning
/// and gas weathers only do the first.</item>
/// </list>
/// Protection is the sum of the worn pieces' <c>weather protection amount</c> for the kind. A player character that is hurt gets the status notice
/// ("Acid!", "Dust Storm (N% protection)"..., <see cref="CharacterCold.WeatherNotice"/>, cleared at the start of each update as the original clears
/// it), and any character that is hurt fires its dialogue event (61 acid feet, 62 acid rain, 63 acid water, 65 poison gas, 69 burning) at
/// <see cref="Talk"/>. Acid rain is stopped by a shelter (<see cref="Sheltered"/>), and a code mod can shelter any place
/// (<see cref="IShelterSource"/>). Not modelled: the eye-shielding overlay animation, the smoke effect on a burnt character and the global switch
/// at <c>DAT_142134690+0x2f0</c> that skips it all (<b>Unknown</b>).
/// </summary>
public sealed class WeatherSystem(GameConstants constants) : ITickSystem
{
    /// <summary>
    /// The CONSTANTS the acid, burning and gas harm reads.
    /// </summary>
    public GameConstants Constants { get; } = constants;

    /// <summary>
    /// The dialogue system the hurt characters' events go to (null: none are fired).
    /// </summary>
    public Dialogue.DialogueSystem? Talk { get; set; }

    /// <summary>
    /// The records, to read <c>is shelter</c> of the built sites (null: none of them shelters).
    /// </summary>
    public Data.GameDatabase? Db { get; set; }

    /// <summary>
    /// The buildings' collision, for the roofs of the level's shelters (null: none of them shelters; the combat system's,
    /// <see cref="Combat.CombatSystem.Buildings"/>).
    /// </summary>
    public Ragdolls.IRagdollEnvironment? Buildings { get; set; }

    /// <summary>
    /// What reads the roof of a built shelter (<see cref="Perception.ISightSource.RoofAt"/>; null: no built site shelters).
    /// </summary>
    internal Perception.ISightSource? SightSource { get; set; }

    /// <summary>
    /// The dialogue events' pause per character and event, in seconds (<b>engine choice</b>). The original fires its weather events every tick the
    /// effect hurts and relies on the event's own refusals (<c>FUN_140684990</c>: the owner already talking, the lines' repetition limits); here a
    /// character that was just offered an event is not offered it again for this long, so a long storm costs one attempt per period instead of one
    /// per tick.
    /// </summary>
    public const float EventPause = 8;

    /// <summary>
    /// The event numbers of the weather (docs/game/dialogue.md): acid feet, acid rain, acid water, poison gas, burning.
    /// </summary>
    public const int AcidFeetEvent = 61, AcidRainEvent = 62, AcidWaterEvent = 63, GasEvent = 65, BurningEvent = 69;

    /// <summary>
    /// How far a built shelter's position may be from the character for its roof to be tested (<b>engine choice</b>, a cheap first test).
    /// </summary>
    public const float ShelterReach = 120;

    /// <summary>
    /// The roof must be more than this over the character's feet (the original's <c>+10</c>).
    /// </summary>
    public const float RoofClearance = 10;

    /// <summary>
    /// How far over the character the original's shelter ray starts.
    /// </summary>
    const float ShelterRayHeight = 1000;

    /// <summary>
    /// Meitou (<b>engine choice</b>): a character is updated every this many ticks, on its slot's turn, with that many ticks of time (the original
    /// updates each one every frame); the harm is the same, it lands in steps of a sixth of a game second.
    /// </summary>
    public const int EveryTicks = 5;

    /// <summary>
    /// Per character and dialogue event: the tick before which it does not fire again (cleared past 4096 entries).
    /// </summary>
    readonly Dictionary<(CharacterId, int), long> _eventAfter = [];
    /// <summary>
    /// The built shelters last gathered (<see cref="Shelters"/>).
    /// </summary>
    KnownShelters? _shelters;

    /// <summary>
    /// The shelters among the world's sites and camp buildings at one <see cref="BuildingRegistry.Revision"/> and
    /// <see cref="Population.NestBuildings.Revision"/>.
    /// </summary>
    sealed record KnownShelters(World Of, long Sites, long Camps, BuiltShelter[] All);

    /// <summary>
    /// A shelter that is no part of the level: a site the player builds (<paramref name="Site"/>), else a standing camp's.
    /// </summary>
    readonly record struct BuiltShelter(string Record, string Id, Vector3 Position, Quaternion Rotation, BuildSite? Site)
    {
        /// <summary>
        /// Whether it stands: a camp's does, a site's once it is built and until it is destroyed.
        /// </summary>
        public bool Stands => Site is null or { Complete: true, Destroyed: false, Ruined: false };
    }

    /// <summary>
    /// Reused per-chunk event lists collected in parallel during <see cref="SlowWorld"/> and fired serially in slot order.
    /// </summary>
    List<(int Slot, int Event)>[] _chunkEvents = [];

    /// <summary>
    /// Slots per parallel chunk in <see cref="SlowWorld"/>.
    /// </summary>
    const int SlotsPerChunk = 128;

    /// <summary>
    /// Tick for which <see cref="CollectSlowWorldChunk"/> already processed weather updates in the unified parallel pass (-1: none).
    /// </summary>
    long _collectedTick = -1;

    /// <summary>
    /// Number of chunks populated during the current unified parallel collect pass.
    /// </summary>
    int _collectedChunks;

    /// <summary>
    /// Weather source cached for the active unified collect pass.
    /// </summary>
    IWeatherSource? _collectSource;

    /// <summary>
    /// Active weather zones cached for the active unified collect pass.
    /// </summary>
    IReadOnlyList<WeatherAffectZone>? _collectZones;

    /// <summary>
    /// Prepares per-chunk event buckets for the unified parallel slow-world collect pass; returns true if weather work is due.
    /// </summary>
    internal bool BeginSlowWorldCollect(World world, int chunks)
    {
        if (world.Weather is not { } source) return false;

        _collectSource = source;
        _collectZones = source.Zones;
        _collectedChunks = chunks;
        _collectedTick = world.Tick;
        if (_chunkEvents.Length < chunks)
        {
            int old = _chunkEvents.Length;
            Array.Resize(ref _chunkEvents, chunks);
            for (int c = old; c < chunks; c++) _chunkEvents[c] = [];
        }

        for (int c = 0; c < chunks; c++) _chunkEvents[c].Clear();
        return true;
    }

    /// <summary>
    /// Processes weather updates for slots in <c>[from, to)</c> whose turn falls on this tick, recording any hurt dialogue events in
    /// <see cref="_chunkEvents"/>[<paramref name="chunk"/>].
    /// </summary>
    internal void CollectSlowWorldChunk(World world, int chunk, int from, int to)
    {
        int phase = (int)(world.Tick % EveryTicks);
        int first = from + (phase - from % EveryTicks + EveryTicks) % EveryTicks;
        if (first >= to) return;

        float dt = world.TickSeconds * EveryTicks;
        var source = _collectSource!;
        var zones = _collectZones!;
        var bucket = _chunkEvents[chunk];
        for (int i = first; i < to; i += EveryTicks)
        {
            Bodies.HealthObservers.Before(world, i);
            Update(world, source, zones, i, dt, bucket);
            Bodies.HealthObservers.After(world, i, Bodies.HealthChangeKind.Environment);
        }
    }

    /// <summary>
    /// Updates every living character whose turn it is (<see cref="EveryTicks"/>) with that many ticks of the weather, running per-character work
    /// across the world's worker pool (or draining the unified parallel slow-world collect pass) and firing any resulting dialogue events serially in
    /// ascending slot order.
    /// </summary>
    public void SlowWorld(World world)
    {
        if (_collectedTick == world.Tick)
        {
            _collectedTick = -1;
            _collectSource = null;
            _collectZones = null;
            for (int c = 0; c < _collectedChunks; c++)
            {
                var bucket = _chunkEvents[c];
                for (int k = 0; k < bucket.Count; k++) FireHurtEvent(world, bucket[k].Slot, bucket[k].Event);
            }

            return;
        }

        if (world.Weather is not { } source) return;

        var table = world.Characters;
        int highWater = table.HighWater;
        int phase = (int)(world.Tick % EveryTicks);
        if (phase >= highWater) return;

        float dt = world.TickSeconds * EveryTicks;
        var zones = source.Zones;
        int turns = (highWater - 1 - phase) / EveryTicks + 1;
        int chunks = (turns + SlotsPerChunk - 1) / SlotsPerChunk;
        if (chunks <= 1)
        {
            for (int i = phase; i < highWater; i += EveryTicks)
            {
                Bodies.HealthObservers.Before(world, i);
                Update(world, source, zones, i, dt, events: null);
                Bodies.HealthObservers.After(world, i, Bodies.HealthChangeKind.Environment);
            }

            return;
        }

        if (_chunkEvents.Length < chunks)
        {
            int old = _chunkEvents.Length;
            Array.Resize(ref _chunkEvents, chunks);
            for (int c = old; c < chunks; c++) _chunkEvents[c] = [];
        }

        for (int c = 0; c < chunks; c++) _chunkEvents[c].Clear();

        world.ParallelFor(chunks, chunk =>
        {
            var bucket = _chunkEvents[chunk];
            int from = chunk * SlotsPerChunk;
            int to = Math.Min(turns, from + SlotsPerChunk);
            for (int t = from; t < to; t++)
            {
                int i = phase + t * EveryTicks;
                Bodies.HealthObservers.Before(world, i);
                Update(world, source, zones, i, dt, bucket);
                Bodies.HealthObservers.After(world, i, Bodies.HealthChangeKind.Environment);
            }
        });

        for (int c = 0; c < chunks; c++)
        {
            var bucket = _chunkEvents[c];
            for (int k = 0; k < bucket.Count; k++) FireHurtEvent(world, bucket[k].Slot, bucket[k].Event);
        }
    }

    /// <summary>
    /// One character's weather update over <paramref name="dt"/> seconds: acid underfoot, the local effects, then the region's weather.
    /// </summary>
    void Update(World world, IWeatherSource source, IReadOnlyList<WeatherAffectZone> zones, int i, float dt, List<(int Slot, int Event)>? events)
    {
        var table = world.Characters;
        var next = table.Next;
        if (!next[i].Alive || table.Cold(i) is not { } cold) return;

        cold.Weather = WeatherAffecting.None;
        cold.WeatherStrength = cold.WeatherProtection = 0;
        cold.WeatherNotice = WeatherNotice.None;
        if (cold.Medical is not { Dead: false } medical || cold.Race is not { } race) return;

        // An animal's weather update is empty (CharacterAnimal's vtable slot is a bare return).
        if (Factions.SquadRegistry.IsAnimal(cold)) return;

        medical.ClearDust();

        var at = next[i].Position;
        if (source.At(at.X, at.Z) is not { } here) return;

        // A place a code mod closes in is as the inside of a building; under its roof alone only the region's weather is kept off.
        var shelter = world.Sight.Inside(i) ? Shelter.None : world.Shelters.At(world, at);
        bool outdoors = world.Sight.Outdoors(i) && shelter != Shelter.Enclosed;

        // The harm below scales with the step's time, so the code mods' damage taken (docs/modding.md "Modifiers") scales the time it is given.
        float harm = dt * MathF.Max(0, Bodies.ModifierTable.Apply(cold, Bodies.BodyNumber.DamageTaken, 1));

        // Acid water and acid ground (immunity to WA_ACID covers both).
        if (!race.ImmuneTo(WeatherAffecting.Acid)) AcidUnderfoot(world, i, cold, medical, race, here, outdoors, harm, events);

        // Local effects: the last unit of each kind that reaches the character (a later one replaces an earlier one's strength).
        if (outdoors && zones.Count > 0) LocalEffects(world, i, cold, medical, race, zones, at, harm, events);

        if (shelter == Shelter.None) RegionWeather(world, i, cold, medical, race, here, at, harm, events);
    }

    /// <summary>
    /// Acid water burns every part of a swimmer; acid ground burns the legs of one standing barefoot outdoors.
    /// </summary>
    void AcidUnderfoot(
        World world, int i, CharacterCold cold, MedicalState medical, RaceData race, WeatherHere here, bool outdoors,
        float dt, List<(int Slot, int Event)>? events)
    {
        var table = world.Characters;
        var carrier = cold.CarriedBy;
        int water = cold.InSomething != Locks.HeldState.None ? 0
            : table.IsAlive(carrier) && table.Cold(carrier.Slot) is { } c ? c.WaterState : cold.WaterState;

        if (water == 3)
        {
            if (medical.AcidWater(dt * here.AcidicWater, Constants))
                Hurt(world, i, cold, WeatherNotice.AcidWater, 0, AcidWaterEvent, events);
        }
        else if (outdoors && !medical.Incapacitated && carrier.IsNone && cold.InSomething == Locks.HeldState.None && Barefoot(cold, race)
            && medical.AcidGround(dt * here.AcidicGround, race, Constants))
        {
            Hurt(world, i, cold, WeatherNotice.AcidFeet, 0, AcidFeetEvent, events);
        }
    }

    /// <summary>
    /// The burning and gas of the affecting units that reach the character, the last of each kind.
    /// </summary>
    void LocalEffects(
        World world, int i, CharacterCold cold, MedicalState medical, RaceData race, IReadOnlyList<WeatherAffectZone> zones,
        Vector3 at, float dt, List<(int Slot, int Event)>? events)
    {
        float burning = 0, gas = 0;

        foreach (var z in zones)
        {
            if (z.Affect is not (WeatherAffecting.Burning or WeatherAffecting.Gas)
                || Vector3.DistanceSquared(z.Position, at) > z.Radius * z.Radius)
            {
                continue;
            }

            if (z.Affect == WeatherAffecting.Burning) burning = z.Strength;
            else gas = z.Strength;
        }

        if (burning > 0 && !race.ImmuneTo(WeatherAffecting.Burning))
        {
            float p = Protection(cold, WeatherAffecting.Burning);
            if (medical.Burning(dt * burning, p)) Hurt(world, i, cold, WeatherNotice.Burning, p, BurningEvent, events);
        }

        if (gas > 0 && !race.ImmuneTo(WeatherAffecting.Gas))
        {
            float p = Protection(cold, WeatherAffecting.Gas);
            if (medical.Gas(dt * gas, p, Constants)) Hurt(world, i, cold, WeatherNotice.Gas, p, GasEvent, events);
        }
    }

    /// <summary>
    /// The region's weather on an exposed, not immune character: its kind and strength for the senses, a dust storm's dust, acid rain's burns.
    /// </summary>
    void RegionWeather(
        World world, int i, CharacterCold cold, MedicalState medical, RaceData race, WeatherHere here, Vector3 at,
        float dt, List<(int Slot, int Event)>? events)
    {
        var kind = here.Affect;
        if (kind == WeatherAffecting.None || world.Sight.Inside(i) || race.ImmuneTo(kind)) return;

        float protection = Protection(cold, kind);
        cold.Weather = kind;
        cold.WeatherStrength = here.Strength;
        cold.WeatherProtection = protection;

        if (kind == WeatherAffecting.DustStorm)
        {
            medical.DustStorm(here.Strength, protection);

            // The dust notice shows while the storm still reaches it through its gear: s x (1 - P) above 0 (FUN_140648ef0's caller reads the
            // stored value).
            if (cold.IsPlayer && here.Strength * (1 - protection) > 0)
                (cold.WeatherNotice, cold.WeatherNoticeProtection) = (WeatherNotice.Dust, protection);
        }
        else if (kind == WeatherAffecting.Acid && !Sheltered(world, at))
        {
            if (medical.AcidRain(dt, protection, Constants))
                Hurt(world, i, cold, WeatherNotice.AcidRain, protection, AcidRainEvent, events);
        }
    }

    /// <summary>
    /// A hurt character: the status notice for a player character, and the weather's dialogue event for any (<see cref="EventPause"/> apart).
    /// </summary>
    void Hurt(World world, int slot, CharacterCold cold, WeatherNotice notice, float protection, int ev, List<(int Slot, int Event)>? events)
    {
        if (cold.IsPlayer) (cold.WeatherNotice, cold.WeatherNoticeProtection) = (notice, protection);
        if (Talk is null) return;

        if (events is not null)
        {
            events.Add((slot, ev));
            return;
        }

        FireHurtEvent(world, slot, ev);
    }

    /// <summary>
    /// Fires a rate-limited weather hurt dialogue event serially for <paramref name="slot"/>.
    /// </summary>
    void FireHurtEvent(World world, int slot, int ev)
    {
        if (Talk is null) return;

        var id = world.Characters.IdOf(slot);
        if (_eventAfter.TryGetValue((id, ev), out long after) && world.Tick < after) return;
        if (_eventAfter.Count > 4096) _eventAfter.Clear();

        _eventAfter[(id, ev)] = world.Tick + (long)MathF.Ceiling(EventPause / world.TickSeconds);
        Talk.FireEvent(world, id, CharacterId.None, ev);
    }

    /// <summary>
    /// Whether a shelter's roof is over the character (<c>FUN_1405cf790</c>, <b>Verified</b>: a ray down from <see cref="ShelterRayHeight"/> above on
    /// collision groups 23..26 hits a building more than <see cref="RoofClearance"/> over the feet whose record has <c>is shelter</c>). The
    /// player's tents and a camp's are asked one by one (<see cref="Perception.ISightSource.RoofAt"/>), since one that paths ignore never enters the
    /// zones' geometry; the level's own come from <see cref="Ragdolls.IRagdollEnvironment.Roofs"/>.
    /// <b>Engine choice</b>: only shelters are tested, so another building's passable part over a shelter does not take the ray first, and nobody
    /// burns while the level's are still being read.
    /// </summary>
    bool Sheltered(World world, Vector3 at)
    {
        if (SightSource is { } source)
        {
            foreach (var tent in Shelters(world))
            {
                if (tent.Stands
                    && Vector2.DistanceSquared(new Vector2(tent.Position.X, tent.Position.Z), new Vector2(at.X, at.Z)) <= ShelterReach * ShelterReach
                    && source.RoofAt(tent.Record, tent.Id, tent.Position, tent.Rotation, destroyed: false, new Vector2(at.X, at.Z)) is { } roof
                    && roof.Y - at.Y is > RoofClearance and < ShelterRayHeight)
                {
                    return true;
                }
            }
        }

        if (Buildings is null) return false;

        bool roofed = Combat.SolidHits.RoofOver(Buildings, at with { Y = at.Y + RoofClearance }, ShelterRayHeight - RoofClearance, out bool ready);
        return roofed || !ready;
    }

    /// <summary>
    /// The sites and camp buildings whose record has <c>is shelter</c>, gathered again when either change. Any thread: the list is replaced whole.
    /// </summary>
    BuiltShelter[] Shelters(World world)
    {
        var (known, sites, camps) = (_shelters, world.Buildings.Revision, world.NestBuildings.Revision);
        if (known is not null && ReferenceEquals(known.Of, world) && known.Sites == sites && known.Camps == camps) return known.All;

        BuiltShelter[] all = Db is null
            ? []
            : [.. world.Buildings.All.Select(static site => new BuiltShelter(site.Record, site.Id, site.Position, site.Rotation, site))
                .Concat(world.NestBuildings.Published().Select(static p => new BuiltShelter(p.Record, p.Id, p.Position, p.Rotation, null)))
                .Where(tent => Db.Find(tent.Record)?.GetBool("is shelter") == true)];
        _shelters = new KnownShelters(world, sites, camps, all);
        return all;
    }

    /// <summary>
    /// The worn protection from <paramref name="kind"/> (<c>FUN_140887030</c> builds it per kind into CharStats <c>+0x58</c>; the medical functions
    /// sum the worn list the same way): the sum of <c>weather protection amount</c> over the worn pieces that list the kind, unclamped.
    /// </summary>
    public static float Protection(CharacterCold cold, WeatherAffecting kind)
    {
        float sum = 0;

        if (cold.Fighter is { } f)
        {
            foreach (var piece in f.Armour)
                if (piece.Data.Protects(kind)) sum += piece.Data.WeatherProtectionAmount;
        }

        return sum;
    }

    /// <summary>
    /// The boots slot exists and is empty (the original: inventory section 9 found and empty). Engine choice: a race with <c>no shoes</c> has no
    /// boots slot, as the character generator gives it none.
    /// </summary>
    static bool Barefoot(CharacterCold cold, Meitou.Data.Gameplay.Bodies.RaceData race) =>
        !race.NoShoes && (cold.Inventory is not { } inv || !inv.Items.Exists(item => item.Section == "boots"));

    /// <summary>
    /// The sight range factor of the weather on a looker (<c>FUN_140851bc0</c>, <b>Verified</b>): lerp(s x (1 - protection), 1, 0.4) in a dust storm,
    /// lerp(.., 1, 0.75) in any other affecting weather (unclamped: protection above 1 lengthens the sight); 1 without weather.
    /// </summary>
    public static float SightFactor(CharacterCold cold) => cold.Weather == WeatherAffecting.None ? 1
        : 1 + ((cold.Weather == WeatherAffecting.DustStorm ? 0.4f : 0.75f) - 1) * cold.WeatherStrength * (1 - cold.WeatherProtection);

    /// <summary>
    /// The noise range factor of the weather on a mover (<c>FUN_140851d10</c>, <b>Verified</b>): lerp(s, 1, 0.25) in a dust storm, lerp(s, 1, 0.75)
    /// in rain or acid rain, 1 otherwise; no protection term. It scales both ends of the noise range except a sneaker's 80.
    /// </summary>
    public static float NoiseFactor(CharacterCold cold) => cold.Weather switch
    {
        WeatherAffecting.DustStorm => 1 - 0.75f * cold.WeatherStrength,
        WeatherAffecting.Rain or WeatherAffecting.Acid => 1 - 0.25f * cold.WeatherStrength,
        _ => 1,
    };
}

/// <summary>
/// The status notice of a weather effect that hurt a player character this tick (docs/formats/weather.md "Effects on characters"); the HUD words it.
/// </summary>
public enum WeatherNotice : byte
{
    /// <summary>
    /// No notice.
    /// </summary>
    None,
    /// <summary>
    /// Acid water hurt it.
    /// </summary>
    AcidWater,
    /// <summary>
    /// Acid ground hurt its bare feet.
    /// </summary>
    AcidFeet,
    /// <summary>
    /// Acid rain hurt it.
    /// </summary>
    AcidRain,
    /// <summary>
    /// A dust storm (shown with the protection).
    /// </summary>
    Dust,
    /// <summary>
    /// Burning hurt it.
    /// </summary>
    Burning,
    /// <summary>
    /// Poison gas hurt it.
    /// </summary>
    Gas
}