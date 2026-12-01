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
    /// A group's heading takes a line of the column's room: the Thievery column holds 10 ungrouped skills, but only 9 in one group. Catches a
    /// column overflowing the window because headings went uncounted.
    /// </summary>
    [Fact]
    public void A_group_heading_takes_a_line_of_the_columns_room()
    {
        var ungrouped = Enumerable.Range(0, 9).Select(i => Skill($"plain{i}", SkillColumn.Thievery)).ToList();
        var grouped = Enumerable.Range(0, 8).Select(i => Skill($"grouped{i}", SkillColumn.Thievery, "Beasts")).ToList();

        Assert.True(StatsWindow.HasModRoom(Skill("plain9", SkillColumn.Thievery), ungrouped));
        Assert.True(StatsWindow.HasModRoom(Skill("grouped8", SkillColumn.Thievery, "Beasts"), grouped));
        grouped.Add(Skill("grouped8", SkillColumn.Thievery, "Beasts"));
        Assert.False(StatsWindow.HasModRoom(Skill("grouped9", SkillColumn.Thievery, "Beasts"), grouped));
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
