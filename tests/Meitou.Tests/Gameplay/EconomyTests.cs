using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Economy;

namespace Meitou.Tests.Gameplay;

/// <summary>
/// Item prices (docs/game/economy.md sections 3 and 4) on synthetic records, against the worked examples of section 4.6.
/// </summary>
public class EconomyTests
{
    const uint New = 0x10;

    internal static FcsRecord Rec(string id, FcsRecordType type, Action<FcsRecord>? fill = null)
    {
        var r = new FcsRecord { StringId = id, Flags = New, Name = id, RecordType = type };
        fill?.Invoke(r);
        return r;
    }

    internal static GameDatabase Db(params FcsRecord[] records)
    {
        var file = new FcsFile();
        file.Records.AddRange(records);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    static FcsRecord Armour(string id, int cls, int material, int value, int slot) => Rec(id, FcsRecordType.Armour, r =>
    {
        r.Ints["class"] = cls;
        r.Ints["material type"] = material;
        r.Ints["value"] = value;
        r.Ints["slot"] = slot;
        r.Floats["relative price mult"] = 1;
        r.References["part coverage"] = [new FcsReference("chest-t", 100, 0, 0)];
    });
}
