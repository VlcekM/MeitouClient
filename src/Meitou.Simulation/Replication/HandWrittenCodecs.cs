using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The codecs of types the generic one cannot do by their members, written by hand and registered when <see cref="WireCodecs"/> starts.
/// </summary>
internal static class HandWrittenCodecs
{
    /// <summary>
    /// The least bits an <see cref="FcsRecord"/> takes: six numbers and strings, and the count of each of its nine tables.
    /// </summary>
    const int FcsRecordMinBits = 15 * 8;

    /// <summary>
    /// Registers the codecs.
    /// </summary>
    public static void Register()
    {
        WireCodecs.Register<FcsRecord>(WriteFcsRecord, ReadFcsRecord, FcsRecordMinBits);
        WireCodecs.Register<GameRecord>(WriteGameRecord, ReadGameRecord);
        WireCodecs.Register<FarmData>(WriteFarmData, ReadFarmData);
        WireCodecs.Register<BonePose>(WriteBonePose, ReadBonePose, 8 + 32);
        WireCodecs.Register<ModifierTarget>(WriteModifierTarget, ReadModifierTarget, 8 + 8 + 8);
        WireCodecs.Register<InventoryItemToken>(WriteToken, ReadToken, 7 * 8);
        GridPatchCodecs.Register();
    }

    /// <summary>
    /// Builds the codecs the hand-written ones use (the tables of an <see cref="FcsRecord"/>), so none is built while a command is being read.
    /// </summary>
    public static void Warm()
    {
        WireCodecs.For<OrderedDictionary<string, bool>>();
        WireCodecs.For<OrderedDictionary<string, float>>();
        WireCodecs.For<OrderedDictionary<string, int>>();
        WireCodecs.For<OrderedDictionary<string, Vector3>>();
        WireCodecs.For<OrderedDictionary<string, Vector4>>();
        WireCodecs.For<OrderedDictionary<string, string>>();
        WireCodecs.For<OrderedDictionary<string, List<FcsReference>>>();
        WireCodecs.For<List<FcsInstance>>();
    }

    #region GameRecord

    /// <summary>
    /// Writes a game data record: a bit for whether it is local (<see cref="GameRecord.IsLocal"/>, a record of a level file's own database, which the
    /// machine that reads has no copy of by string id), then a local record whole (who defined it and its fields) and any other as its string id,
    /// which the machine that reads finds in its own game data.
    /// </summary>
    static void WriteGameRecord(WireWriter w, GameRecord record)
    {
        w.WriteBit(record.IsLocal);

        if (!record.IsLocal)
        {
            w.WriteInterned(record.StringId);
            return;
        }

        w.WriteInterned(record.DefinedBy);
        w.WriteVarUInt((ulong)record.ModifiedBy.Count);
        foreach (string file in record.ModifiedBy) w.WriteInterned(file);

        WireCodecs.For<FcsRecord>().Write(w, record.ToFcsRecord());
    }

    /// <summary>
    /// Reads a record <see cref="WriteGameRecord"/> wrote: a local one is made from its fields, any other found by its string id in the reader's
    /// <see cref="WireReader.Records"/>; throws when there is none or it has no such record.
    /// </summary>
    static GameRecord ReadGameRecord(WireReader r)
    {
        if (r.ReadBit()) return ReadLocalRecord(r);

        string id = r.ReadInterned() ?? throw new WireException("A game record has no id.");
        if (r.Records is null) throw new WireException("A game record (" + id + ") was read by a reader that has no game data.");

        return r.Records.Find(id) ?? throw new WireException("The game data has no record " + id + ".");
    }

    /// <summary>
    /// Writes a farm's crop data as the id of its FARM_DATA record: the machine that reads makes it from its own game data.
    /// </summary>
    static void WriteFarmData(WireWriter w, FarmData farm) => w.WriteInterned(farm.Id);

    /// <summary>
    /// Reads a crop <see cref="WriteFarmData"/> wrote from the reader's <see cref="WireReader.Records"/>; throws when there is none or it has no such crop.
    /// </summary>
    static FarmData ReadFarmData(WireReader r)
    {
        string id = r.ReadInterned() ?? throw new WireException("A farm crop has no id.");
        if (r.Records is null) throw new WireException("A farm crop (" + id + ") was read by a reader that has no game data.");

        return r.Records.FindFarm(id) ?? throw new WireException("The game data has no farm crop " + id + ".");
    }

    /// <summary>
    /// Reads a local record: who defined it and which files changed it, then its fields.
    /// </summary>
    static GameRecord ReadLocalRecord(WireReader r)
    {
        string definedBy = r.ReadInterned() ?? "";
        var changedBy = new string[r.ReadCount(8)];
        for (int i = 0; i < changedBy.Length; i++) changedBy[i] = r.ReadInterned() ?? "";

        var record = GameRecord.Local(WireCodecs.For<FcsRecord>().Read(r), definedBy);
        record.ModifiedBy.AddRange(changedBy);
        return record;
    }

    #endregion

    #region InventoryItemToken

    /// <summary>
    /// Writes an item token: its cell, its record and its marks. A token made without <see cref="InventoryItemToken.Tags"/> is told from one made with
    /// them (empty): it checks the shared mark alone (<c>MarksOf</c>), so a presence bit says which.
    /// </summary>
    static void WriteToken(WireWriter w, InventoryItemToken token)
    {
        w.WriteBit(token.TagsOrNull is not null);
        w.WriteVarInt(token.Index);
        w.WriteInterned(token.Record);
        w.WriteInterned(token.Section);
        w.WriteVarInt(token.X);
        w.WriteVarInt(token.Y);
        w.WriteVarInt(token.Quantity);
        w.WriteFloat(token.Quality);
        w.WriteInterned(token.ModTag);
        if (token.TagsOrNull is { } tags) w.WriteInterned(tags);
    }

    /// <summary>
    /// Reads an item token; a null string where the token has none is refused by a strict reader.
    /// </summary>
    static InventoryItemToken ReadToken(WireReader r)
    {
        bool hasTags = r.ReadBit();
        int index = (int)r.ReadVarInt();
        string record = r.ReadInternedNotNull() ?? "";
        string section = r.ReadInternedNotNull() ?? "";
        int x = (int)r.ReadVarInt();
        int y = (int)r.ReadVarInt();
        int quantity = (int)r.ReadVarInt();
        float quality = r.ReadFloat();
        var token = new InventoryItemToken(index, record, section, x, y, quantity, quality) { ModTag = r.ReadInternedNotNull() ?? "" };
        return hasTags ? token with { Tags = r.ReadInternedNotNull() ?? "" } : token;
    }

    #endregion

    #region BonePose

    /// <summary>
    /// Writes a bone pose: its bone count, its blend, then each bone's flag, rotation and position.
    /// </summary>
    static void WriteBonePose(WireWriter w, BonePose pose)
    {
        w.WriteVarUInt((ulong)pose.Set.Length);
        w.WriteFloat(pose.Weight);
        foreach (bool set in pose.Set) w.WriteBit(set);

        foreach (var rotation in pose.Rotation) w.WriteQuaternion(rotation);

        foreach (var position in pose.Position) w.WriteVector3(position);
    }

    /// <summary>
    /// Reads a bone pose.
    /// </summary>
    static BonePose ReadBonePose(WireReader r)
    {
        int count = r.ReadCount(1 + 128 + 96);
        var pose = new BonePose(count) { Weight = r.ReadFloat() };
        for (int k = 0; k < count; k++) pose.Set[k] = r.ReadBit();

        for (int k = 0; k < count; k++) pose.Rotation[k] = r.ReadQuaternion();

        for (int k = 0; k < count; k++) pose.Position[k] = r.ReadVector3();

        return pose;
    }

    #endregion

    #region ModifierTarget

    /// <summary>
    /// Writes a status effect's modifier target: its kind number, its value and its food.
    /// </summary>
    static void WriteModifierTarget(WireWriter w, ModifierTarget target)
    {
        var (kind, value, food) = target.Parts;
        w.WriteVarUInt((ulong)kind);
        w.WriteVarInt(value);
        w.WriteInterned(food);
    }

    /// <summary>
    /// Reads a modifier target; throws for a kind number there is none of.
    /// </summary>
    static ModifierTarget ReadModifierTarget(WireReader r)
    {
        int kind = (int)Math.Min(r.ReadVarUInt(), int.MaxValue);
        int value = (int)r.ReadVarInt();
        return ModifierTarget.FromParts(kind, value, r.ReadInterned()) ?? throw new WireException("There is no modifier target kind " + kind + ".");
    }

    #endregion

    #region FcsRecord

    /// <summary>
    /// Writes an <see cref="FcsRecord"/>: its numbers, its names, then its tables (booleans, floats, integers, vectors, strings, file names,
    /// references and instances) as the generic codec writes them. Its lazy tables are the reason it has no generic codec (they are properties with
    /// no setter, and its caches are fields no member stands for).
    /// </summary>
    static void WriteFcsRecord(WireWriter w, FcsRecord record)
    {
        w.WriteVarUInt(record.ByteSize);
        w.WriteVarInt(record.Type);
        w.WriteVarInt(record.Id);
        w.WriteInterned(record.Name);
        w.WriteInterned(record.StringId);
        w.WriteVarUInt(record.Flags);

        WireCodecs.For<OrderedDictionary<string, bool>>().Write(w, record.Bools);
        WireCodecs.For<OrderedDictionary<string, float>>().Write(w, record.Floats);
        WireCodecs.For<OrderedDictionary<string, int>>().Write(w, record.Ints);
        WireCodecs.For<OrderedDictionary<string, Vector3>>().Write(w, record.Vector3S);
        WireCodecs.For<OrderedDictionary<string, Vector4>>().Write(w, record.Vector4S);
        WireCodecs.For<OrderedDictionary<string, string>>().Write(w, record.Strings);
        WireCodecs.For<OrderedDictionary<string, string>>().Write(w, record.Filenames);
        WireCodecs.For<OrderedDictionary<string, List<FcsReference>>>().Write(w, record.References);
        WireCodecs.For<List<FcsInstance>>().Write(w, record.Instances);
    }

    /// <summary>
    /// Reads an <see cref="FcsRecord"/> <see cref="WriteFcsRecord"/> wrote.
    /// </summary>
    static FcsRecord ReadFcsRecord(WireReader r)
    {
        var record = new FcsRecord
        {
            ByteSize = (uint)r.ReadVarUInt(),
            Type = (int)r.ReadVarInt(),
            Id = (int)r.ReadVarInt(),
            Name = r.ReadInterned() ?? "",
            StringId = r.ReadInterned() ?? "",
            Flags = (uint)r.ReadVarUInt()
        };

        Fill(record.Bools, WireCodecs.For<OrderedDictionary<string, bool>>().Read(r));
        Fill(record.Floats, WireCodecs.For<OrderedDictionary<string, float>>().Read(r));
        Fill(record.Ints, WireCodecs.For<OrderedDictionary<string, int>>().Read(r));
        Fill(record.Vector3S, WireCodecs.For<OrderedDictionary<string, Vector3>>().Read(r));
        Fill(record.Vector4S, WireCodecs.For<OrderedDictionary<string, Vector4>>().Read(r));
        Fill(record.Strings, WireCodecs.For<OrderedDictionary<string, string>>().Read(r));
        Fill(record.Filenames, WireCodecs.For<OrderedDictionary<string, string>>().Read(r));
        Fill(record.References, WireCodecs.For<OrderedDictionary<string, List<FcsReference>>>().Read(r));
        record.Instances.AddRange(WireCodecs.For<List<FcsInstance>>().Read(r));
        return record;
    }

    /// <summary>
    /// Adds <paramref name="read"/>'s pairs to <paramref name="table"/> in order.
    /// </summary>
    static void Fill<T>(OrderedDictionary<string, T> table, OrderedDictionary<string, T> read)
    {
        foreach (var pair in read) table[pair.Key] = pair.Value;
    }

    #endregion
}
