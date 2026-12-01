using Meitou.Game.Ui;
using Meitou.Simulation.Bodies;

namespace Meitou.Tests.Bodies;

/// <summary>
/// Code mods' skill groups on the stats window (docs/modding.md "Skills"): a group gets its own heading in its column, shared across mods.
/// </summary>
public sealed class ModSkillGroupTests
{
    /// <summary>
    /// A skill of <paramref name="column"/> in <paramref name="group"/>.
    /// </summary>
    static ModSkill Skill(string id, SkillColumn column, string group = "") => new(id, id, column) { Group = group };

    /// <summary>
    /// Ungrouped skills stay under the column's last heading and come first; each group follows under one heading, in the order its first skill
    /// came, gathering its skills from anywhere in the load order and in any case; other columns' skills are left out. Catches a mod's skills
    /// scattered between another mod's, or a second heading for the same group.
    /// </summary>
    [Fact]
    public void Listed_puts_ungrouped_first_then_each_group_under_one_heading()
    {
        ModSkill[] skills =
        [
            Skill("beast.fetch", SkillColumn.Thievery, "Beasts"),
            Skill("dual", SkillColumn.Weapons),
            Skill("climb", SkillColumn.Thievery),
            Skill("herb", SkillColumn.Thievery, "Herbs"),
            Skill("beast.hunt", SkillColumn.Thievery, "beasts"),
        ];

        var listed = ModSkills.Listed(skills, SkillColumn.Thievery);

        Assert.Equal([(2, null), (0, "Beasts"), (4, null), (3, "Herbs")], listed);
        Assert.Equal(6, ModSkills.Lines(skills, SkillColumn.Thievery));
        Assert.Equal([(1, (string?)null)], ModSkills.Listed(skills, SkillColumn.Weapons));
    }

    /// <summary>
    /// A column's rows keep 20 px up to 14 lines, then share the 296 px panel down to 18 lines' height, and past 18 the panel shows 18 and the rest
    /// scroll: 25 lines show 18 and hide 7. Catches a crowded column squeezing its rows unreadably small, or hiding lines with nothing to scroll.
    /// </summary>
    [Fact]
    public void A_column_past_18_lines_keeps_its_row_height_and_scrolls_the_rest()
    {
        Assert.Equal(20, ColumnScroll.RowHeight(14, 296, 1));
        Assert.Equal(296f / 16, ColumnScroll.RowHeight(16, 296, 1));

        float crowded = ColumnScroll.RowHeight(25, 296, 1);

        Assert.Equal(296f / 18, crowded);
        Assert.Equal(18, ColumnScroll.Shown(296, crowded));
        Assert.Equal(16, ColumnScroll.Shown(296, ColumnScroll.RowHeight(16, 296, 1)));
    }

    /// <summary>
    /// A group name over 32 characters is refused, as a long label is.
    /// </summary>
    [Fact]
    public void A_group_over_32_characters_is_refused()
    {
        Assert.NotNull(ModSkills.Refusal(Skill("long", SkillColumn.Sciences, new string('a', 33)), []));
        Assert.Null(ModSkills.Refusal(Skill("short", SkillColumn.Sciences, new string('a', 32)), []));
    }
}
