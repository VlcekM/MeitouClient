using System.Numerics;

namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// What a replica client tells the server about the seat it plays besides its commands (docs/replication.md "Replica session"): where it looks, what
/// its pointer and windows single out, how far its characters are drawn and which event streams it wants. One message, sent when something in it
/// changed; the hub puts each value on the client's seat (<see cref="Player.PlayerSeat"/>) and its connection. A lying client costs the server
/// nothing: every list and string is bounded and the values are display and scheduling inputs, never state.
/// </summary>
/// <param name="View">Where the player looks (the camera's focus); null: nowhere known.</param>
/// <param name="Pointed">The character under the pointer, or <see cref="CharacterId.None"/>.</param>
/// <param name="HighlightCentre">The camera's focus while the Highlight key is held, else null.</param>
/// <param name="ShownMachines">The machines (production sites by key) whose windows are open.</param>
/// <param name="AllSelectedGrids">Whether every selected character's inventory grid is wanted.</param>
/// <param name="ShownInteriors">The buildings whose interior the player sees; null: no view.</param>
/// <param name="Near">The near radius of the far cadence round the view (0: the server's).</param>
/// <param name="Gigantic">The near radius for gigantic races (0: the server's).</param>
/// <param name="FormationDrag">The player's formation drag setting.</param>
/// <param name="SquadFormations">The player's advanced squad formations setting.</param>
/// <param name="Wanted">The event streams the client plays.</param>
public sealed record SeatInterestMessage(
    Vector3? View, CharacterId Pointed, Vector3? HighlightCentre, IReadOnlyList<string> ShownMachines, bool AllSelectedGrids,
    IReadOnlySet<string>? ShownInteriors, float Near, float Gigantic, bool FormationDrag, bool SquadFormations, EventStreams Wanted)
{
    /// <summary>
    /// How far from <see cref="HighlightCentre"/> the client outlines characters (the player's setting), clamped to the seat's range on reading.
    /// </summary>
    public float HighlightReach { get; init; } = Player.PlayerSeat.DefaultHighlightReach;

    /// <summary>
    /// Whether this player has muted their microphone or disabled proximity voice chat (<see cref="Player.PlayerSeat.VoiceMuted"/>).
    /// </summary>
    public bool VoiceMuted { get; init; }

    /// <summary>
    /// The most machines a message names.
    /// </summary>
    public const int MaxMachines = 64;

    /// <summary>
    /// The most interiors a message names.
    /// </summary>
    public const int MaxInteriors = 512;

    /// <summary>
    /// The longest key (UTF-8 bytes) of a machine or an interior.
    /// </summary>
    public const int MaxKeyBytes = 96;

    /// <summary>
    /// Whether two messages say the same (the client sends one only when this is false).
    /// </summary>
    public bool Says(SeatInterestMessage? other) =>
        other is not null && View == other.View && Pointed == other.Pointed && HighlightCentre == other.HighlightCentre
        && HighlightReach == other.HighlightReach && VoiceMuted == other.VoiceMuted
        && AllSelectedGrids == other.AllSelectedGrids && Near == other.Near && Gigantic == other.Gigantic && FormationDrag == other.FormationDrag
        && SquadFormations == other.SquadFormations && Wanted == other.Wanted && ShownMachines.SequenceEqual(other.ShownMachines)
        && (ShownInteriors is null ? other.ShownInteriors is null : other.ShownInteriors is not null && ShownInteriors.SetEquals(other.ShownInteriors));

    /// <summary>
    /// Writes the message (without its kind byte).
    /// </summary>
    public void Write(WireWriter writer)
    {
        WriteOptional(writer, View);
        writer.WriteCharacterId(Pointed);
        WriteOptional(writer, HighlightCentre);
        WriteKeys(writer, ShownMachines.Take(MaxMachines).ToList());
        writer.WriteBit(AllSelectedGrids);
        writer.WriteBit(FormationDrag);
        writer.WriteBit(SquadFormations);
        writer.WriteBit(ShownInteriors is not null);
        if (ShownInteriors is not null) WriteKeys(writer, ShownInteriors.Take(MaxInteriors).ToList());

        writer.WriteFloat(Near);
        writer.WriteFloat(Gigantic);
        writer.WriteByte((byte)Wanted);
        writer.WriteFloat(HighlightReach);
        writer.WriteBit(VoiceMuted);
    }

    /// <summary>
    /// Reads a message (the kind byte already taken); throws <see cref="WireException"/> for one that is malformed or over its bounds.
    /// </summary>
    public static SeatInterestMessage Read(WireReader reader)
    {
        var view = ReadOptional(reader);
        var pointed = reader.ReadCharacterId();
        var highlight = ReadOptional(reader);
        var machines = ReadKeys(reader, MaxMachines);
        bool grids = reader.ReadBit(), drag = reader.ReadBit(), formations = reader.ReadBit();
        var interiors = reader.ReadBit() ? ReadKeys(reader, MaxInteriors).ToHashSet(StringComparer.Ordinal) : null;
        float near = reader.ReadFloat(), gigantic = reader.ReadFloat();
        var wanted = (EventStreams)reader.ReadByte() & EventStreams.All;
        float reach = Player.PlayerSeat.ClampHighlightReach(reader.ReadFloat());
        bool voiceMuted = reader.ReadBit();

        return new SeatInterestMessage(view, pointed, highlight, machines, grids, interiors, Radius(near), Radius(gigantic), drag, formations, wanted)
        {
            HighlightReach = reach,
            VoiceMuted = voiceMuted,
        };
    }

    /// <summary>
    /// A near radius a client sent: finite, 0 (the server's own) or within the world's size.
    /// </summary>
    static float Radius(float radius) =>
        float.IsFinite(radius) && radius > 0 ? Math.Min(radius, Data.World.WorldLayout.WorldSize) : 0;

    /// <summary>
    /// Writes a presence bit and, when there is one, the position.
    /// </summary>
    static void WriteOptional(WireWriter writer, Vector3? position)
    {
        writer.WriteBit(position is not null);
        if (position is { } at) writer.WriteVector3(at);
    }

    /// <summary>
    /// Reads what <see cref="WriteOptional"/> wrote; a position that is not finite is read as none.
    /// </summary>
    static Vector3? ReadOptional(WireReader reader)
    {
        if (!reader.ReadBit()) return null;

        var at = reader.ReadVector3();
        return float.IsFinite(at.X) && float.IsFinite(at.Y) && float.IsFinite(at.Z) ? at : null;
    }

    /// <summary>
    /// Writes a list of keys.
    /// </summary>
    static void WriteKeys(WireWriter writer, List<string> keys)
    {
        writer.WriteVarUInt((ulong)keys.Count);
        foreach (string key in keys) writer.WriteString(key);
    }

    /// <summary>
    /// Reads at most <paramref name="max"/> keys, each within <see cref="MaxKeyBytes"/>.
    /// </summary>
    static List<string> ReadKeys(WireReader reader, int max)
    {
        int count = reader.ReadCount(8);
        if (count > max) throw new WireException("Too many keys in a seat interest message.");

        var keys = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            string key = reader.ReadString() ?? "";
            if (System.Text.Encoding.UTF8.GetByteCount(key) > MaxKeyBytes) throw new WireException("A key in a seat interest message is too long.");

            keys.Add(key);
        }

        return keys;
    }
}
