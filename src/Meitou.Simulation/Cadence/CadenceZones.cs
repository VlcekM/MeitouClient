using System.Numerics;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Cadence;

/// <summary>
/// Who is near whom, for the far cadence (docs/simulation.md "Far cadence", "Server scaling"): <see cref="Gather"/> reads the tick's player
/// characters, views, loaded towns and fights from the last tick's state, and <see cref="PeriodOf"/> then says how often a character steps. Serial.
/// </summary>
sealed class CadenceZones
{
    #region Periods

    /// <summary>
    /// The longest period a character can step at.
    /// </summary>
    public int LongestPeriod { get; private set; } = 1;

    /// <summary>
    /// The most ticks one step can cover: the longest period, or on a server the far period plus the middle one less a tick, since a far character
    /// promoted to middle just before its far turn waits for its next middle turn.
    /// </summary>
    public int LongestStep { get; private set; } = 1;

    /// <summary>
    /// Middle period of the current pass, including the dedicated host's pressure adjustment.
    /// </summary>
    int _middlePeriod;

    /// <summary>
    /// During recovery allow a character still waiting for its first normal turn to catch up from its last slower turn.
    /// </summary>
    (long Until, int Limit) _recovery;

    /// <summary>
    /// Whether the cadence runs, and sets <see cref="LongestPeriod"/> and <see cref="LongestStep"/>. A single player's world needs a camera and a
    /// <see cref="WorldSettings.FarTickPeriod"/> above 1. Servers also need fight marks for the slower background decision clock.
    /// </summary>
    public bool Active(World world)
    {
        if (world.Settings.Server is { } server)
        {
            int previous = LongestPeriod;
            _middlePeriod = Period(Math.Min(server.MidTicks, server.FarTicks), world.ReduceBackgroundWork);
            LongestPeriod = Period(server.FarTicks, world.ReduceBackgroundWork);

            if (previous > LongestPeriod) _recovery = (world.Tick + previous, LongestStep);

            LongestStep = Math.Min(LongestPeriod + _middlePeriod - 1, byte.MaxValue);
            if (world.Tick < _recovery.Until) LongestStep = Math.Max(LongestStep, _recovery.Limit);

            return LongestPeriod > 1 || world.ReduceBackgroundWork;
        }

        LongestPeriod = Math.Max(world.Settings.FarTickPeriod, 1);
        LongestStep = LongestPeriod;
        return LongestPeriod > 1 && world.ViewPosition is not null;
    }

    /// <summary>
    /// Distant steps slow under pressure. A period of one disables skipping and stays one.
    /// </summary>
    static int Period(int ticks, bool busy) =>
        ticks <= 1 ? 1 : Math.Min(Math.Min(ticks, byte.MaxValue) * (busy ? 2 : 1), byte.MaxValue);

    #endregion

    #region Zones

    /// <summary>
    /// The led player characters' reach: <see cref="World.PlayerNearRadius"/> round each.
    /// </summary>
    readonly ProximityGrid _ledReach = new();

    /// <summary>
    /// The led player characters' wider reach, <see cref="ServerScaling.MidRadius"/> (server only).
    /// </summary>
    readonly ProximityGrid _midReach = new();

    /// <summary>
    /// The host camera's reach, <see cref="World.NearRadius"/> round it, and a gigantic race's, <see cref="World.GiganticNearRadius"/>; a server's
    /// seats' views are <see cref="World.SeatEyes"/>' own grids, filled earlier in the same tick.
    /// </summary>
    readonly ProximityGrid _viewReach = new(), _giantViewReach = new();

    /// <summary>
    /// The loaded towns, each with the radius of its town (server only).
    /// </summary>
    readonly ProximityGrid _towns = new(planar: true);

    /// <summary>
    /// Per slot, the <see cref="_fightStamp"/> of the tick when the character was marked in a fight or targeted by one (server only).
    /// </summary>
    int[] _fightingStamp = [];

    /// <summary>
    /// The current stamp for <see cref="_fightingStamp"/>; incremented per tick instead of clearing the array.
    /// </summary>
    int _fightStamp;

    /// <summary>
    /// The server's settings of this tick; null in a single player's world.
    /// </summary>
    ServerScaling? _server;

    /// <summary>
    /// Reads the tick's zones from the last tick's state: the led characters, the views (the camera, and a server's seats'), the loaded towns and
    /// the fights.
    /// </summary>
    public void Gather(World world)
    {
        _server = world.Settings.Server;

        GatherLedCharacters(world);
        GatherViews(world);

        if (_server is null) return;

        GatherTowns(world);
        GatherFights(world);
    }

    /// <summary>
    /// Fills the grids of the led player characters' reach (the ones the player leads: <see cref="World.Led"/>).
    /// </summary>
    void GatherLedCharacters(World world)
    {
        var table = world.Characters;
        var prev = table.Previous;
        float mid = _server is { } server ? server.MidRadius : 0;
        _ledReach.Clear();
        _midReach.Clear();

        foreach (int i in table.Slots(ColdColumn.Player))
        {
            if (!prev[i].Alive || table.Cold(i) is not { IsPlayer: true } cold || !world.Led(cold)) continue;

            _ledReach.Add(prev[i].Position, World.PlayerNearRadius);
            if (_server is not null) _midReach.Add(prev[i].Position, mid);
        }

        _ledReach.Build();
        _midReach.Build();
    }

    /// <summary>
    /// Fills the grids of the host camera's view (the seats' are <see cref="World.SeatEyes"/>').
    /// </summary>
    void GatherViews(World world)
    {
        _viewReach.Clear();
        _giantViewReach.Clear();

        if (world.ViewPosition is { } eye)
        {
            _viewReach.Add(eye, world.NearRadius);
            _giantViewReach.Add(eye, world.GiganticNearRadius);
        }

        _viewReach.Build();
        _giantViewReach.Build();
    }

    /// <summary>
    /// Fills the grid of the loaded towns (their residents are the middle tier at least).
    /// </summary>
    void GatherTowns(World world)
    {
        _towns.Clear();

        if (world.SystemOf<PopulationSystem>() is { } population)
            foreach (var site in population.Data.Sites)
                if (population.StatusOf(site.Index) == SiteStatus.Loaded) _towns.Add(site.Position, site.Town.Radius);

        _towns.Build();
    }

    /// <summary>
    /// Marks the characters in a fight, and whom they fight, as of the last tick: a fight steps at full rate on both sides. A manned turret's gunner and
    /// its target count as a fight (their state is the turret's, <see cref="CombatSystem.TurretStates"/>).
    /// </summary>
    void GatherFights(World world)
    {
        var table = world.Characters;
        var prev = table.Previous;
        int n = table.HighWater;
        var combat = world.SystemOf<CombatSystem>();

        if (_fightingStamp.Length < n) _fightingStamp = new int[Math.Max(n, _fightingStamp.Length * 2)];
        if (_fightStamp == int.MaxValue)
        {
            Array.Clear(_fightingStamp);
            _fightStamp = 1;
        }
        else _fightStamp++;

        if (combat is null) return;

        int stamp = _fightStamp;
        for (int i = 0; i < n; i++)
        {
            if (!prev[i].Alive) continue;

            var (target, generation) = combat.TargetOf(i, prev[i].Generation);
            bool fights = table.Has(ColdColumn.InCombat, i);
            if (!fights && target < 0) continue;

            _fightingStamp[i] = stamp;
            MarkTarget(prev, target, generation);
        }

        foreach (var turret in combat.TurretStates)
        {
            if (!turret.Manned || turret.Target < 0) continue;

            if ((uint)turret.Gunner < (uint)n) _fightingStamp[turret.Gunner] = stamp;
            MarkTarget(prev, turret.Target, turret.TargetGeneration);
        }
    }

    /// <summary>
    /// Marks the fought character in <paramref name="slot"/> if it is still the one of <paramref name="generation"/>.
    /// </summary>
    void MarkTarget(ReadOnlySpan<CharacterHot> prev, int slot, int generation)
    {
        if ((uint)slot < (uint)prev.Length && (uint)slot < (uint)_fightingStamp.Length && prev[slot].Alive && prev[slot].Generation == generation)
            _fightingStamp[slot] = _fightStamp;
    }

    #endregion

    #region Period

    /// <summary>
    /// The tier of the character in <paramref name="slot"/>, at <paramref name="at"/>: near when it steps every tick, else middle (a server's
    /// world only) or far.
    /// </summary>
    public CadenceTier TierOf(int slot, Vector3 at, CharacterCold? cold, World world)
    {
        if (IsNear(slot, at, cold, world)) return CadenceTier.Near;

        return _server is not null && IsMiddle(at) ? CadenceTier.Middle : CadenceTier.Far;
    }

    /// <summary>
    /// How many ticks apart a character of <paramref name="tier"/> steps (as of <see cref="Gather"/>).
    /// </summary>
    public int PeriodOf(CadenceTier tier) => tier switch
    {
        CadenceTier.Near => 1,
        CadenceTier.Middle when _server is not null => _middlePeriod,
        _ => LongestPeriod,
    };

    /// <summary>
    /// Whether the character steps every tick: a led player character, anyone within <see cref="World.PlayerNearRadius"/> of one or within reach of
    /// a view, and in a server's world anyone in a fight or fought.
    /// </summary>
    bool IsNear(int slot, Vector3 at, CharacterCold? cold, World world)
    {
        if (cold is { IsPlayer: true } && world.Led(cold)) return true;
        if (_ledReach.Covers(at)) return true;

        bool gigantic = cold?.Race is { Gigantic: true };
        if ((gigantic ? _giantViewReach : _viewReach).Covers(at) || world.SeatEyes.Sees(at, gigantic)) return true;

        return Fighting(slot);
    }

    /// <summary>
    /// A server combatant or target marked this tick, excluding slots created after the cadence pass.
    /// </summary>
    internal bool Fighting(int slot) => _server is not null && (uint)slot < (uint)_fightingStamp.Length && _fightingStamp[slot] == _fightStamp;

    /// <summary>
    /// Whether a character not near is middle tier: within <see cref="ServerScaling.MidRadius"/> of a led player character or inside a loaded town.
    /// </summary>
    bool IsMiddle(Vector3 at) => _midReach.Covers(at) || _towns.Covers(at);

    #endregion
}
