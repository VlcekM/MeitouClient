using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Tests.Simulation;

namespace Meitou.Tests.Gameplay;

/// <summary>
/// The character editor's HAIR tab (docs/characters.md "Character editor"): what its lists offer, when its rows and its button are there, and what
/// RESET leaves alone.
/// </summary>
public class CharacterDraftHairTests
{
    /// <summary>
    /// The test races: many hairs and beards, one hair and no beard, and nothing to wear.
    /// </summary>
    const string Haired = "60-h", OneHair = "61-h", Hairless = "62-h";

    /// <summary>
    /// The hair and beard records: <see cref="Unlisted"/> is a hair that is not <c>playable</c>.
    /// </summary>
    const string Bald = "70-h", Long = "71-h", Unlisted = "72-h", Beard = "73-h", OtherBeard = "74-h";

    /// <summary>
    /// The look's keys the pickers write.
    /// </summary>
    const string HairKey = "hair style", BeardKey = "beard";

    /// <summary>
    /// A draft of a man of <paramref name="race"/> wearing <paramref name="hair"/> and <paramref name="beard"/> ("" for none).
    /// </summary>
    static CharacterDraft Draft(string race, string hair, string beard = "")
    {
        var db = SyntheticTown.Database(extra:
        [
            Race(Haired, Bald, Long, Unlisted, Beard, OtherBeard), Race(OneHair, Bald), Race(Hairless),
            Attachment(Bald, AttachSlot.Hair), Attachment(Long, AttachSlot.Hair), Attachment(Unlisted, AttachSlot.Hair, playable: false),
            Attachment(Beard, AttachSlot.Beard), Attachment(OtherBeard, AttachSlot.Beard),
        ]);
        var look = new FcsRecord { StringId = "look" };
        look.References["race"] = [SyntheticTown.Ref(race)];
        look.Strings[HairKey] = hair;
        look.Strings[BeardKey] = beard;

        return new CharacterDraft(db, "", look, "Tester");
    }

    /// <summary>
    /// A race whose <c>hairs</c> are <paramref name="hairs"/>.
    /// </summary>
    static FcsRecord Race(string id, params string[] hairs)
    {
        var race = SyntheticTown.Rec(id, FcsRecordType.Race, id);
        race.References["hairs"] = [.. hairs.Select(h => SyntheticTown.Ref(h))];

        return race;
    }

    /// <summary>
    /// A hair or beard, in the editor's lists when <paramref name="playable"/>.
    /// </summary>
    static FcsRecord Attachment(string id, AttachSlot slot, bool playable = true)
    {
        var attachment = SyntheticTown.Rec(id, FcsRecordType.Attachment, id);
        attachment.Ints["attach slot"] = (int)slot;
        attachment.Bools["playable"] = playable;

        return attachment;
    }

    /// <summary>
    /// The ids a list offers, "" for the choice of nothing.
    /// </summary>
    static string[] Offered(CharacterDraft draft, EditorControlKind kind) => [.. draft.Options(kind).Select(o => o?.StringId ?? "")];

    /// <summary>
    /// The lists hold the race's <c>playable</c> records and no choice of nothing.
    /// </summary>
    [Fact]
    public void Lists_offer_only_the_playable_choices()
    {
        var draft = Draft(Haired, Long, Beard);

        Assert.Equal([Bald, Long], Offered(draft, EditorControlKind.HairStyle));
        Assert.Equal([Beard, OtherBeard], Offered(draft, EditorControlKind.Beard));
    }

    /// <summary>
    /// What a character already wears is in the list, last, though no one could pick it: a hair that is not <c>playable</c>, or nothing. It is gone
    /// from the list once something else is worn.
    /// </summary>
    [Theory]
    [InlineData(Unlisted)]
    [InlineData("")]
    public void The_worn_choice_is_listed_last_until_another_is_picked(string worn)
    {
        var draft = Draft(Haired, worn);

        Assert.Equal([Bald, Long, worn], Offered(draft, EditorControlKind.HairStyle));
        Assert.Equal(2, draft.OptionIndex(EditorControlKind.HairStyle));

        draft.SetOption(EditorControlKind.HairStyle, 1);

        Assert.Equal(Long, draft.Record.Strings[HairKey]);
        Assert.Equal([Bald, Long], Offered(draft, EditorControlKind.HairStyle));
    }

    /// <summary>
    /// A race with one hair and no beard has the hair row, which cannot be changed, no beard row, and the color rows.
    /// </summary>
    [Fact]
    public void A_race_with_one_hair_has_a_disabled_row_and_no_beard_row()
    {
        var rows = Draft(OneHair, Bald).Controls(EditorTab.Hair);

        Assert.Equal([EditorControlKind.HairStyle, EditorControlKind.HairHue, EditorControlKind.HairSaturation, EditorControlKind.HairBrightness],
            rows.Select(r => r.Kind));
        Assert.False(rows[0].Enabled);
        Assert.True(Draft(Haired, Bald).Controls(EditorTab.Hair)[0].Enabled);
    }

    /// <summary>
    /// A race with no hair has no HAIR tab: the editor shows BODY in its place, and leaves the other tabs as they are.
    /// </summary>
    [Fact]
    public void A_race_without_hair_has_no_hair_tab()
    {
        var draft = Draft(Hairless, "");

        Assert.Empty(draft.Controls(EditorTab.Hair));
        Assert.False(draft.HasTab(EditorTab.Hair));
        Assert.Equal(EditorTab.Body, draft.ShownTab(EditorTab.Hair));
        Assert.Equal(EditorTab.Face, draft.ShownTab(EditorTab.Face));
        Assert.Equal(EditorTab.Hair, Draft(Haired, Bald).ShownTab(EditorTab.Hair));
    }

    /// <summary>
    /// RESET puts the sliders back and keeps the hair, the beard and the hair's color.
    /// </summary>
    [Fact]
    public void Reset_keeps_the_hair()
    {
        string[] colors = ["Hair Colour", "Hair Saturation", "Hair Brightness"];
        var draft = Draft(Haired, Long, Beard);
        foreach (string color in colors) draft.Record.Floats[color] = 42;
        draft.Record.Floats["Posture"] = 77;

        draft.Reset();

        Assert.Equal(Long, draft.Record.Strings[HairKey]);
        Assert.Equal(Beard, draft.Record.Strings[BeardKey]);
        Assert.All(colors, color => Assert.Equal(42, draft.Record.Floats[color]));
        Assert.NotEqual(77, draft.Record.Floats["Posture"]);
    }
}
