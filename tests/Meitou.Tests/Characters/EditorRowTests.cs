using Meitou.Data;
using Meitou.Data.Characters;

namespace Meitou.Tests.Characters;

/// <summary>
/// Serialises the tests that register character editor rows, which <see cref="ModLooks"/> keeps in statics.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class EditorRowsCollection
{
    /// <summary>
    /// The collection's name.
    /// </summary>
    public const string Name = "EditorRows";
}

/// <summary>
/// A code mod's row marked the character's own (<see cref="LookRowScope.Character"/>) keeps its value through a change of gender and back, RESET
/// and IMPORT, where a row of the look's goes back with the look (docs/modding.md "Character editor rows").
/// </summary>
[Collection(EditorRowsCollection.Name)]
public sealed class EditorRowTests : IDisposable
{
    /// <summary>
    /// The test mod's id.
    /// </summary>
    const string Mod = "rowtest";

    /// <summary>
    /// The voice row's choices.
    /// </summary>
    static readonly LookChoice[] Voices = [new("smooth", "Smooth"), new("raspy", "Raspy"), new("gruff", "Gruff")];

    /// <summary>
    /// Starts with no mod's rows registered.
    /// </summary>
    public EditorRowTests() => ModLooks.Clear();

    /// <summary>
    /// Leaves no mod's rows registered.
    /// </summary>
    public void Dispose() => ModLooks.Clear();

    [Fact]
    [Slow]
    public void A_characters_own_pick_stays_through_a_change_of_gender_and_back()
    {
        var draft = Draft();
        bool female = draft.Female;
        draft.Set(Voice(draft), 2);

        draft.SetFemale(!female, 1);
        Assert.Equal("gruff", ModLooks.Id(draft.Record, Mod, "voice"));
        draft.Set(Voice(draft), 1);
        draft.SetFemale(female, 2);

        Assert.Equal("raspy", ModLooks.Id(draft.Record, Mod, "voice"));
    }

    [Fact]
    [Slow]
    public void Reset_and_import_keep_the_characters_own_pick_and_put_the_looks_rows_back()
    {
        var draft = Draft();
        draft.Set(Voice(draft), 2);
        draft.Set(Warmth(draft), 9);

        draft.Reset();
        Assert.Equal("gruff", ModLooks.Id(draft.Record, Mod, "voice"));
        Assert.Equal(5, draft.Value(Warmth(draft)));

        draft.Set(Warmth(draft), 9);
        var other = AppearanceFile.Read(Path.Combine(InstallData.Install!.DataDirectory, "character", "bodies", "Beep.bod2")).Record;
        Assert.True(draft.Import(other));
        Assert.Equal("gruff", ModLooks.Id(draft.Record, Mod, "voice"));
        Assert.Equal(5, draft.Value(Warmth(draft)));
    }

    /// <summary>
    /// A draft of Ruka's look with the test mod's rows registered: the voice, the character's own, and warmth, the look's.
    /// </summary>
    static CharacterDraft Draft()
    {
        var install = InstallData.Install;
        Assert.SkipWhen(install is null || InstallData.BaseGame is null, "Kenshi install not found");
        ModLooks.AddRows(Mod, _ =>
        [
            LookRow.Pick(EditorTab.Face, "voice", "Voice", Voices) with { Scope = LookRowScope.Character },
            LookRow.Slider(EditorTab.Face, "warmth", "Warmth", 0, 10, 5),
        ]);
        var ruka = AppearanceFile.Read(Path.Combine(install.DataDirectory, "character", "bodies", "Ruka.bod2")).Record;
        return new CharacterDraft(InstallData.BaseGame!, install.Root, ruka, "Ruka");
    }

    /// <summary>
    /// The voice row's control as the draft shows it now.
    /// </summary>
    static EditorControl Voice(CharacterDraft draft) => draft.Controls(EditorTab.Face).Single(c => c.Row?.Key == "voice");

    /// <summary>
    /// The warmth row's control as the draft shows it now.
    /// </summary>
    static EditorControl Warmth(CharacterDraft draft) => draft.Controls(EditorTab.Face).Single(c => c.Row?.Key == "warmth");
}
