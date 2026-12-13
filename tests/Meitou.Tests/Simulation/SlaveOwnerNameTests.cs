using System.Numerics;
using Meitou.Simulation;
using Meitou.Tests.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The owner a slave's status text names (docs/game/ui-screens.md, the slave status rows): the owner faction's name as the player renamed it.
/// </summary>
public class SlaveOwnerNameTests
{
    /// <summary>
    /// The published owner name of a slave of <paramref name="owner"/> (a faction of <see cref="ArrestTests.Town"/>), with the player's faction
    /// renamed to <paramref name="rename"/> (null: not renamed).
    /// </summary>
    static string OwnerShown(Func<PopulationData, int> owner, string? rename)
    {
        var data = ArrestTests.Town();
        using var population = new PopulationSystem(data);
        var walk = new OpenGroundWalkability((_, _) => 150);
        using var world = new SimWorld(new WorldSettings { Seed = 7 }, walk, [population]);
        world.Player.Faction = data.Relations.PlayerFaction;
        world.Player.FactionName = rename;

        var squad = new Squad { Id = world.Squads.NextId(), TemplateId = "s", Faction = data.Relations.PlayerFaction };
        world.Squads.Add(squad);
        var cold = new Combatant { Name = "slave" }.MakeCold();
        cold.Faction = data.Relations.PlayerFaction;
        cold.SquadId = squad.Id;
        cold.SlaveState = 1;
        cold.SlaveOwner = owner(data);
        var id = world.Characters.Spawn(new CharacterHot { Position = new Vector3(0, 150, 0), Health = 100 }, cold, 0);
        squad.Members.Add(id);
        squad.Leader = id;

        world.RunTicks(1);
        return world.Snapshot.Characters.Single(c => c.Id == id).Slave!.Value.Owner;
    }

    /// <summary>
    /// A slave of the player's faction names the faction as the player renamed it, not the data's "Nameless".
    /// </summary>
    [Fact]
    public void A_slave_of_the_renamed_player_faction_names_the_rename()
    {
        Assert.Equal("Phoenix Glaives", OwnerShown(d => d.Relations.PlayerFaction, "Phoenix Glaives"));
    }

    /// <summary>
    /// Without a rename the player's faction is named as in the data.
    /// </summary>
    [Fact]
    public void A_slave_of_the_unrenamed_player_faction_names_the_data_name()
    {
        Assert.Equal("Nameless", OwnerShown(d => d.Relations.PlayerFaction, null));
    }

    /// <summary>
    /// A slave of another faction keeps that faction's data name whatever the player calls his own.
    /// </summary>
    [Fact]
    public void A_slave_of_another_faction_names_that_faction()
    {
        Assert.Equal("city", OwnerShown(d => d.FactionIndex("50-a"), "Phoenix Glaives"));
    }
}
