using Meitou.Data.Fcs;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Trading;

/// <summary>
/// What makes two items units of one kind for the server's unique respawn (<see cref="UniqueRespawn"/>) and Meitou limit (<see cref="MeitouLimit"/>):
/// the record, and a weapon's model and maker ("" for any other item).
/// </summary>
readonly record struct ItemKind(string Record, string Material, string Company)
{
    /// <summary>
    /// An item's kind.
    /// </summary>
    public static ItemKind Of(ItemInstance item) => Of(item.Record, item.Type == FcsRecordType.Weapon, item.MaterialId, item.CompanyId);

    /// <summary>
    /// The kind of a unit of <paramref name="record"/>: when <paramref name="weapon"/>, of model <paramref name="model"/> by
    /// <paramref name="maker"/>.
    /// </summary>
    public static ItemKind Of(string record, bool weapon, string model, string maker) =>
        weapon ? new ItemKind(record, model, maker) : new ItemKind(record, "", "");
}
