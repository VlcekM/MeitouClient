using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Towns;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Modding;

/// <summary>
/// The engine hooks for code mods (docs/modding.md "World hooks", "Driving NPCs", "Platoon notices", "Off-screen fight rules", "Roads",
/// "Item use") on synthetic worlds.
/// </summary>
public class ModHookTests
{
    #region World hooks

    /// <summary>
    /// The synthetic town's faction (<c>20-t</c>, Testfolk).
    /// </summary>
    const string Faction = "20-t";

    /// <summary>
    /// A world of the roaming synthetic towns with population and movement (and <paramref name="more"/> systems after them), the camera on the
    /// first town.
    /// </summary>
    static (SimWorld World, PopulationSystem Population) Start(IReadOnlyList<FcsRecord>? extra = null, bool keepRoamers = true,
        IReadOnlyList<ITickSystem>? more = null)
    {
        var db = SyntheticTown.Database(roaming: true, extra: extra);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var settings = new PopulationSettings
        {
            CheckEveryTicks = 15, UnloadGraceSeconds = 600, RoamUnloadGraceSeconds = 5, KeepRoamers = keepRoamers, RoamingShare = 0.7f,
        };
        var population = new PopulationSystem(SyntheticTown.Data(db), settings);
        var world = new SimWorld(new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false }, walk,
            [population, new MovementSystem(new PathService(walk, true)), .. more ?? []]);
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
        return (world, population);
    }

    /// <summary>
    /// A spawned platoon that never loads is kept off screen with the keep switch off, and a save writes it, with its mod marks and no one else's;
    /// loaded again it is the same roaming platoon with its tag, though its template is a bar squad's (which a save's platoon would be pinned by).
    /// Catches the save dropping a spawn that never loaded, the orphan timer despawning
    /// it, or the tag lost (a mod could not find its squad after a load, when platoon ids are given anew).
    /// </summary>
    [Fact]
    public void A_spawned_platoon_that_never_loads_is_kept_and_reloads_with_its_tag()
    {
        var (w, population) = Start(keepRoamers: false);
        using var world = w;
        int faction = population.Data.FactionIndex(Faction);
        int id = population.SpawnPlatoon(w, faction, "10-t", 0, new Vector2(20000, 20000), 100, 200, money: 750);   // a bar squad's template
        var p = w.Platoons.Find(id)!;
        p.ModTag = "crew|7";
        w.RunTicks(2400);   // past the 60 s orphan limit that drops a stand-in nobody keeps

        Assert.Same(p, w.Platoons.Find(id));
        Assert.Equal(PlatoonState.Unloaded, p.State);

        var game = SaveCapture.Capture(w, population.Data, new SaveClock(1, 13, 0));
        var record = game.Platoons.Single(x => x.Record.Strings.GetValueOrDefault(ModPlatoonSave.TagKey) == "crew|7").Record;

        Assert.True(record.Bools[ModPlatoonSave.SpawnKey]);
        Assert.All(game.Platoons.Where(x => x.Record != record), x => Assert.False(x.Record.Bools.ContainsKey(ModPlatoonSave.SpawnKey)));

        var (w2, population2) = Start();
        using var back = w2;
        SaveLoader.Load(w2, game, population2.Data, new SaveLoadOptions { ApplyRelations = false });
        var again = Assert.Single(w2.Platoons.All, x => x.ModTag == "crew|7");

        var reloaded = (again.ModSpawned, again.TemplateId, again.Faction, again.Size, again.Money, again.Pinned);
        Assert.Equal((true, "10-t", faction, p.Size, 750L, false), reloaded);
        Assert.Equal(p.Key, again.Key);   // planned again as the same squad
        Assert.InRange(Vector2.Distance(p.Position, again.Position), 0, 1);
    }

    #endregion

    #region Platoons and roads

    /// <summary>
    /// The raiders' faction of <see cref="Hostile"/>, at war with Testfolk.
    /// </summary>
    const string Raiders = "95-t";

    /// <summary>
    /// A faction at war with Testfolk (the lower default relation of two factions is theirs).
    /// </summary>
    static FcsRecord[] Hostile()
    {
        var raiders = SyntheticTown.Rec(Raiders, FcsRecordType.Faction, "Raiders");
        raiders.Ints["default relation"] = -100;
        return [raiders];
    }

    /// <summary>
    /// A rule that removes a platoon it is asked about is disabled and that fight does not happen; a mod's despawn waits while the fights are
    /// settled. Catches a fight settled on a platoon no longer in the world (its members reported dead, its characters released twice), or a
    /// misbehaving rule asked again.
    /// </summary>
    [Fact]
    public void An_offscreen_fight_rule_that_removes_a_platoon_is_disabled_and_its_fight_skipped()
    {
        var at = new Vector2(20000, 20000);
        var log = new PlatoonLog();
        SimWorld? world = null;
        PopulationSystem? population = null;
        bool refused = false;
        int removed = -1;
        var remover = new FightJudge((_, second) =>
        {
            refused = !population!.DespawnPlatoon(world!, second.Id);
            removed = second.Id;
            world!.Platoons.Remove(second.Id);
            return OffscreenFightVerdict.FirstWins;
        });
        var deaths = new DeathCount();
        (world, population) = Start(Hostile(), more: [remover, log, deaths]);
        using var w = world;
        int folk = population.Data.FactionIndex(Faction), raiders = population.Data.FactionIndex(Raiders);
        int a = Camp(world, population, folk, at);
        int b = Camp(world, population, raiders, at);
        world.RunTicks(600);
        int kept = removed == a ? b : a;
        var gone = Assert.Single(log.Heard, n => n.Kind == PlatoonEvent.Removed);

        Assert.True(refused);
        Assert.Equal(1, remover.Asked);
        Assert.Equal((removed, PlatoonGone.Other), (gone.Platoon.Id, gone.Gone));
        Assert.Equal(0, deaths.Count);
        Assert.NotNull(world.Platoons.Find(kept));
    }

    /// <summary>
    /// A mod's platoon of <paramref name="faction"/> spawned within 50 of <paramref name="at"/> and held there (a held stand-in still fights).
    /// </summary>
    static int Camp(SimWorld world, PopulationSystem population, int faction, Vector2 at)
    {
        int id = population.SpawnPlatoon(world, faction, "12-t", 0, at, 0, 50);
        Assert.True(PopulationSystem.HoldPlatoon(world, id, true));
        return id;
    }

    /// <summary>
    /// Records every platoon notice.
    /// </summary>
    sealed class PlatoonLog : IPlatoonObserver
    {
        /// <summary>
        /// The notices heard, in order.
        /// </summary>
        public List<PlatoonNotice> Heard { get; } = [];

        /// <inheritdoc/>
        public void PlatoonChanged(SimWorld world, in PlatoonNotice notice) => Heard.Add(notice);
    }

    /// <summary>
    /// Counts the deaths reported to death observers.
    /// </summary>
    sealed class DeathCount : ICharacterDeathObserver
    {
        /// <summary>
        /// How many deaths were reported.
        /// </summary>
        public int Count { get; private set; }

        /// <inheritdoc/>
        public void Died(SimWorld world, in CharacterDeath death) => Count++;
    }

    /// <summary>
    /// An off-screen fight rule answering with <paramref name="judge"/>, counting how often it is asked.
    /// </summary>
    sealed class FightJudge(Func<Platoon, Platoon, OffscreenFightVerdict> judge) : IOffscreenFightRule
    {
        /// <summary>
        /// How often it was asked.
        /// </summary>
        public int Asked { get; private set; }

        /// <inheritdoc/>
        public OffscreenFightVerdict Judge(SimWorld world, Platoon first, Platoon second)
        {
            Asked++;
            return judge(first, second);
        }
    }

    #endregion

    #region Item use

    /// <summary>
    /// A mod tag survives a save's inventory round trip as <c>meitou mod tag</c>, and an untagged item writes no such key (vanilla items stay as
    /// they were). Catches a tag lost on save or a key written for every item.
    /// </summary>
    [Fact]
    public void A_mod_tag_round_trips_through_a_save_and_an_untagged_item_writes_no_key()
    {
        var file = new SaveFile();
        var state = new FcsRecord { Type = (int)FcsRecordType.InventoryState, StringId = "1-test-INGAME" };
        file.Records.Add(state);
        var tagged = new SaveItem { BaseId = "note", ModTag = "rival|7" };
        var plain = new SaveItem { BaseId = "food" };

        SaveInventory.Replace(file, state, [tagged, plain], n => $"{n}-test-INGAME");
        var back = SaveInventory.Read(SaveFile.Read(file.ToBytes()), SaveFile.Read(file.ToBytes()).Records[0]);
        var plainRecord = file.Records.Single(r => r.Strings.GetValueOrDefault("base data sid") == "food");

        Assert.Equal(["rival|7", ""], back.Select(i => i.ModTag));
        Assert.False(plainRecord.Strings.ContainsKey(SaveItem.ModTagKey));
    }

    /// <summary>
    /// A fitted prosthetic is saved with its item's mod tags. Catches <c>SavedLimbs</c> writing the limb without them (a mod's mark on a worn limb
    /// was gone after a load).
    /// </summary>
    [Fact]
    public void A_fitted_prosthetic_keeps_its_mod_tags_in_a_save()
    {
        var arm = new BodyPartTemplate { StringId = "arm", Type = BodyPartType.Arm, CollapsePart = 4 };
        var medical = new MedicalState([new HealthPart(arm, 10, 100)]);
        var item = new ItemInstance { Record = "limb-test", Type = FcsRecordType.LimbReplacement };
        item.SetTag("mod.a", "chip");
        var part = medical.LimbPart(0)!;
        (part.Limb, part.Replacement, part.ReplacementItem) = (LimbState.Replaced, new LimbReplacement { StringId = "limb-test" }, item);
        var file = new SaveFile();
        var state = new FcsRecord { Type = (int)FcsRecordType.MedicalState, StringId = "1-test-INGAME" };
        file.Records.Add(state);

        SavedLimbs.Write(medical, file, state);

        var back = SaveFile.Read(file.ToBytes());
        Assert.Equal(item.Tags, SaveLimbs.Read(back, back.Records[0])[0]!.ModTag);
    }

    #endregion
}
