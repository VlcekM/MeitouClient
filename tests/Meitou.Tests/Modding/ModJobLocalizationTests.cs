using System.Numerics;
using Meitou.Content;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Host;
using Meitou.Game.Ui;
using Meitou.Localisation;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace Meitou.Tests.Modding;

/// <summary>
/// Custom job names in the Jobs HUD (<see cref="ModContext.AddJobType"/>, <see cref="OrdersPanel"/>): owning mod translation lookup,
/// fallback through global <see cref="Loc.Tr(string)"/> to English, vanilla precedence, and failed/conflicting registration cleanup.
/// </summary>
public class ModJobLocalizationTests
{
    static ModContext Context(ModRegistry registry, string id) =>
        new(new LoadedMod(new ModInfo(id, $"mods/{id}/{id}.mod", ModSource.Local),
                new CodeModManifest(id, ModApi.Version, [$"{id}.dll"], $"{id}.Mod")),
            registry, null!, null!, () => null);

    static string[] ShownJobRows(ModRegistry registry, params TaskType[] jobs)
    {
        using var session = new WorldSession(Vector3.Zero, (-10, -10, 10, 10), (_, _) => 0,
            systems: [new PlayerSystem { Extensions = registry.Simulation }]);
        var id = session.World.Characters.Spawn(new() { Position = Vector3.Zero }, new() { Name = "Beep", IsPlayer = true }, 0);
        var cold = session.World.Characters.Cold(id.Slot)!;
        foreach (var type in jobs) cold.Jobs.Add(new PermaJob(type, null, default));
        session.World.RunTick();

        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position);
        if (registry.JobTypeTexts.Count > 0) ui.OrdersPanel.JobTypeTexts = registry.JobTypeTexts;

        var bindings = new UiBindings();
        ui.OrdersPanel.BindJobs(bindings, session.CurrentSnapshot.Characters[0]);
        return bindings.Lists["JobsPanel"].Select(item => item.Caption).ToArray();
    }

    [Fact]
    public void Two_mods_with_the_same_job_name_each_resolve_through_their_own_translations()
    {
        var registry = new ModRegistry();
        var jobA = (TaskType)4101;
        var jobB = (TaskType)4102;

        var modA = Context(registry, "mod.a");
        Assert.True(modA.AddTranslations(modA.Language, [new KeyValuePair<string, string>("Stand Here", "Position A")]));
        modA.AddJobType(jobA, "Stand Here");
        registry.Commit(modA.Id, modA.Pending);

        // Register AddJobType before AddTranslations to verify the shared Texts reference resolves regardless of call order.
        var modB = Context(registry, "mod.b");
        modB.AddJobType(jobB, "Stand Here");
        Assert.True(modB.AddTranslations(modB.Language, [new KeyValuePair<string, string>("Stand Here", "Position B")]));
        registry.Commit(modB.Id, modB.Pending);

        Assert.Equal(["1: Position A", "2: Position B"], ShownJobRows(registry, jobA, jobB));
    }

    [Fact]
    public void Missing_mod_translation_falls_back_through_global_translation_to_english_and_preserves_vanilla_jobs()
    {
        var previous = Loc.Language;
        var messagesDir = Directory.CreateTempSubdirectory("meitou-job-loc-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(messagesDir, "main.po"),
                "msgid \"Synthetic Global Mod Job\"\nmsgstr \"Global Mod Job\"\n");
            Loc.Use(new GameLanguage(GameLanguage.DefaultCode, false, null, messagesDir, null, null));

            var registry = new ModRegistry();
            var ownedJob = (TaskType)4103;
            var globalFallbackJob = (TaskType)4104;
            var englishFallbackJob = (TaskType)4105;

            var mod = Context(registry, "mod.fallback");
            Assert.True(mod.AddTranslations(mod.Language, [
                new KeyValuePair<string, string>("Owned Mod Job", "Owned Localized"),
                new KeyValuePair<string, string>("Medic", "Wrong Mod Medic"),
            ]));
            mod.AddJobType(ownedJob, "Owned Mod Job");
            mod.AddJobType(globalFallbackJob, "Synthetic Global Mod Job");
            mod.AddJobType(englishFallbackJob, "Untranslated Mod Job");
            registry.Commit(mod.Id, mod.Pending);

            Assert.Equal(
                ["1: Owned Localized", "2: Global Mod Job", "3: Untranslated Mod Job", "4: Medic"],
                ShownJobRows(registry, ownedJob, globalFallbackJob, englishFallbackJob, TaskType.JobMedic));
        }
        finally
        {
            Loc.Use(previous);
            Directory.Delete(messagesDir, recursive: true);
        }
    }

    [Fact]
    public void Failed_or_conflicting_job_registration_leaves_no_stale_translation_mapping()
    {
        var registry = new ModRegistry();
        var job = (TaskType)4106;

        // Simulate a mod whose Initialize throws before ModRegistry.Commit runs.
        var broken = Context(registry, "mod.broken");
        Assert.True(broken.AddTranslations(broken.Language, [new KeyValuePair<string, string>("Stand Here", "Stale Translation")]));
        broken.AddJobType(job, "Stand Here");
        broken.Open = false;

        Assert.False(registry.Simulation.JobTypes.ContainsKey(job));
        Assert.False(registry.JobTypeTexts.ContainsKey(job));

        // A later mod can claim the same task id cleanly without inheriting stale translations.
        var clean = Context(registry, "mod.clean");
        clean.AddJobType(job, "Stand Here");
        registry.Commit(clean.Id, clean.Pending);

        Assert.Equal(["1: Stand Here"], ShownJobRows(registry, job));

        // A conflicting registration throws and leaves the existing owner's translation mapping untouched.
        var conflict = Context(registry, "mod.conflict");
        Assert.True(conflict.AddTranslations(conflict.Language, [new KeyValuePair<string, string>("Stand Here", "Conflict Translation")]));
        Assert.Throws<InvalidOperationException>(() => conflict.AddJobType(job, "Stand Here"));

        Assert.Same(clean.Texts, registry.JobTypeTexts[job]);
        Assert.Equal(["1: Stand Here"], ShownJobRows(registry, job));
    }
}
