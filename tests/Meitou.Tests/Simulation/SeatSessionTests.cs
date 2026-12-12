using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;
using static Meitou.Tests.Gameplay.EconomyTests;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Trade and dialogue sessions are per seat (docs/simulation.md "Players"): each seat has its own trade and conversation window, pays from and into
/// its own faction's purse, and a trader or an NPC that one seat is busy with refuses the others until it is free.
/// </summary>
public class SeatSessionTests
{
    static FcsReference Ref(string id, int v0 = 0) => new(id, v0, 0, 0);

    /// <summary>
    /// A market (<see cref="TradeTests"/>' data) plus an NPC whose conversation opens with "Hello." and offers one reply, "Bye.", which ends it.
    /// </summary>
    static PopulationData Data() => TradeTests.Data([
        .. TradeTests.Shops,
        Rec("keeper-t", FcsRecordType.Character, r => r.Bools["is trader"] = true),
        Rec("talker-t", FcsRecordType.Character, r => { r.Name = "Talker"; r.References["dialogue"] = [Ref("hi-d")]; }),
        Rec("hi-d", FcsRecordType.Dialogue, r => r.References["lines"] = [Ref("hi-l")]),
        Rec("hi-l", FcsRecordType.DialogueLine, r => { r.Strings["text0"] = "Hello."; r.References["lines"] = [Ref("bye-l")]; }),
        Rec("bye-l", FcsRecordType.DialogueLine, r => { r.Ints["speaker"] = (int)Talker.Target; r.Strings["text0"] = "Bye."; }),
        Rec("boss-t", FcsRecordType.Character,
                r => { r.Name = "Boss"; r.Bools["is trader"] = true; r.References["dialogue"] = [Ref("deal-d")]; }),
        Rec("trade-a", FcsRecordType.DialogAction, r => r.Ints["action name"] = DialogueActions.Trade),
        Rec("deal-d", FcsRecordType.Dialogue, r => r.References["lines"] = [Ref("deal-l")]),
        Rec("deal-l", FcsRecordType.DialogueLine, r => { r.Strings["text0"] = "Supplies?"; r.References["lines"] = [Ref("show-l")]; }),
        Rec("show-l", FcsRecordType.DialogueLine, r =>
        {
            r.Ints["speaker"] = (int)Talker.Target;
            r.Strings["text0"] = "Show me.";
            r.References["effects"] = [Ref("trade-a")];
        }),
    ]);

    /// <summary>
    /// A square with two seats: seat 1 plays the player's faction (coop) or a clan of its own, and each seat has a character of its faction.
    /// </summary>
    sealed class Square : IDisposable
    {
        /// <summary>
        /// The data of the market.
        /// </summary>
        public PopulationData Data { get; } = SeatSessionTests.Data();

        /// <summary>
        /// The world.
        /// </summary>
        public SimWorld World { get; }

        /// <summary>
        /// The trade system.
        /// </summary>
        public TradeSystem Trade { get; }

        /// <summary>
        /// The dialogue system.
        /// </summary>
        public DialogueSystem Dialogue { get; }

        /// <summary>
        /// The seats (0: the host's, 1: the second player).
        /// </summary>
        public PlayerSeat Host => World.Players.Seats[0];

        /// <summary>
        /// The second player's seat.
        /// </summary>
        public PlayerSeat Guest => World.Players.Seats[1];

        /// <summary>
        /// The characters of the host's seat and of the guest's.
        /// </summary>
        public CharacterId HostHero { get; }

        /// <summary>
        /// The guest seat's character.
        /// </summary>
        public CharacterId GuestHero { get; }

        /// <summary>
        /// The square with a second seat: on a clan of its own (<paramref name="clan"/>) or on the player's faction.
        /// </summary>
        public Square(bool clan)
        {
            Trade = new TradeSystem(Data);
            Dialogue = new DialogueSystem(Data);
            var ground = new OpenGroundWalkability((_, _) => 150);
            ITickSystem[] systems = [new MovementSystem(new PathService(ground, true)), Trade, Dialogue];
            World = new SimWorld(new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false }, ground, systems);
            World.Player.Faction = Data.PlayerFaction;
            World.Player.Money = 1000;
            World.RunTicks(TickPhases.TradeCheck);

            var faction = clan ? World.Players.AddFaction(Data.Relations.AddClan("clan-t", "Clan")) : World.Players.Factions[0];
            World.Players.AddSeat(faction);
            faction.Money = 1000;
            HostHero = Spawn("host", new Vector2(0, 0), Data.PlayerFaction, true, "p");
            GuestHero = Spawn("guest", new Vector2(0, 5), faction.Index, true, "p");
            Assert.True(Bag(HostHero).Add(Data.Items.Create("cloth-t")!));
            Assert.True(Bag(GuestHero).Add(Data.Items.Create("cloth-t")!));
        }

        public void Dispose() => World.Dispose();

        /// <summary>
        /// A character of <paramref name="faction"/> at <paramref name="at"/>: a trader of its own squad, a talker or a player's.
        /// </summary>
        public CharacterId Spawn(string name, Vector2 at, int faction, bool player, string template, string record = "keeper-t")
        {
            var squad = new Squad
            {
                Id = World.Squads.NextId(),
                TemplateId = template,
                Faction = faction,
                Town = 0,
                HomeCentre = at,
                HomeRadius = 10,
            };
            World.Squads.Add(squad);
            var cold = new Combat.Combatant { Name = name }.MakeCold();
            cold.Faction = faction;
            cold.IsPlayer = player;
            cold.RecordId = player ? "" : record;
            cold.Inventory = new Inventory();
            cold.SquadId = squad.Id;
            var id = World.Characters.Spawn(new CharacterHot { Position = new Vector3(at.X, 150, at.Y), Health = 100, MaxSpeed = 60, WalkSpeed = 15,
                    Task = (byte)CharacterTask.Idle }, cold, 0);
            squad.Members.Add(id);
            squad.Leader = id;
            return id;
        }

        /// <summary>
        /// A shopkeeper of the traders' faction standing at <paramref name="at"/>.
        /// </summary>
        public CharacterId Trader(string name, Vector2 at, string record = "keeper-t") =>
            Spawn(name, at, Data.FactionIndex("f-t"), false, "shop-t", record);

        /// <summary>
        /// A talking villager of the traders' faction standing at <paramref name="at"/>.
        /// </summary>
        public CharacterId Talker(string name, Vector2 at) => Spawn(name, at, Data.FactionIndex("f-t"), false, "p", "talker-t");

        public Inventory Bag(CharacterId id) => World.Characters.Cold(id.Slot)!.Inventory!;

        public Squad SquadOf(CharacterId id) => World.Squads.Find(World.Characters.Cold(id.Slot)!.SquadId)!;

        /// <summary>
        /// Gives <paramref name="command"/> as <paramref name="seat"/>'s and runs <paramref name="ticks"/> ticks.
        /// </summary>
        public void Say(PlayerSeat seat, SimCommand command, int ticks = 2)
        {
            World.Commands.Enqueue(command with { Tick = World.Tick, Seat = seat.Id });
            World.RunTicks(ticks);
        }

        /// <summary>
        /// Whether the seat's trade window is open, and with whom it trades as customer.
        /// </summary>
        public CharacterId? Customer(PlayerSeat seat) => Trade.OpenStock(World, seat, out var buyer) is null ? null : buyer;

        /// <summary>
        /// The conversation window of the seat: its NPC and player character, or null when none is open.
        /// </summary>
        public (CharacterId Npc, CharacterId Player)? Window(PlayerSeat seat) =>
            Dialogue.ViewOf(World, seat.Id) is { } view ? (view.Npc, view.Player) : null;

        /// <summary>
        /// The seat's character sells its cloth to the trader it trades with.
        /// </summary>
        public void SellCloth(PlayerSeat seat, CharacterId hero)
        {
            var grid = Bag(hero);
            var item = grid.All().First(i => i.Record == "cloth-t");
            int index = grid.All().ToList().IndexOf(item);
            var token = new InventoryItemToken(index, item.Record, item.Section, item.X, item.Y, item.Quantity, item.Quality);
            Say(seat, new SellItem(token, 1) { Tick = 0 }, ticks: 1);
        }
    }

    /// <summary>
    /// Seat 1's trade with a trader that seat 0 trades with is refused until seat 0 closes; each seat's sale pays into its own faction's purse only.
    /// </summary>
    [Fact]
    public void A_trader_in_one_seats_trade_is_busy_for_the_other_and_each_seat_is_paid_into_its_own_purse()
    {
        using var s = new Square(clan: true);
        var trader = s.Trader("trader", new Vector2(10, 0));
        var hostMoney = s.World.Players.Factions[0];
        var guestMoney = s.World.Players.Factions[1];

        s.Say(s.Host, new OpenTrade(s.HostHero, trader) { Tick = 0 }, ticks: 5);
        s.Say(s.Guest, new OpenTrade(s.GuestHero, trader) { Tick = 0 }, ticks: 10);

        Assert.Equal(s.HostHero, s.Customer(s.Host));
        Assert.Null(s.Customer(s.Guest));

        s.SquadOf(trader).Money = 5000;
        s.SellCloth(s.Host, s.HostHero);

        Assert.True(hostMoney.Money > 1000);
        Assert.Equal(1000, guestMoney.Money);

        s.Say(s.Host, new CloseTrade() { Tick = 0 }, ticks: 1);
        s.Say(s.Guest, new OpenTrade(s.GuestHero, trader) { Tick = 0 }, ticks: 10);
        long hostAfterClose = hostMoney.Money;

        Assert.Null(s.Customer(s.Host));
        Assert.Equal(s.GuestHero, s.Customer(s.Guest));

        s.SellCloth(s.Guest, s.GuestHero);

        Assert.True(guestMoney.Money > 1000);
        Assert.Equal(hostAfterClose, hostMoney.Money);
    }

    /// <summary>
    /// Two seats trading with two different traders (here both on the player's faction, so a seat looked up from the faction would mix them up) each
    /// have their own window: neither sees the other's, and closing one leaves the other open.
    /// </summary>
    [Fact]
    public void Seats_with_different_traders_keep_their_own_trades_open()
    {
        using var s = new Square(clan: false);
        var first = s.Trader("first", new Vector2(10, 0));
        var second = s.Trader("second", new Vector2(10, 5));

        s.Say(s.Host, new OpenTrade(s.HostHero, first) { Tick = 0 }, ticks: 5);
        s.Say(s.Guest, new OpenTrade(s.GuestHero, second) { Tick = 0 }, ticks: 5);

        Assert.Equal(s.HostHero, s.Customer(s.Host));
        Assert.Equal(s.GuestHero, s.Customer(s.Guest));

        s.Say(s.Guest, new CloseTrade() { Tick = 0 }, ticks: 1);

        Assert.Equal(s.HostHero, s.Customer(s.Host));
        Assert.Null(s.Customer(s.Guest));

        s.Say(s.Guest, new OpenTrade(s.GuestHero, second) { Tick = 0 }, ticks: 5);
        s.Say(s.Host, new CloseTrade() { Tick = 0 }, ticks: 1);

        Assert.Null(s.Customer(s.Host));
        Assert.Equal(s.GuestHero, s.Customer(s.Guest));
    }

    /// <summary>
    /// A trade a conversation opens (the dialogue's Trade effect) is the trade of the seat whose window the conversation was in, though both seats play
    /// the player's faction.
    /// </summary>
    [Fact]
    public void A_trade_a_conversation_opens_belongs_to_the_seat_that_talked()
    {
        using var s = new Square(clan: false);
        var boss = s.Trader("boss", new Vector2(10, 0), "boss-t");

        s.Say(s.Guest, new TalkOrder(s.GuestHero, boss) { Tick = 0 });
        s.Say(s.Guest, new DialogueChoice(0) { Tick = 0 }, ticks: 4);

        Assert.Equal(s.GuestHero, s.Customer(s.Guest));
        Assert.Null(s.Customer(s.Host));
    }

    /// <summary>
    /// An NPC in one seat's conversation window is busy for the other seat, whose talker waits and opens its window once the first conversation ends.
    /// </summary>
    [Fact]
    public void An_npc_talking_to_one_seat_is_busy_for_the_other_until_the_conversation_ends()
    {
        using var s = new Square(clan: false);
        var npc = s.Talker("talker", new Vector2(10, 0));

        s.Say(s.Host, new TalkOrder(s.HostHero, npc) { Tick = 0 });
        s.Say(s.Guest, new TalkOrder(s.GuestHero, npc) { Tick = 0 }, ticks: 10);

        Assert.Equal((npc, s.HostHero), s.Window(s.Host));
        Assert.Null(s.Window(s.Guest));

        s.Say(s.Host, new DialogueChoice(0) { Tick = 0 }, ticks: 10);

        Assert.Null(s.Window(s.Host));
        Assert.Equal((npc, s.GuestHero), s.Window(s.Guest));
    }

    /// <summary>
    /// Two seats talking to two NPCs each have a window: a choice or an end from one seat acts on its own window only.
    /// </summary>
    [Fact]
    public void Seats_with_different_npcs_answer_and_close_only_their_own_windows()
    {
        using var s = new Square(clan: false);
        var first = s.Talker("first", new Vector2(10, 0));
        var second = s.Talker("second", new Vector2(10, 5));

        s.Say(s.Host, new TalkOrder(s.HostHero, first) { Tick = 0 });
        s.Say(s.Guest, new TalkOrder(s.GuestHero, second) { Tick = 0 });

        Assert.Equal((first, s.HostHero), s.Window(s.Host));
        Assert.Equal((second, s.GuestHero), s.Window(s.Guest));

        s.Say(s.Guest, new DialogueChoice(0) { Tick = 0 }, ticks: 3);

        Assert.Equal((first, s.HostHero), s.Window(s.Host));
        Assert.Null(s.Window(s.Guest));

        s.Say(s.Guest, new EndConversation() { Tick = 0 });

        Assert.Equal((first, s.HostHero), s.Window(s.Host));

        s.Say(s.Host, new EndConversation() { Tick = 0 });

        Assert.Null(s.Window(s.Host));
    }
}
