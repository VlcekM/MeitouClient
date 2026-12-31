using System.Numerics;
using Meitou.Game.Rendering.Overlays;
using Meitou.Simulation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Population;

namespace Meitou.Game.Scenarios;

/// <summary>
/// The battle (<c>--battle n unit m unit</c>, docs/simulation.md "Battle"): two groups of NPCs, each of one CHARACTER or ANIMAL_CHARACTER record, in
/// two blocks facing each other on the map (the plateau, the duel's mesa or x,z) or the sandbox's floor. No towns and no aggro: the host gives every
/// standing fighter without a target the nearest standing enemy. Backspace starts the same fight again (a new world made the same way). Nothing here
/// runs in the normal game.
/// </summary>
sealed class BattleScenario(GameHost host)
{
    /// <summary>
    /// The two fronts start this far apart along Z, each block in ranks of up to <see cref="BattleRankWidth"/> fighters <see cref="BattleSpacing"/>
    /// apart (more for bigger races).
    /// </summary>
    const float BattleGap = 40, BattleSpacing = 6;
    /// <summary>
    /// The most fighters in one rank of a block.
    /// </summary>
    const int BattleRankWidth = 25;
    /// <summary>
    /// No orders before this tick: the blocks stand a moment before they charge.
    /// </summary>
    const int BattleOrderTick = 30;

    /// <summary>
    /// The default spot (the owner's pick, 2026-10-23): a plateau about 1380 high, from camera code
    /// 01C69590C7EAFBAB44A4CE5146EAC4B2BFD203D43E755F7D44.
    /// </summary>
    public static readonly Vector2 BattleSpot = new(-74028, 13428);
    /// <summary>
    /// The battle's starting hour (without <c>--time</c>).
    /// </summary>
    public const float BattleHour = 15;

    /// <summary>
    /// <c>--battle-map fog</c>: a spot in the Fog Islands picked in the game view, about 460 units from the plateau first used (-71170, -40200: about
    /// 880 high, level to 13 units over 800 x 800, in its fog volumes, 10k from any building).
    /// </summary>
    public static readonly Vector2 FogBattleSpot = new(-71560, -39953);

    /// <summary>
    /// Whether this run is a <c>--battle</c>.
    /// </summary>
    internal bool IsBattle => host.GameOptions.Battle is not null;
    /// <summary>
    /// The floor is the sandbox's: the animation sandbox's, or the battle's with <c>--battle-map sandbox</c>.
    /// </summary>
    internal bool IsFlat => host.Sandbox.IsSandbox || IsBattle && host.GameOptions.BattleFlat;

    /// <summary>
    /// The battle's spot on the ground (the chosen map's, at the ground's height).
    /// </summary>
    Vector3 _battleSpot;
    /// <summary>
    /// The two sides: CHARACTER record, name, how many, and the faction they fight for (null until one is given).
    /// </summary>
    readonly List<(string Record, string Name, int Count, int? Faction)> _battleSides = [];
    /// <summary>
    /// Each side's fighters, as spawned.
    /// </summary>
    readonly List<CharacterId>[] _battleFighters = [[], []];
    /// <summary>
    /// The tick the last orders were given at; -1 after a restart.
    /// </summary>
    long _battleOrderedAt = -1;
    /// <summary>
    /// A restart was asked for (Backspace); the battle is over (one side has nobody standing), so no more orders.
    /// </summary>
    internal bool BattleRestartRequested, BattleOver;

    /// <summary>
    /// How often a fighter left out of a crowded target looks for another (engine choice: a second).
    /// </summary>
    const int BattleRetargetTicks = 30;

    /// <summary>
    /// The counter's numbers per side (standing, alive), counted again when the world ticks.
    /// </summary>
    readonly (int Standing, int Alive)[] _battleCounts = new (int, int)[2];
    /// <summary>
    /// The tick the counts were taken at; -1 to count again.
    /// </summary>
    long _battleCountedAt = -1;
    /// <summary>
    /// The epoch of the world the counts were taken in (a restart makes a new one).
    /// </summary>
    long _battleCountedIn;

    /// <summary>
    /// Finds the two records and their factions and fills the session's world; returns where the camera starts.
    /// </summary>
    internal Vector3 BattleStart()
    {
        var db = host.Scene.Database!;
        foreach (var (count, unit) in host.GameOptions.Battle!)
        {
            var record = SandboxScenario.FindCharacter(db, unit)
                ?? throw new ArgumentException($"--battle: no CHARACTER or ANIMAL_CHARACTER named '{unit}'");
            // The record's own faction for its looks (an animal has none: the first faction hostile to the player's).
            string? factionId = record.GetReferences("faction").Select(r => r.TargetStringId).FirstOrDefault();
            int faction = host.PopData!.Factions.Select((f, i) => (f, i)).FirstOrDefault(p => p.f.Id == factionId, (null!, -1)).Item2;
            _battleSides.Add((record.StringId, record.Name, count, faction >= 0 ? faction : null));
        }

        BattleFactions();
        var spot = host.GameOptions.BattleFlat ? Vector2.Zero : host.GameOptions.BattleAt is { } at ? new Vector2(at.X, at.Z) : BattleSpot;
        _battleSpot = new Vector3(spot.X, host.LocalSession.World.Walkability.GroundHeight(spot.X, spot.Y), spot.Y);
        BattleSetup(host.LocalSession.World, host.Population!);
        host.Session.Ticked += _ => BattleTick();
        CountWetStarts();
        string floor = host.GameOptions.BattleFlat ? " (sandbox floor)" : "";
        Console.WriteLine($"battle    {BattleSide(0)} vs {BattleSide(1)} at {spot.X:0}, {spot.Y:0}{floor}; Backspace restarts");
        return _battleSpot;
    }

    /// <summary>
    /// Reports the fighters that start under water (they would drown on the plateau's spot): the spot to pick instead is named.
    /// </summary>
    void CountWetStarts()
    {
        var world = host.LocalSession.World;
        int wet = _battleFighters.SelectMany(f => f).Count(id => !IsWalkableAt(world, id));
        if (wet > 0) Console.Error.WriteLine($"battle    {wet} fighter(s) start under water: pick another spot with --battle-map x,z");
    }

    /// <summary>
    /// Whether the character's previous position is on walkable ground.
    /// </summary>
    bool IsWalkableAt(World world, CharacterId id)
    {
        var position = world.Characters.Previous[id.Slot].Position;
        return host.SimWalkability!.IsWalkable(position.X, position.Z);
    }

    /// <summary>
    /// A side's label: its count and name.
    /// </summary>
    string BattleSide(int side) => $"{_battleSides[side].Count} x {_battleSides[side].Name}";

    /// <summary>
    /// Gives a side whose record names no faction (CHARACTER records rarely do: the game takes a squad's) one hostile to the other side, as two
    /// groups that fight each other are in the game: the first faction, not the player's, that is an enemy of the other side's (<see
    /// cref="AggroSystem.IsEnemy"/>), or of the player's when neither side names one. Both sides used to fall back to the same faction, so each
    /// side's senses tagged nobody an enemy and a bowman counted every enemy but its target and its attackers a friend.
    /// </summary>
    void BattleFactions()
    {
        var relations = host.PopData!.Relations;
        int player = host.PopData.PlayerFaction;
        for (int side = 0; side < 2; side++)
        {
            if (_battleSides[side].Faction is not null) continue;
            int foe = _battleSides[1 - side].Faction ?? player;
            for (int f = 0; f < relations.Count; f++)
            {
                if (f == player || f == foe) continue;
                if (!AggroSystem.IsEnemy(relations, f, foe) || !AggroSystem.IsEnemy(relations, foe, f)) continue;
                _battleSides[side] = _battleSides[side] with { Faction = f };
                break;
            }
        }
    }

    /// <summary>
    /// Fills a new world with the two blocks, a squad each (its first fighter leads): side 0 south (−Z) facing +Z, side 1 north facing −Z, each
    /// centred on the spot's X.
    /// </summary>
    void BattleSetup(World world, PopulationSystem population)
    {
        for (int side = 0; side < 2; side++)
        {
            var (record, _, count, faction) = _battleSides[side];
            var fighters = _battleFighters[side];
            fighters.Clear();
            float sign = side == 0 ? -1 : 1;
            // Bigger bodies stand further apart: BattleSpacing is a human's (footprint 4), scaled by the race's footprint, never closer; the front
            // rank at least that far off the middle.
            var db = host.Scene.Database!;
            var race = db.Find(record) is { } battleRecord ? db.Find(BattleRaceId(battleRecord) ?? "") : null;
            float footprint = race?.GetFloat("pathfind footprint radius", CombatTuning.DefaultFootprint) ?? CombatTuning.DefaultFootprint;
            float spacing = Math.Max(BattleSpacing, BattleSpacing * footprint / CombatTuning.DefaultFootprint);
            float front = Math.Max(BattleGap / 2, spacing);
            // --battle-width: rows of that many; else --battle's rows: that many rows of count / rows, the back row also taking the rest;
            // otherwise rows of BattleRankWidth.
            int rows = host.GameOptions.BattleWidth[side] is null && host.GameOptions.BattleRows is { } r ? Math.Min(r, count) : 0;
            int width = host.GameOptions.BattleWidth[side] ?? (rows > 0 ? count / rows : BattleRankWidth);
            var offsets = new Vector2[count];
            for (int i = 0; i < count; i++)
            {
                int rank = rows > 0 ? Math.Min(i / width, rows - 1) : i / width;
                int first = rank * width, inRank = rows > 0 && rank == rows - 1 ? count - first : Math.Min(width, count - first);
                offsets[i] = new Vector2((i - first - (inRank - 1) / 2f) * spacing, sign * (front + rank * spacing));
            }
            // Facing +Z is yaw 0; a look of its own per fighter.
            fighters.AddRange(population.SpawnSandboxSquad(world, record, new Vector2(_battleSpot.X, _battleSpot.Z), offsets, side == 0 ? 0 : MathF.PI,
                side * 1000 + 1, faction));
        }
        _battleOrderedAt = -1;
        BattleOver = false;
    }

    /// <summary>
    /// Each control tick, once per world tick: a standing fighter without a target is ordered at the nearest standing enemy (one who wakes up joins
    /// in again). The first tick a side has nobody standing the battle is over and the orders stop.
    /// </summary>
    void BattleTick()
    {
        var world = host.LocalSession.World;
        long tick = host.Session.CommandTick;
        if (BattleOver || tick < BattleOrderTick || tick == _battleOrderedAt) return;
        _battleOrderedAt = tick;
        // The world and its combat system are new after each restart.
        if (world.Systems.OfType<CombatSystem>().FirstOrDefault() is not { } combat) return;
        var table = world.Characters;
        bool Standing(CharacterId id) => table.TryResolveNext(id, out int slot) && table.Cold(slot)?.Medical is { Incapacitated: false };
        Vector3 At(CharacterId id) => table.Previous[id.Slot].Position;
        var standing = _battleFighters.Select(f => f.Where(Standing).ToList()).ToArray();
        if (standing[0].Count == 0 || standing[1].Count == 0)
        {
            BattleOver = true;
            int winner = standing[0].Count > 0 ? 0 : standing[1].Count > 0 ? 1 : -1;
            string result = winner < 0
                ? "nobody left standing"
                : $"{_battleSides[winner].Name} win, {standing[winner].Count} of {_battleSides[winner].Count} standing";
            Console.WriteLine($"battle    {BattleSide(0)} vs {BattleSide(1)}: {result} after {tick * world.TickSeconds:0.0} s");
            host.Player.Notice($"Battle over: {result} (Backspace restarts)");
            return;
        }
        for (int side = 0; side < 2; side++)
            foreach (var id in standing[side])
            {
                if (combat.StateOf(id).TargetSlot >= 0) continue;
                var at = At(id);
                var foe = standing[1 - side].MinBy(e => Vector2.DistanceSquared(new Vector2(at.X, at.Z), new Vector2(At(e).X, At(e).Z)));
                host.Session.Enqueue(new AttackOrder([id], foe) { Tick = host.Session.CommandTick });
            }
        if (tick % BattleRetargetTicks == 0) BattleRetarget(world, combat, standing);
    }

    /// <summary>
    /// A fighter its target left out (more than <see cref="CombatSystem.MaxEngaged"/> fighters after it, so it circles) turns on the nearest standing
    /// enemy with room for it, if any: otherwise every fighter keeps the enemy nearest at its order and the crowd round a few targets circles them in
    /// rings while others stand free.
    /// </summary>
    void BattleRetarget(World world, CombatSystem combat, List<CharacterId>[] standing)
    {
        var table = world.Characters;
        var at = new Dictionary<int, int>();   // the melee fighters after each slot
        foreach (var side in standing)
            foreach (var id in side)
                if (combat.StateOf(id) is { TargetSlot: >= 0 and var t, Down: false, Ranged: false }) at[t] = at.GetValueOrDefault(t) + 1;
        Vector2 Ground(CharacterId id) => new(table.Previous[id.Slot].Position.X, table.Previous[id.Slot].Position.Z);
        for (int side = 0; side < 2; side++)
            foreach (var id in standing[side])
            {
                var st = combat.StateOf(id);
                if (st.TargetSlot < 0 || st.Engaged || st.Ranged || st.AttackTech >= 0
                    || at.GetValueOrDefault(st.TargetSlot) <= CombatSystem.MaxEngaged) continue;
                var here = Ground(id);
                CharacterId? best = null;
                float bestDistance = float.MaxValue;
                foreach (var e in standing[1 - side])
                {
                    if (e.Slot == st.TargetSlot || at.GetValueOrDefault(e.Slot) >= CombatSystem.MaxEngaged) continue;
                    float distance = Vector2.DistanceSquared(here, Ground(e));
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        best = e;
                    }
                }
                if (best is not { } foe) continue;
                at[st.TargetSlot]--;
                at[foe.Slot] = at.GetValueOrDefault(foe.Slot) + 1;
                host.Session.Enqueue(new AttackOrder([id], foe) { Tick = host.Session.CommandTick });
            }
    }

    /// <summary>
    /// The live counter at the top middle: each side's fighters still standing (the battle's own test: not incapacitated) and still alive (down but
    /// not dead count), of how many it started with. Interface pass only (after the world draw's tick has joined).
    /// </summary>
    internal void DrawBattleCounter(DebugOverlay o, int width, int height, DebugOverlay.OverlayPass? pass = null)
    {
        long tick = host.Session.CommandTick;
        if (_battleCountedAt != tick || _battleCountedIn != host.Session.Epoch)
        {
            (_battleCountedAt, _battleCountedIn) = (tick, host.Session.Epoch);
            var table = host.LocalSession.World.Characters;
            for (int side = 0; side < 2; side++)
            {
                int standing = 0, alive = 0;
                foreach (var id in _battleFighters[side])
                {
                    if (!table.TryResolveNext(id, out int slot) || table.Cold(slot)?.Medical is not { } medical || medical.Dead) continue;
                    alive++;
                    if (!medical.Incapacitated) standing++;
                }
                _battleCounts[side] = (standing, alive);
            }
        }
        string Line(int side) =>
            $"{_battleSides[side].Name}: {_battleCounts[side].Standing} standing, {_battleCounts[side].Alive} alive of {_battleSides[side].Count}";
        string a = Line(0), b = Line(1);
        var colourA = new Vector4(0.55f, 0.8f, 1f, 1);
        var colourB = new Vector4(1f, 0.6f, 0.5f, 1);
        float pad = 8, w = Math.Max(a.Length, b.Length) * o.CharWidth + 2 * pad, h = 2 * o.LineHeight + 2 * pad;
        float x0 = (width - w) / 2, y0 = 10;   // top middle: the HUD holds the corners
        o.Rect(x0, y0, x0 + w, y0 + h, DebugOverlay.PanelColour);
        o.Text(a, x0 + pad, y0 + pad, colourA);
        o.Text(b, x0 + pad, y0 + pad + o.LineHeight, colourB);
        o.Flush(width, height, null, pass);
    }

    /// <summary>
    /// Once per frame, between ticks: Backspace starts the battle again in a new world made the same way.
    /// </summary>
    internal void BattleFrame()
    {
        if (!IsBattle || !BattleRestartRequested) return;
        BattleRestartRequested = false;
        var built = host.Saves.BuildSystems(interactive: true);
        host.LocalSession.ReplaceWorld(built.Systems, world => BattleSetup(world, built.Population!));
        host.Population = built.Population;
        host.Saves.WorldEpoch++;
        host.Characters.PreviousById.Clear();
        host.Player.Reset();
        host.Player.Notice("Battle restarted (Backspace)");
    }

    /// <summary>
    /// The race a record's <c>race</c> list names (an animal's: <see cref="Meitou.Data.Characters.CharacterAppearance.AnimalRaceId"/>).
    /// </summary>
    static string? BattleRaceId(Meitou.Data.GameRecord record) =>
        record.Type == Meitou.Data.Fcs.FcsRecordType.AnimalCharacter
            ? Meitou.Data.Characters.CharacterAppearance.AnimalRaceId(record)
            : record.GetReferences("race")
                .Where(r => r.Values.Value0 > 0)
                .Select(r => r.TargetStringId)
                .FirstOrDefault();
}