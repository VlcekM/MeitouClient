using System.Numerics;
using Meitou.Content;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Modding;

/// <summary>
/// Character admissions at two public mod registrations whose guards catch exceptions within a successful native tick.
/// </summary>
public class RegistrationAdmissionTests
{
    /// <summary>
    /// Live generations received in callback order.
    /// </summary>
    sealed class Observer : ICharacterLoadedObserver
    {
        /// <summary>
        /// The committed notices.
        /// </summary>
        internal List<CharacterId> Seen { get; } = [];

        /// <inheritdoc/>
        public void Loaded(SimWorld world, in CharacterLoaded notice) => Seen.Add(notice.Character);
    }

    /// <summary>
    /// Registers a mod through its initialization context and commits its handlers in host load order.
    /// </summary>
    static void Register(ModRegistry registry, PopulationData data, string id, Action<ModContext> initialize)
    {
        var mod = new LoadedMod(new ModInfo(id, $"mods/{id}/{id}.mod", ModSource.Local),
            new CodeModManifest(id, ModApi.Version, [$"{id}.dll"], $"{id}.Mod"));
        var context = new ModContext(mod, registry, data.Db, data, () => null);
        initialize(context);
        context.Open = false;
        registry.Commit(context.Id, context.Pending);
    }

    /// <summary>
    /// An observed serial world with the native system that consumes the command under test.
    /// </summary>
    static SimWorld World(ITickSystem system, Observer observer) =>
        new(new WorldSettings { Threads = 1, PublishSnapshots = false }, new OpenGroundWalkability(SyntheticTown.Ground), [system, observer]);

    /// <summary>
    /// Inserts directly into the table. Its setup belongs to the calling handler.
    /// </summary>
    static CharacterId Insert(SimWorld world) => world.Characters.Spawn(default, new CharacterCold { Name = "Raw" }, world.Tick);

    /// <summary>
    /// One line with the two mod effects in order, then a native payment to the target.
    /// </summary>
    static PopulationData DialogueData(int first, int second)
    {
        var root = SyntheticTown.Rec("test-root", FcsRecordType.Dialogue, "Test");
        root.References["lines"] = [SyntheticTown.Ref("test-line")];
        var line = SyntheticTown.Rec("test-line", FcsRecordType.DialogueLine, "Line");
        line.Strings["text0"] = "Hello.";
        line.References["effects"] = [SyntheticTown.Ref("first"), SyntheticTown.Ref("second"), SyntheticTown.Ref("pay", 10)];

        FcsRecord Effect(string id, int code)
        {
            var effect = SyntheticTown.Rec(id, FcsRecordType.DialogAction, id);
            effect.Ints["action name"] = code;
            return effect;
        }

        return PopulationData.Create(SyntheticTown.Database(extra:
            [root, line, Effect("first", first), Effect("second", second), Effect("pay", DialogueActions.GiveMoney)]), []);
    }

    /// <summary>
    /// A caught effect fault leaves its raw insertion resident. An independent native spawn, a later effect and the line's payment finish.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_registered_dialogue_effect_owns_its_raw_admissions(bool fault)
    {
        const int first = 4201, second = 4202;
        var data = DialogueData(first, second);
        using var population = new PopulationSystem(data);
        var registry = new ModRegistry();
        CharacterId raw = CharacterId.None, nested = CharacterId.None, later = CharacterId.None;
        List<int> effects = [];
        Register(registry, data, "dialogue.mod", context =>
        {
            context.AddDialogueEffect(first, act =>
            {
                effects.Add(act.Effect.Action);
                raw = Insert(act.World);
                nested = population.SpawnSandbox(act.World, "2-t", Vector2.Zero, player: false);
                if (fault) throw new InvalidOperationException("dialogue setup interrupted");
            });
            context.AddDialogueEffect(second, act =>
            {
                effects.Add(act.Effect.Action);
                later = Insert(act.World);
            });
        });

        var observer = new Observer();
        using var world = World(new DialogueSystem(data) { Extensions = registry.Simulation }, observer);
        var speaker = world.Characters.Spawn(default, new CharacterCold { Name = "Speaker" }, 0);
        var target = world.Characters.Spawn(default, new CharacterCold { Name = "Target", IsPlayer = true }, 0);
        world.TellReady(false);
        observer.Seen.Clear();
        world.Player.Money = 3;
        world.Commands.Enqueue(new DialogueEvent(speaker, target, 1, "test-root") { Tick = 0 });
        world.RunTick();
        world.ApplyPausedInterfaceCommands();

        Assert.Equal([first, second], effects);
        Assert.Equal(13, world.Player.Money);
        Assert.True(world.Characters.IsAlive(raw));
        Assert.True(world.Characters.IsAlive(nested));
        Assert.True(world.Characters.IsAlive(later));
        Assert.Equal<CharacterId>(fault ? [nested, later] : [raw, nested, later], observer.Seen);
    }

    /// <summary>
    /// Three mods share one click. Check completion separately from the return value, native quick-move fallback and the chain's removal guard.
    /// </summary>
    [Theory]
    [InlineData("decline")]
    [InlineData("handle")]
    [InlineData("remove")]
    [InlineData("fault")]
    public void Each_registered_item_use_owns_its_raw_admissions(string outcome)
    {
        var data = SyntheticTown.Data(SyntheticTown.Database());
        using var population = new PopulationSystem(data);
        var registry = new ModRegistry();
        List<string> calls = [];
        CharacterId first = CharacterId.None, raw = CharacterId.None, nested = CharacterId.None, last = CharacterId.None;
        Register(registry, data, "first.mod", context => context.AddItemUse("note", use =>
        {
            calls.Add("first");
            first = Insert(use.World);
            return false;
        }));
        Register(registry, data, "middle.mod", context => context.AddItemUse("note", use =>
        {
            calls.Add("middle");
            raw = Insert(use.World);
            nested = population.SpawnSandbox(use.World, "2-t", Vector2.Zero, player: false);
            if (outcome == "fault") throw new InvalidOperationException("item setup interrupted");
            if (outcome == "remove") use.Inventory.Remove(use.Item);
            return outcome == "handle";
        }));
        Register(registry, data, "last.mod", context => context.AddItemUse("note", use =>
        {
            calls.Add("last");
            last = Insert(use.World);
            return false;
        }));

        var observer = new Observer();
        using var world = World(new PlayerSystem { Extensions = registry.Simulation }, observer);
        var root = new Inventory(2, 2);
        var bag = new Inventory(2, 2);
        var note = new ItemInstance { Record = "note" };
        root.Items.Add(note);
        root.Items.Add(new ItemInstance { Record = "bag", Section = "backpack_attach", Contents = bag });
        var user = world.Characters.Spawn(default, new CharacterCold { Name = "Reader", Inventory = root, IsPlayer = true }, 0);
        world.TellReady(false);
        observer.Seen.Clear();
        var token = new InventoryItemToken(0, note.Record, note.Section, note.X, note.Y, note.Quantity, note.Quality);
        world.Commands.Enqueue(new QuickMoveItem(user, token, false, true) { Tick = 0 });
        world.RunTick();
        world.ApplyPausedInterfaceCommands();

        Assert.Equal<string>(outcome == "decline" ? ["first", "middle", "last"] : ["first", "middle"], calls);
        Assert.Equal(outcome is "handle" or "fault", root.Items.Contains(note));
        Assert.Equal(outcome == "decline", bag.Items.Contains(note));
        Assert.True(world.Characters.IsAlive(raw));

        List<CharacterId> expected = [first];
        if (outcome != "fault") expected.Add(raw);
        expected.Add(nested);
        if (outcome == "decline") expected.Add(last);
        Assert.Equal(expected, observer.Seen);
    }
}
