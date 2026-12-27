using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Aggro;

/// <summary>
/// The tick's census for the looks of the <see cref="AggroSystem"/> (taken in its <c>Sync</c>, read only during the looks): the player's
/// characters, the fighters, where the awake sneakers stand, and which factions present have an enemy among them.
/// </summary>
sealed class LookCensus
{
    /// <summary>
    /// The factions with a character present this census, the same of the census the enemies were worked out for, and which of them have an enemy
    /// among the factions present.
    /// </summary>
    bool[] _present = [], _presentBefore = [], _hasEnemy = [];

    /// <summary>
    /// The relation changes the enemies were worked out for.
    /// </summary>
    long _changesBefore = -1;

    /// <summary>
    /// The factions present, in order, while the enemies are worked out.
    /// </summary>
    readonly List<int> _presentList = [];

    /// <summary>
    /// Where the awake sneaking characters stand this tick (read only during the looks): a looker that picks no fights looks only when one is in its
    /// range.
    /// </summary>
    readonly List<Vector3> _sneakers = [];

    /// <summary>
    /// The player's characters this tick: a player's character always senses the others (<c>VisitKin</c>).
    /// </summary>
    public List<int> PlayerSlots { get; } = [];

    /// <summary>
    /// The player's characters this tick by faction, in slot order, kept only when the census is taken by clan (<see cref="Begin"/>): a human
    /// player's character senses its own clan as kin (<see cref="ServerScaling.ClanKinLooks"/>).
    /// </summary>
    readonly Dictionary<int, List<int>> _clans = [];

    /// <summary>
    /// No characters (a faction with no player character).
    /// </summary>
    static readonly List<int> NoSlots = [];

    /// <summary>
    /// The census keeps the player's characters by faction (<see cref="PlayerSlotsOf"/>).
    /// </summary>
    bool _byClan;

    /// <summary>
    /// The characters in a fight this tick: sensed within reach whatever the caps (<c>VisitFighters</c>).
    /// </summary>
    public List<int> FighterSlots { get; } = [];

    /// <summary>
    /// The fighters' previous positions on the ground, packed in slot order for <see cref="FightersIn"/>. Shared by all looks this tick.
    /// </summary>
    float[] _fighterX = [], _fighterZ = [];

    /// <summary>
    /// Whether any awake sneaking character stands about this tick.
    /// </summary>
    public bool AnySneakers => _sneakers.Count > 0;

    /// <summary>
    /// The number of factions the enemies are kept for (the relation table's when the census was taken).
    /// </summary>
    public int FactionCount => _hasEnemy.Length;

    /// <summary>
    /// Whether the faction has an enemy among the factions present (a peaceful crowd skips its looks).
    /// </summary>
    public bool HasEnemy(int faction) => _hasEnemy[faction];

    /// <summary>
    /// The characters a human player's character of <paramref name="faction"/> senses as kin besides its squad: its clan's (a census by clan), else
    /// every player's character.
    /// </summary>
    public List<int> PlayerSlotsOf(int faction) =>
        !_byClan ? PlayerSlots : _clans.TryGetValue(faction, out var clan) ? clan : NoSlots;

    /// <summary>
    /// Starts a census for <paramref name="factions"/> factions: nobody counted yet. <paramref name="byClan"/>: the player's characters are also kept
    /// by faction.
    /// </summary>
    public void Begin(int factions, bool byClan = false)
    {
        _byClan = byClan;
        foreach (var clan in _clans.Values) clan.Clear();

        if (_present.Length != factions)
        {
            _present = new bool[factions];
            _hasEnemy = new bool[factions];
        }

        Array.Clear(_present);
        _sneakers.Clear();
        PlayerSlots.Clear();
        FighterSlots.Clear();
    }

    /// <summary>
    /// Fills the tick's census directly from <paramref name="table"/>'s SoA columns without fetching every <see cref="CharacterCold"/> record,
    /// then settles faction hostility.
    /// </summary>
    public void FillFromColumns(CharacterTable table, FactionRelations relations, bool byClan)
    {
        Begin(relations.Total, byClan);
        var next = table.Next;
        var factions = table.FactionColumn;
        var posture = table.ColumnOf(ColdColumn.Posture);
        int totalFactions = relations.Total;

        foreach (int i in table.Slots(ColdColumn.Player))
            if (next[i].Alive) AddPlayer(i, factions[i]);

        foreach (int i in table.Slots(ColdColumn.InCombat))
            if (next[i].Alive) FighterSlots.Add(i);

        if (FighterSlots.Count > AggroSystem.CrowdFrom) PackFighters(table);

        foreach (int i in table.Slots(ColdColumn.Sneaking))
        {
            if (!next[i].Alive) continue;
            byte p = posture[i];
            if ((p & (byte)PostureBits.HasMedical) == 0 || (p & (byte)PostureBits.Incapacitated) != 0) continue;
            int f = factions[i];
            if ((uint)f < (uint)totalFactions) _sneakers.Add(next[i].Position);
        }

        var nextTask = table.NextTaskColumn;
        for (int i = 0; i < factions.Length; i++)
        {
            if (nextTask[i] == HotColumns.DeadTask || (posture[i] & (byte)PostureBits.HasMedical) == 0) continue;
            int f = factions[i];
            if ((uint)f < (uint)totalFactions) _present[f] = true;
        }

        Settle(relations);
    }

    /// <summary>
    /// Packs the two columns once so the looks can test whole words without gathering individual fighters' coordinates.
    /// </summary>
    void PackFighters(CharacterTable table)
    {
        int count = FighterSlots.Count;
        if (_fighterX.Length < count)
        {
            int capacity = Math.Max(count, _fighterX.Length * 2);
            _fighterX = new float[capacity];
            _fighterZ = new float[capacity];
        }

        var x = table.PreviousX;
        var z = table.PreviousZ;
        for (int i = 0; i < count; i++)
        {
            int slot = FighterSlots[i];
            _fighterX[i] = x[slot];
            _fighterZ[i] = z[slot];
        }
    }

    /// <summary>
    /// A word of fighters still close enough on the ground to be within the look's current 3D limit.
    /// </summary>
    public ulong FightersIn(int first, int count, Vector3 eye, float limit) =>
        SpatialGrid.Within(_fighterX, _fighterZ, first, count, new SpatialGrid.Disc(eye.X, eye.Z, limit));

    /// <summary>
    /// Counts the living character in <paramref name="i"/>.
    /// </summary>
    public void Add(CharacterTable table, int i, FactionRelations relations)
    {
        if (table.Cold(i) is not { } c) return;

        if (c.IsPlayer) AddPlayer(i, c.Faction);
        if (c.InCombat) FighterSlots.Add(i);

        if (c.Medical is not null && relations.Knows(c.Faction))
        {
            _present[c.Faction] = true;
            if ((c.Orders & CharacterOrders.Sneak) != 0 && !c.Medical.Incapacitated)
                _sneakers.Add(table.Next[i].Position);
        }
    }

    /// <summary>
    /// Counts the player's character in <paramref name="slot"/>, of <paramref name="faction"/>.
    /// </summary>
    void AddPlayer(int slot, int faction)
    {
        PlayerSlots.Add(slot);
        if (!_byClan) return;

        if (!_clans.TryGetValue(faction, out var clan)) _clans[faction] = clan = [];
        clan.Add(slot);
    }

    /// <summary>
    /// Works out which factions have an enemy among the factions present, again only when the set or the relations changed.
    /// </summary>
    public void Settle(FactionRelations relations)
    {
        if (_present.AsSpan().SequenceEqual(_presentBefore) && relations.Changes == _changesBefore) return;

        _presentBefore = (bool[])_present.Clone();
        _changesBefore = relations.Changes;
        _presentList.Clear();
        for (int f = 0; f < _present.Length; f++) if (_present[f]) _presentList.Add(f);

        foreach (int f in _presentList)
        {
            _hasEnemy[f] = false;

            foreach (int g in _presentList)
            {
                if (AggroSystem.AttacksOnSight(relations, f, g))
                {
                    _hasEnemy[f] = true;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Whether an awake sneaker stands within <paramref name="range"/> of <paramref name="eye"/>.
    /// </summary>
    public bool SneakerWithin(Vector3 eye, float range)
    {
        foreach (var p in _sneakers) if (Vector3.DistanceSquared(p, eye) <= range * range) return true;

        return false;
    }
}
