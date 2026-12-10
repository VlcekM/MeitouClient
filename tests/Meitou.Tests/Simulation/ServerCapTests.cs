using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The character caps of a dedicated server's human factions (docs/simulation.md "Server scaling", "Anchors, caps and sleepers"): <see
/// cref="ServerScaling.CharacterCap"/> and <see cref="SquadManagement.HeadCap"/> replace CONSTANTS <c>max faction size</c>, and the recruit
/// dialogue, animal buying and a code mod's spawn and join hold to them. A faction several seats play is what the cap calls a clan.
/// </summary>
public class ServerCapTests
{
    #region The caps

    /// <summary>
    /// A faction played by one seat or none is held to the solo cap, one played by several seats to the clan cap, whatever the values are set to.
    /// </summary>
    [Theory]
    [InlineData(0, 12, 40, 12)]
    [InlineData(1, 12, 40, 12)]
    [InlineData(2, 12, 40, 40)]
    [InlineData(9, 12, 40, 40)]
    [InlineData(1, 3, 7, 3)]
    [InlineData(2, 3, 7, 7)]
    public void The_character_cap_is_the_clan_cap_with_several_seats_else_the_solo_cap(int seats, int solo, int clan, int expected)
    {
        var server = new ServerScaling { SoloCharacterCap = solo, ClanCharacterCap = clan };

        Assert.Equal(expected, server.CharacterCap(seats));
    }

    /// <summary>
    /// The defaults are the documented 12 for a solo faction and 40 for a clan.
    /// </summary>
    [Fact]
    public void The_default_caps_are_twelve_for_a_solo_faction_and_forty_for_a_clan()
    {
        Assert.Equal((12, 40), (ServerScaling.Default.CharacterCap(1), ServerScaling.Default.CharacterCap(2)));
    }

    /// <summary>
    /// <see cref="SquadManagement.HeadCap"/> is CONSTANTS <c>max faction size</c> in a single player's world, and on a server the faction's own cap
    /// by the seats that play it.
    /// </summary>
    [Fact]
    public void The_head_cap_follows_the_server_and_the_seats_of_the_faction()
    {
        var (single, _, _, _) = ServerTown.Started(null);
        using var _ = single;
        var (server, _, _, _) = ServerTown.Started(new ServerScaling());
        using var __ = server;
        var host = server.Players.Factions[0];

        Assert.Equal(99, SquadManagement.HeadCap(single, single.Players.Factions[0], 99));
        Assert.Equal(12, SquadManagement.HeadCap(server, host, 99));

        server.Players.AddSeat(host);

        Assert.Equal(40, SquadManagement.HeadCap(server, host, 99));
    }

    #endregion

    #region A mod's spawn and join

    /// <summary>
    /// A faction that holds <paramref name="seats"/> seats, filled with characters up to one short of its cap; the squad of the host's that has room
    /// for the next. A mod's spawn and join take that squad and the faction's cap.
    /// </summary>
    static (SimWorld World, PopulationSystem Population, Squad Room) AlmostFull(int seats, int cap)
    {
        var (world, population, data, _) = ServerTown.Started(new ServerScaling());
        var host = world.Players.Factions[0];
        for (int seat = 1; seat < seats; seat++) world.Players.AddSeat(host);

        Fill(world, population, host, cap - 1);
        var room = SquadManagement.NewSquad(world, host, data.Db, HostPosition(world), "Room");

        return (world, population, room);
    }

    /// <summary>
    /// Where the host's first character stands.
    /// </summary>
    static Vector3 HostPosition(SimWorld world) => ServerTown.SquadPosition(world, world.Players.Seats[0]);

    /// <summary>
    /// Spawns player characters of <paramref name="faction"/> past any cap until it holds <paramref name="heads"/>, ten to a squad.
    /// </summary>
    static void Fill(SimWorld world, PopulationSystem population, PlayerFaction faction, int heads)
    {
        var data = population.Data;
        var at = HostPosition(world);
        var squad = SquadManagement.NewSquad(world, faction, data.Db, at, "Filler");
        while (SquadManagement.CappedHeads(world, faction) < heads)
        {
            if (squad.Members.Count >= 10) squad = SquadManagement.NewSquad(world, faction, data.Db, at, "Filler");

            var id = population.SpawnIntoPlayerSquad(world, squad.Id, "2-t", new Vector2(at.X, at.Z), new SpawnOptions(IgnoreCaps: true));
            Assert.False(id.IsNone, "the filler could not be spawned");
        }
    }

    /// <summary>
    /// A mod's <see cref="PopulationSystem.SpawnIntoPlayerSquad(SimWorld, int, string, Vector2)"/> is refused once the host's faction holds its
    /// cap, a solo faction's 12 or a clan's 40 (not CONSTANTS <c>max faction size</c>, which is 30 here), and takes the character below it.
    /// </summary>
    [Theory]
    [InlineData(1, 12)]
    [InlineData(2, 40)]
    public void A_mods_spawn_is_refused_at_the_cap(int seats, int cap)
    {
        var (world, population, room) = AlmostFull(seats, cap);
        using var _ = world;
        var at = HostPosition(world);
        var spot = new Vector2(at.X, at.Z);

        Assert.False(population.SpawnIntoPlayerSquad(world, room.Id, "2-t", spot).IsNone);
        Assert.Equal(cap, SquadManagement.CappedHeads(world, world.Players.Factions[0]));
        Assert.True(population.SpawnIntoPlayerSquad(world, room.Id, "2-t", spot).IsNone);
        Assert.Equal(cap, SquadManagement.CappedHeads(world, world.Players.Factions[0]));
    }

    /// <summary>
    /// A mod's <see cref="PopulationSystem.JoinPlayerSquad"/> is refused at the cap in the same way, and takes the character below it.
    /// </summary>
    [Theory]
    [InlineData(1, 12)]
    [InlineData(2, 40)]
    public void A_mods_join_is_refused_at_the_cap(int seats, int cap)
    {
        var (world, population, room) = AlmostFull(seats, cap);
        using var _ = world;
        var host = world.Players.Factions[0];
        var first = SpawnNpc(world, population.Data, "2-t", HostPosition(world));
        var second = SpawnNpc(world, population.Data, "2-t", HostPosition(world));

        Assert.True(population.JoinPlayerSquad(world, first, room.Id));
        Assert.Equal(cap, SquadManagement.CappedHeads(world, host));
        Assert.False(population.JoinPlayerSquad(world, second, room.Id));
        Assert.Equal(cap, SquadManagement.CappedHeads(world, host));
        Assert.False(world.Characters.Cold(second.Slot)!.IsPlayer);
    }

    #endregion

    #region Recruiting and buying animals

    /// <summary>
    /// The recruit's and the animal seller's dialogue: one line each, whose effect makes the speaker join the player's squad (DA 18) or opens the
    /// window for buying animals (DA 48).
    /// </summary>
    static List<FcsRecord> DialogueRecords()
    {
        FcsRecord Rec(string id, FcsRecordType type, Action<FcsRecord> set)
        {
            var r = SyntheticTown.Rec(id, type, id);
            set(r);
            return r;
        }

        return
        [
            Rec("join-da", FcsRecordType.DialogAction, r => r.Ints["action name"] = DialogueActions.JoinSquadFast),
            Rec("animals-da", FcsRecordType.DialogAction, r => r.Ints["action name"] = DialogueActions.ChooseAnimalsBuying),
            Rec("recruit-l", FcsRecordType.DialogueLine,
                r => { r.Strings["text0"] = "Count me in."; r.References["effects"] = [SyntheticTown.Ref("join-da")]; }),
            Rec("animals-l", FcsRecordType.DialogueLine,
                r => { r.Strings["text0"] = "See my animals."; r.References["effects"] = [SyntheticTown.Ref("animals-da")]; }),
            Rec("recruit-d", FcsRecordType.Dialogue, r => r.References["lines"] = [SyntheticTown.Ref("recruit-l")]),
            Rec("animals-d", FcsRecordType.Dialogue, r => r.References["lines"] = [SyntheticTown.Ref("animals-l")]),
            Rec("recruit-c", FcsRecordType.Character, r => r.References["dialogue"] = [SyntheticTown.Ref("recruit-d")]),
            Rec("seller-c", FcsRecordType.Character, r => r.References["dialogue"] = [SyntheticTown.Ref("animals-d")]),
        ];
    }

    /// <summary>
    /// A character of record <paramref name="record"/> that is not the player's, alone in a squad of its own at <paramref name="at"/>
    /// (<paramref name="animal"/>: an animal, put into <paramref name="squad"/> when given).
    /// </summary>
    static CharacterId SpawnNpc(SimWorld world, PopulationData data, string record, Vector3 at, bool animal = false, Squad? squad = null)
    {
        int faction = data.FactionIndex("20-t");
        if (squad is null)
        {
            var home = new Vector2(at.X, at.Z);
            squad = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Faction = faction, HomeCentre = home, HomeRadius = 10 };
            world.Squads.Add(squad);
        }

        var cold = new Meitou.Tests.Combat.Combatant { Name = record }.MakeCold();
        (cold.Faction, cold.RecordId, cold.Inventory, cold.SquadId) = (faction, record, new Meitou.Simulation.Items.Inventory(), squad.Id);
        if (animal) cold.Animal = new AnimalData { StringId = "4-t" };

        var hot = new CharacterHot { Position = at, Health = 100, MaxSpeed = 60, WalkSpeed = 15, Task = (byte)CharacterTask.Idle };
        var id = world.Characters.Spawn(hot, cold, 0);
        squad.Members.Add(id);
        if (squad.Leader.IsNone) squad.Leader = id;

        return id;
    }

    /// <summary>
    /// The host's leader talks to <paramref name="npc"/>, one step from it, and the conversation runs out.
    /// </summary>
    static void TalkTo(SimWorld world, CharacterId npc)
    {
        var hero = world.Squads.Find(world.Players.Seats[0].Squad)!.Leader;
        ServerTown.Give(world, new TalkOrder(hero, npc) { Tick = world.Tick });
        world.RunTicks(4);
    }

    /// <summary>
    /// A recruit who offers to join (DA 18) joins a faction below its cap and is refused at it ("It looks like your squad is a little full."), the
    /// same for a solo faction (12; CONSTANTS <c>max faction size</c> is 30 here) and a faction several seats play (40). Catches a recruit that is
    /// still held to the game's limit, or one that ignores the cap.
    /// </summary>
    [Theory]
    [InlineData(1, 12)]
    [InlineData(2, 40)]
    public void A_recruit_is_refused_at_the_cap(int seats, int cap)
    {
        var (world, population, data, _) = ServerTown.Started(new ServerScaling(), extra: DialogueRecords());
        using var _ = world;
        var host = world.Players.Factions[0];
        for (int seat = 1; seat < seats; seat++) world.Players.AddSeat(host);

        Fill(world, population, host, cap - 1);
        var at = HostPosition(world) + new Vector3(20, 0, 0);
        var first = SpawnNpc(world, data, "recruit-c", at);
        var second = SpawnNpc(world, data, "recruit-c", at + new Vector3(0, 0, 20));
        world.TakeMessages();

        TalkTo(world, first);

        Assert.True(world.Characters.Cold(first.Slot)!.IsPlayer);
        Assert.Equal(cap, SquadManagement.CappedHeads(world, host));

        TalkTo(world, second);

        Assert.False(world.Characters.Cold(second.Slot)!.IsPlayer);
        Assert.Equal(cap, SquadManagement.CappedHeads(world, host));
        Assert.Contains("It looks like your squad is a little full.", world.TakeMessages());
    }

    /// <summary>
    /// Buying an animal from a seller (DA 48) is refused at the cap with the window kept open and the money kept, and goes through below it, the same
    /// for a solo faction and one several seats play. Catches a purchase held to the game's limit or to none.
    /// </summary>
    [Theory]
    [InlineData(1, 12)]
    [InlineData(2, 40)]
    public void An_animal_purchase_is_refused_at_the_cap(int seats, int cap)
    {
        var (world, population, data, _) = ServerTown.Started(new ServerScaling(), extra: DialogueRecords());
        using var _ = world;
        var host = world.Players.Factions[0];
        for (int seat = 1; seat < seats; seat++) world.Players.AddSeat(host);

        Fill(world, population, host, cap - 1);
        var at = HostPosition(world) + new Vector3(20, 0, 0);
        var seller = SpawnNpc(world, data, "seller-c", at);
        var sellerSquad = world.Squads.Find(world.Characters.Cold(seller.Slot)!.SquadId)!;
        var animals = Enumerable.Range(0, 2).Select(_ => SpawnNpc(world, data, "4-t", at, animal: true, sellerSquad)).ToArray();
        host.Money = 1_000_000;
        var dialogue = world.SystemOf<DialogueSystem>()!;

        TalkTo(world, seller);
        Assert.NotNull(dialogue.PublishCharacterTrade());

        ServerTown.Give(world, new ConfirmCharacterTrade([animals[0], animals[1]]) { Tick = world.Tick });

        Assert.Equal(cap - 1, SquadManagement.CappedHeads(world, host));
        Assert.NotNull(dialogue.PublishCharacterTrade());
        Assert.Equal(1_000_000, host.Money);

        ServerTown.Give(world, new ConfirmCharacterTrade([animals[0]]) { Tick = world.Tick });

        Assert.Equal(cap, SquadManagement.CappedHeads(world, host));
        Assert.True(world.Characters.Cold(animals[0].Slot)!.IsPlayer);
        Assert.True(host.Money < 1_000_000);
    }

    #endregion
}
