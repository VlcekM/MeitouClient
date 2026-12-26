using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Economy;
using static Meitou.Tests.Gameplay.EconomyTests;

namespace Meitou.Tests.Gameplay;

/// <summary>
/// The maker of a town's unique weapons (docs/game/economy.md "Artifacts") when several manufacturers list the model.
/// </summary>
public class ArtifactMakerTests
{
    /// <summary>
    /// A mod's own maker lists the base game's models too (#3834): it loads last, but the original's list has it first, so the base game's maker
    /// keeps them.
    /// </summary>
    [Fact]
    public void A_model_two_makers_list_goes_to_the_last_in_the_originals_list_order()
    {
        var db = Db(
            Rec("sword", FcsRecordType.Weapon, r => r.Ints["value"] = 10),
            Rec("model", FcsRecordType.MaterialSpecsWeapon),
            Maker("1057-gamedata.base", 30),
            Maker("5065357-Universal Wasteland Expansion.mod", 40),
            Rec("art", FcsRecordType.Artifacts, r => r.References["weapons"] = [new FcsReference("model", 1, 0, 0)]),
            Rec("town", FcsRecordType.Town, r =>
            {
                r.Ints["type"] = 2;
                r.Ints["gear artifacts max value"] = 100000;
            }));
        var plan = Artifacts.Plan(db, [new ArtifactTown(0, TownData.From(db.Find("town")!), Vector3.Zero)]);

        Assert.Equal([new ArtifactStack("sword", "model", "1057-gamedata.base", 30, 1)], plan[0]);
    }

    /// <summary>
    /// A maker of the sword whose level for the model is <paramref name="level"/>.
    /// </summary>
    static FcsRecord Maker(string id, int level) => Rec(id, FcsRecordType.WeaponManufacturer, r =>
    {
        r.References["weapon models"] = [new FcsReference("model", level, 100, 0)];
        r.References["weapon types"] = [new FcsReference("sword", 0, 0, 0)];
    });
}
