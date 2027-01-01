namespace Meitou.Simulation.Replication;

/// <summary>
/// An ordered set of <see cref="CharacterUnit"/>s that one kind of character record is made of (the public members, a faction's, a seat's), and the
/// bytes each unit has in a snapshot that holds nothing (<see cref="CharacterSnapshot"/>'s defaults): what a record that enters leaves out.
/// </summary>
internal sealed class UnitTable
{
    /// <summary>
    /// The units, in wire order (a record's mask has a bit for each).
    /// </summary>
    public CharacterUnit[] Units { get; }

    /// <summary>
    /// The index of the unit whose bytes are kept apart (<see cref="CharacterUnit.Shared"/>); -1: none.
    /// </summary>
    public int SharedIndex { get; }

    /// <summary>
    /// Whether any unit in this table provides <see cref="CharacterUnit.Unchanged"/> for per-unit framed byte reuse across sends.
    /// </summary>
    public bool HasUnchanged { get; }

    /// <summary>
    /// Number of independently retained byte arrays per block. A second array keeps movement or live panel updates apart from slower fields.
    /// </summary>
    internal int Groups { get; }

    /// <summary>
    /// Which of the block's arrays holds each unit. This affects local storage only. Both encoding and transmission visit units in wire order.
    /// </summary>
    internal int[] GroupOf { get; }

    /// <summary>
    /// The bytes each unit writes for a default snapshot.
    /// </summary>
    readonly byte[][] _defaults;

    /// <summary>
    /// The length-prefixed framed bytes each non-shared unit writes into a <see cref="CharSet"/> blob for a default snapshot.
    /// </summary>
    readonly byte[][] _framedDefaults;

    /// <summary>
    /// The set of no characters of the table (<see cref="CharSet.Empty"/>), made once: a set is never changed, so every empty zone shares it (two
    /// threads may each make one at first, which are alike).
    /// </summary>
    public CharSet EmptySet => field ??= new(this, [], [], [], null, []);

    /// <summary>
    /// A table of <paramref name="units"/>.
    /// </summary>
    public UnitTable(CharacterUnit[] units) : this(units, null) { }

    /// <summary>
    /// Groups <paramref name="frequent"/> units separately so changing one doesn't replace the rest of the block.
    /// </summary>
    internal UnitTable(CharacterUnit[] units, Func<string, bool>? frequent)
    {
        if (units.Length > 64) throw new ArgumentException("A record's mask holds 64 units.", nameof(units));

        Units = units;
        Groups = frequent is null ? 1 : 2;
        GroupOf = new int[units.Length];
        if (frequent is not null)
        {
            for (int i = 0; i < units.Length; i++) GroupOf[i] = frequent(units[i].Name) ? 1 : 0;
        }

        SharedIndex = Array.FindIndex(units, static u => u.Shared is not null);
        HasUnchanged = Array.Exists(units, static u => u.Unchanged is not null);
        (_defaults, _framedDefaults) = MakeDefaults(units);
    }

    /// <summary>
    /// The bytes unit <paramref name="unit"/> writes for a default snapshot.
    /// </summary>
    public byte[] DefaultOf(int unit) => _defaults[unit];

    /// <summary>
    /// The varint length prefix and bytes unit <paramref name="unit"/> writes into a <see cref="CharSet"/> blob for a default snapshot.
    /// </summary>
    public byte[] FramedDefaultOf(int unit) => _framedDefaults[unit];

    /// <summary>
    /// The names of the snapshot members the units carry.
    /// </summary>
    public IEnumerable<string> Members => Units.SelectMany(static u => u.Members);

    /// <summary>
    /// Writes unit <paramref name="unit"/> of <paramref name="c"/> into <paramref name="w"/> as whole bytes with a table of its own.
    /// </summary>
    public void WriteUnit(int unit, WireWriter w, CharacterSnapshot c, WireTables tables)
    {
        w.ClearStrings();
        Units[unit].Write(w, c, tables);
        _ = w.Length;
    }

    /// <summary>
    /// Reads each masked unit on its own byte boundary and string table. Enter records always carry full units.
    /// Later updates may refer to the current snapshot through <see cref="CharacterUnit.Delta"/>.
    /// </summary>
    public void ReadUnits(WireReader r, ulong mask, CharacterSnapshot c, WireTables tables, bool enters)
    {
        for (int u = 0; u < Units.Length; u++)
        {
            if ((mask & (1UL << u)) == 0) continue;

            r.ClearStrings();

            if (!enters && Units[u].Delta is { } delta) delta.Read(r, c, tables);
            else Units[u].Read(r, c, tables);

            r.AlignToByte();
        }
    }

    /// <summary>
    /// The raw and length-framed bytes each unit writes for a default snapshot, verifying any <see cref="CharacterUnit.IsDefault"/> predicate against
    /// that blank snapshot.
    /// </summary>
    static (byte[][] Raw, byte[][] Framed) MakeDefaults(CharacterUnit[] units)
    {
        var defaults = new byte[units.Length][];
        var framed = new byte[units.Length][];
        var tables = new WireTables();
        var blank = new CharacterSnapshot();
        using var w = new WireWriter(64);
        using var f = new WireWriter(64);

        for (int u = 0; u < units.Length; u++)
        {
            if (units[u].Shared is { } shared)
            {
                defaults[u] = shared(blank);
                framed[u] = [];
                continue;
            }

            if (units[u].IsDefault is { } isDefault && !isDefault(blank))
                throw new InvalidOperationException($"Unit '{units[u].Name}' IsDefault predicate rejected a default CharacterSnapshot.");

            w.Reset();
            units[u].Write(w, blank, tables);
            var raw = w.ToArray();
            defaults[u] = raw;

            f.Reset();
            f.WriteVarUInt((ulong)raw.Length);
            f.WriteBytes(raw);
            framed[u] = f.ToArray();
        }

        return (defaults, framed);
    }
}
