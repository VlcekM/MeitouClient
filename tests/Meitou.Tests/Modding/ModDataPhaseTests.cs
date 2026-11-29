using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Modding;

namespace Meitou.Tests.Modding;

/// <summary>
/// The data phase's two passes (docs/modding.md "Data phase"): every mod's <see cref="IModDataPhase.EditData"/> in load order, then every mod's
/// <see cref="IModDataPhase.EditLateData"/>, which sees what mods later in the list added.
/// </summary>
public class ModDataPhaseTests
{
    /// <summary>
    /// A clip mod: links its animation file to every race loaded when it runs, in the first pass and, when <see cref="Late"/>, again in the
    /// late pass.
    /// </summary>
    sealed class ClipMod : IMod, IModDataPhase
    {
        /// <summary>
        /// Whether the late pass links the races again.
        /// </summary>
        public bool Late { get; init; }

        /// <summary>
        /// Whether the late pass throws.
        /// </summary>
        public bool ThrowLate { get; init; }

        /// <summary>
        /// The races linked, in the order both passes reached them.
        /// </summary>
        public List<string> Seen { get; } = [];

        /// <summary>
        /// Nothing to do: the test drives the data phase only.
        /// </summary>
        public void Initialize(ModContext context)
        {
        }

        /// <summary>
        /// Links the races loaded so far.
        /// </summary>
        public void EditData(ModDataContext context) => Link(context);

        /// <summary>
        /// Throws when <see cref="ThrowLate"/>, else links every race again when <see cref="Late"/>.
        /// </summary>
        public void EditLateData(ModDataContext context)
        {
            if (ThrowLate) throw new InvalidOperationException("late pass failed");
            if (Late) Link(context);
        }

        /// <summary>
        /// Points every loaded race's <c>animation files</c> at the mod's clip file.
        /// </summary>
        void Link(ModDataContext context)
        {
            foreach (var race in context.Data.OfType(FcsRecordType.Race))
            {
                Seen.Add(race.StringId);
                context.Edit(race.StringId).References["animation files"] = [new FcsReference("1-clips.mod", 0, 0, 0)];
            }
        }
    }

    /// <summary>
    /// A race mod: adds its race in the first pass only (it implements no late pass).
    /// </summary>
    sealed class RaceMod : IMod, IModDataPhase
    {
        /// <summary>
        /// Nothing to do: the test drives the data phase only.
        /// </summary>
        public void Initialize(ModContext context)
        {
        }

        /// <summary>
        /// Adds the race <c>Wolfkin</c>.
        /// </summary>
        public void EditData(ModDataContext context) => context.Add("1-races.mod", FcsRecordType.Race, "Wolfkin");
    }

    /// <summary>
    /// A loaded code mod named <paramref name="name"/> whose entry is <paramref name="entry"/>.
    /// </summary>
    static LoadedMod Mod(string name, IMod entry)
    {
        var info = new ModInfo(name, Path.Combine(Path.GetTempPath(), name, name + ".mod"), ModSource.Local);
        return new LoadedMod(info, new CodeModManifest(name.ToLowerInvariant(), 3, [name + ".dll"], "X.Y")) { Instance = entry };
    }

    /// <summary>
    /// Game data holding one race, <c>Greenlander</c>.
    /// </summary>
    static GameDatabase Data()
    {
        var db = new GameDatabase();
        db.Change(new FcsRecord { StringId = "17-gamedata.quack", RecordType = FcsRecordType.Race, Name = "Greenlander" }, "gamedata.base");
        return db;
    }

    /// <summary>
    /// The animation files <paramref name="race"/> references in <paramref name="db"/>.
    /// </summary>
    static string[] Clips(GameDatabase db, string race) =>
        [.. db.Find(race)!.GetReferences("animation files").Select(r => r.TargetStringId)];

    /// <summary>
    /// A clip mod above a race mod reaches the race mod's race only in its late pass: its first pass sees the game's races alone.
    /// </summary>
    [Fact]
    public void The_late_pass_reaches_records_a_mod_lower_in_the_list_added()
    {
        var clips = new ClipMod { Late = true };
        var db = Data();
        var host = ModHost.WithPrepared([Mod("Clips", clips), Mod("Races", new RaceMod())]);

        host.EditData(db, new HashSet<string> { "Clips", "Races" });

        Assert.Equal(["17-gamedata.quack", "17-gamedata.quack", "1-races.mod"], clips.Seen);
        Assert.Equal(["1-clips.mod"], Clips(db, "1-races.mod"));
        Assert.Equal(["1-clips.mod"], Clips(db, "17-gamedata.quack"));
        Assert.Empty(host.Notices);
    }

    /// <summary>
    /// A mod without a late pass behaves as before: the race a mod below it adds is not reached.
    /// </summary>
    [Fact]
    public void Without_a_late_pass_only_the_records_loaded_before_a_mod_are_reached()
    {
        var db = Data();
        var host = ModHost.WithPrepared([Mod("Clips", new ClipMod()), Mod("Races", new RaceMod())]);

        host.EditData(db, new HashSet<string> { "Clips", "Races" });

        Assert.Empty(Clips(db, "1-races.mod"));
        Assert.Equal(["1-clips.mod"], Clips(db, "17-gamedata.quack"));
    }

    /// <summary>
    /// A late pass that throws refuses its mod with a notice; its first pass's changes stay merged, and the other mods' are untouched.
    /// </summary>
    [Fact]
    public void A_late_pass_that_throws_refuses_its_mod_and_keeps_its_first_pass()
    {
        var db = Data();
        var host = ModHost.WithPrepared([Mod("Clips", new ClipMod { ThrowLate = true }), Mod("Races", new RaceMod())]);

        host.EditData(db, new HashSet<string> { "Clips", "Races" });

        Assert.Contains(host.Notices, n => n.Contains("Clips") && n.Contains("late pass failed"));
        Assert.Equal(["1-clips.mod"], Clips(db, "17-gamedata.quack"));
        Assert.NotNull(db.Find("1-races.mod"));
    }
}
