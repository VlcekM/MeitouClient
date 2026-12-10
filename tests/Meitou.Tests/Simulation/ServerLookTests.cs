using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Factions;
using Meitou.Tests.Combat;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A dedicated server's looks (<see cref="ServerScaling.ClanKinLooks"/>, <see cref="ServerScaling.SharedPerLook"/>, docs/simulation.md "Server
/// scaling"): a human player's character senses its own clan as kin and not every player's character in the world, and a look takes in only so many
/// of its squad's shared sightings, the start rotating with the tick. A single player's world keeps the old looks.
/// </summary>
public class ServerLookTests
{
    #region Rig

    /// <summary>
    /// A server's settings with the far cadence tiers off (a period of 1 in both), so that every character looks every tick as in a single player's
    /// world; the tiers' own tests are <see cref="CadenceTierTests"/>.
    /// </summary>
    static ServerScaling Server(int sharedPerLook = 20, bool clanKinLooks = true) =>
        new() { SharedPerLook = sharedPerLook, ClanKinLooks = clanKinLooks, MidTicks = 1, FarTicks = 1 };

    /// <summary>
    /// The faction of the clan the lookers belong to, and of another clan.
    /// </summary>
    const int Mine = 5, Other = 6;

    /// <summary>
    /// A world with only the look system (every character looks every tick, no attack on sight) and the characters added to it.
    /// </summary>
    sealed class Rig : IDisposable
    {
        /// <summary>
        /// The world, a server's when the rig was made with settings.
        /// </summary>
        public SimWorld World { get; }

        /// <summary>
        /// The look system.
        /// </summary>
        public AggroSystem Aggro { get; }

        /// <summary>
        /// A rig for a server with <paramref name="server"/>, or a single player's world for null.
        /// </summary>
        public Rig(ServerScaling? server)
        {
            Aggro = new AggroSystem(FactionRelations.Build([]), new AggroSettings { AttackOnSight = false, ScanEveryTicks = 1 });
            var settings = new WorldSettings { Seed = 4, Threads = 1, PublishSnapshots = false, Server = server };
            World = new SimWorld(settings, new OpenGroundWalkability((_, _) => 150), [Aggro]);
        }

        /// <summary>
        /// Ends the world.
        /// </summary>
        public void Dispose() => World.Dispose();

        /// <summary>
        /// Adds a character of <paramref name="faction"/> at <paramref name="at"/> that looks (a body to sense with); <paramref name="player"/>:
        /// a player character, in <paramref name="squad"/> when it is not -1.
        /// </summary>
        public CharacterId Add(Vector3 at, int faction, bool player, int squad = -1)
        {
            var cold = new Combatant { Name = "c" }.MakeCold();
            (cold.Faction, cold.IsPlayer, cold.SquadId) = (faction, player, squad);
            var hot = new CharacterHot { Position = at, Health = 100, MaxSpeed = 60, WalkSpeed = 15 };
            return World.Characters.Spawn(hot, cold, 0);
        }

        /// <summary>
        /// Whether the look of <paramref name="looker"/> holds an entry for <paramref name="target"/>.
        /// </summary>
        public bool Senses(CharacterId looker, CharacterId target) => Aggro.SensesOf(looker.Slot)?.IndexOf(target.Slot, target.Generation) >= 0;
    }

    #endregion

    #region Census

    /// <summary>
    /// Adds the living characters of <paramref name="table"/> to a census taken <paramref name="byClan"/> or not.
    /// </summary>
    static LookCensus CensusOf(CharacterTable table, bool byClan)
    {
        var census = new LookCensus();
        census.Begin(8, byClan);
        var relations = FactionRelations.Build([]);
        for (int slot = 0; slot < table.HighWater; slot++) census.Add(table, slot, relations);

        return census;
    }

    /// <summary>
    /// A table of player characters of two clans, interleaved by slot, and a non-player character of the first clan.
    /// </summary>
    static CharacterTable TableOfTwoClans()
    {
        var table = new CharacterTable(8);
        (int Faction, bool Player)[] spawns = [(Mine, true), (Other, true), (Mine, false), (Other, true), (Mine, true), (Mine, true)];

        foreach (var (faction, player) in spawns)
            table.Spawn(new CharacterHot(), new CharacterCold { Faction = faction, IsPlayer = player }, 0);

        return table;
    }

    /// <summary>
    /// A census by clan lists a faction's player characters only, in slot order, and nobody for a faction with none; a census not by clan lists every
    /// player's character for any faction (a single player's world's), and the non-player character is in neither.
    /// </summary>
    [Fact]
    public void A_census_by_clan_counts_only_the_factions_own_player_characters()
    {
        var table = TableOfTwoClans();

        var byClan = CensusOf(table, byClan: true);

        Assert.Equal([0, 4, 5], byClan.PlayerSlotsOf(Mine));
        Assert.Equal([1, 3], byClan.PlayerSlotsOf(Other));
        Assert.Empty(byClan.PlayerSlotsOf(7));

        var everyone = CensusOf(table, byClan: false);

        Assert.Equal([0, 1, 3, 4, 5], everyone.PlayerSlotsOf(Mine));
        Assert.Equal([0, 1, 3, 4, 5], everyone.PlayerSlotsOf(7));
    }

    /// <summary>
    /// A census begun again forgets the last one's clans: a clan whose characters are gone lists none.
    /// </summary>
    [Fact]
    public void A_new_census_by_clan_forgets_the_last_ones_clans()
    {
        var table = TableOfTwoClans();
        var census = CensusOf(table, byClan: true);
        var relations = FactionRelations.Build([]);

        census.Begin(8, byClan: true);
        census.Add(table, 1, relations);

        Assert.Empty(census.PlayerSlotsOf(Mine));
        Assert.Equal([1], census.PlayerSlotsOf(Other));
    }

    #endregion

    #region Kin

    /// <summary>
    /// A looker of <paramref name="mine"/> at the origin with a mate of its clan and a player character of another clan, 900 units off on either side
    /// (beyond the gather's near reach, within the players' hearing), each ticked once: who it senses. The tick is one where the far gather does not run
    /// (the looker is in slot 1), so only the kin pass can sense a character that far.
    /// </summary>
    static (bool Clan, bool Stranger) KinSensed(ServerScaling? server)
    {
        using var rig = new Rig(server);
        rig.Add(new Vector3(0, 150, 9000), 2, player: false);
        var looker = rig.Add(new Vector3(0, 150, 0), Mine, player: true);
        var clan = rig.Add(new Vector3(900, 150, 0), Mine, player: true);
        var stranger = rig.Add(new Vector3(-900, 150, 0), Other, player: true);

        rig.World.RunTick();

        return (rig.Senses(looker, clan), rig.Senses(looker, stranger));
    }

    /// <summary>
    /// On a server a player's character senses its own clan as kin and no other clan's player character (<see cref="ServerScaling.ClanKinLooks"/>);
    /// in a single player's world, or with the setting off, every player's character is kin. Catches kin counted for every clan on a server, or the
    /// clan lists applied to a single player's world.
    /// </summary>
    [Fact]
    public void A_server_looker_senses_its_own_clan_as_kin_and_a_single_players_every_players_character()
    {
        Assert.Equal((true, false), KinSensed(Server()));
        Assert.Equal((true, true), KinSensed(Server(clanKinLooks: false)));
        Assert.Equal((true, true), KinSensed(null));
    }

    #endregion

    #region Shared sightings

    /// <summary>
    /// A clan squad that shares its sightings: a looker, a mate who sees for it, a third member with no body that never looks (so the squad's
    /// sightings never age: ageing waits for every member's look), and sighted characters spread out so that only the looker's shared reach takes
    /// them in.
    /// </summary>
    sealed class SquadRig : IDisposable
    {
        /// <summary>
        /// The world and the look system.
        /// </summary>
        public Rig Rig { get; }

        /// <summary>
        /// The squad's member whose shared sightings are looked at.
        /// </summary>
        public CharacterId Looker { get; }

        /// <summary>
        /// The characters in the squad's shared sightings that the looker can sense (the near ones).
        /// </summary>
        public IReadOnlyList<CharacterId> Reachable { get; }

        /// <summary>
        /// A squad of the player's faction of a looker at the origin, a mate far off and a body-less member, a ring of <paramref name="near"/> characters
        /// 2200 units off (beyond the looker's sight and its gather, within its shared reach of twice its sight) and <paramref name="far"/> characters
        /// 5000 off (beyond that too), all put in the squad's shared sightings by the mate; the far ones have the lower slots, so they come first in
        /// the list a look takes from. Ticked once before so the look system holds the slots.
        /// </summary>
        public SquadRig(ServerScaling? server, int near, int far)
        {
            Rig = new Rig(server);
            var world = Rig.World;
            world.Player.Faction = Mine;
            var squad = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Faction = Mine };
            world.Squads.Add(squad);
            var sighted = new List<CharacterId>();

            for (int i = 0; i < far; i++) sighted.Add(Rig.Add(Ring(5000, i, far), 2, player: false));
            for (int i = 0; i < near; i++) sighted.Add(Rig.Add(Ring(2200, i, near), 2, player: false));

            Looker = Rig.Add(new Vector3(0, 150, 0), Mine, player: false, squad.Id);
            var mate = Rig.Add(new Vector3(0, 150, 20000), Mine, player: false, squad.Id);
            var bodyless = world.Characters.Spawn(new CharacterHot { Position = new Vector3(0, 150, -20000), Health = 100 },
                new CharacterCold { Faction = Mine, SquadId = squad.Id }, 0);
            squad.Members.AddRange([Looker, mate, bodyless]);
            squad.Leader = Looker;
            world.RunTick();

            foreach (var target in sighted) Rig.Aggro.Force(world, mate.Slot, target.Slot);

            Reachable = sighted.Skip(far).ToList();
        }

        /// <summary>
        /// Ends the world.
        /// </summary>
        public void Dispose() => Rig.Dispose();

        /// <summary>
        /// How many of the <see cref="Reachable"/> characters the looker holds an entry for.
        /// </summary>
        public int Known() => Reachable.Count(target => Rig.Senses(Looker, target));
    }

    /// <summary>
    /// The point <paramref name="i"/> of <paramref name="count"/> on a ring of <paramref name="radius"/> round the origin.
    /// </summary>
    static Vector3 Ring(float radius, int i, int count)
    {
        float angle = MathF.Tau * i / count;
        return new Vector3(MathF.Cos(angle) * radius, 150, MathF.Sin(angle) * radius);
    }

    /// <summary>
    /// A look takes in at most <see cref="ServerScaling.SharedPerLook"/> (20) of its squad's shared sightings it holds no entry for: of 30 it can
    /// sense the first look holds 20 and the next the rest; in a single player's world the first look takes all 30, and a server with a larger cap
    /// does the same. Catches a cap that is not applied, applied to a single player's world, or one that stops the rest ever being taken.
    /// </summary>
    [Theory]
    [InlineData(20, 20)]
    [InlineData(25, 25)]
    [InlineData(100, 30)]
    [InlineData(-1, 30)]
    public void A_look_takes_in_at_most_the_shared_cap_of_the_squads_sightings(int cap, int firstLook)
    {
        using var squad = new SquadRig(cap < 0 ? null : Server(cap), near: 30, far: 0);

        squad.Rig.World.RunTick();

        Assert.Equal(firstLook, squad.Known());

        squad.Rig.World.RunTicks(2);

        Assert.Equal(30, squad.Known());
    }

    /// <summary>
    /// The shared sightings a look takes are taken from a start that moves with the tick, so a candidate it cannot sense does not use the cap up at
    /// every look: with 20 sightings beyond reach in the lower slots (the first 20 of the list) and 10 within, a look from the list's start would
    /// find only the unreachable ones for good; the rotation reaches all 10 within one round of the list (30 looks). A single player's look takes
    /// the reachable ones at once.
    /// </summary>
    [Fact]
    public void The_shared_cap_rotates_over_the_candidates_so_every_sensed_one_is_taken_in_a_round()
    {
        using var server = new SquadRig(Server(), near: 10, far: 20);
        int looks = 0;

        while (server.Known() < 10 && looks < 30)
        {
            server.Rig.World.RunTick();
            looks++;
        }

        Assert.Equal(10, server.Known());
        Assert.True(looks > 1, "the capped look took them all at once, so the cap was not in use");

        using var single = new SquadRig(null, near: 10, far: 20);
        single.Rig.World.RunTick();

        Assert.Equal(10, single.Known());
    }

    #endregion
}
