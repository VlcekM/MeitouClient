using Meitou.Game.Ui;

namespace Meitou.Tests.Ui;

/// <summary>
/// Values several mods put beside a game status (docs/modding.md "Character panel status"): they share the status's row in registration order,
/// one without room and each one's tooltip go under the status's tooltip, the old value-only hook keeps working and a source that throws is dropped.
/// </summary>
public sealed class StatusValueTests
{
    sealed class Ext(string id, Action<UiRegistration> register) : IUiExtension
    {
        public string Id => id;

        public void Register(UiRegistration registration) => register(registration);
    }

    /// <summary>
    /// A host with one extension per source, in order, and the diagnostics it reports.
    /// </summary>
    static (UiHost Host, List<UiDiagnostic> Reports) Host(params Action<UiRegistration>[] sources)
    {
        var host = new UiHost();
        var reports = new List<UiDiagnostic>();
        host.Diagnostic += reports.Add;
        for (int i = 0; i < sources.Length; i++) host.Register(new Ext("mod" + i, sources[i]));

        return (host, reports);
    }

    /// <summary>
    /// The values the host's extensions give (their sources read no context).
    /// </summary>
    static IReadOnlyList<UiCharacterStatus> Values(UiHost host) => host.CharacterStatusValues(null!);

    [Fact]
    public void Two_mods_values_share_the_row_in_registration_order()
    {
        var (host, _) = Host(r => r.AddCharacterStatusValue(_ => "VOL 35"), r => r.AddCharacterStatus(_ => UiCharacterStatus.Beside("FEAR 12")));

        Assert.Equal("VOL 35  FEAR 12", host.CharacterStatusValue(null!));
        Assert.Empty(CharacterPanelHooks.ValueRows(Values(host)));
    }

    [Fact]
    public void A_value_without_room_on_the_row_is_named_in_the_tooltip()
    {
        var (host, reports) = Host(r => r.AddCharacterStatusValue(_ => "VOL 35"), r => r.AddCharacterStatusValue(_ => "FEAR 12"),
            r => r.AddCharacterStatusValue(_ => "LOYALTY 40 OF 100"));

        Assert.Equal("VOL 35  FEAR 12", host.CharacterStatusValue(null!));
        Assert.Equal([(TooltipRuntime.TitleTag + "LOYALTY 40 OF 100", "")], CharacterPanelHooks.ValueRows(Values(host)));
        Assert.Empty(reports);
    }

    [Fact]
    public void A_value_longer_than_the_shared_room_keeps_the_row_alone()
    {
        string wide = new('x', CharacterPanelHooks.SharedStatusText + 5);
        var (host, _) = Host(r => r.AddCharacterStatusValue(_ => wide), r => r.AddCharacterStatusValue(_ => "VOL 35"));

        Assert.Equal(wide, host.CharacterStatusValue(null!));
        Assert.Equal([(TooltipRuntime.TitleTag + "VOL 35", "")], CharacterPanelHooks.ValueRows(Values(host)));
    }

    [Fact]
    public void A_values_tooltip_goes_under_the_status_with_its_rows_and_colours()
    {
        var (host, _) = Host(r => r.AddCharacterStatus(_ => UiCharacterStatus.Beside("VOL 35", "How close it is.\nWork\t#59231a+1\r\n#a8b774Talk\t-10")));

        Assert.Equal("VOL 35", host.CharacterStatusValue(null!));
        Assert.Equal(
        [
            (TooltipRuntime.TitleTag + "VOL 35", ""),
            (TooltipRuntime.MainTag + "How close it is.", ""),
            (TooltipRuntime.MainTag + "Work", "#59231a+1"),
            ("#a8b774Talk", TooltipRuntime.MainTag + "-10"),
        ], CharacterPanelHooks.ValueRows(Values(host)));
    }

    [Fact]
    public void One_value_without_a_tooltip_looks_as_before()
    {
        var (host, _) = Host(r => r.AddCharacterStatusValue(_ => "VOL 35\nline"), r => r.AddCharacterStatusValue(_ => " "),
            r => r.AddCharacterStatusValue(_ => null));

        Assert.Equal("VOL 35 line", host.CharacterStatusValue(null!));
        Assert.Empty(CharacterPanelHooks.ValueRows(Values(host)));
    }

    [Fact]
    public void A_labelled_status_is_no_value_and_the_first_one_still_wins()
    {
        var (host, reports) = Host(r => r.AddCharacterStatus(_ => new UiCharacterStatus("Citizen")), r => r.AddCharacterStatus(_ => new UiCharacterStatus("Guest")),
            r => r.AddCharacterStatusValue(_ => "VOL 35"));

        Assert.Equal("VOL 35", host.CharacterStatusValue(null!));
        Assert.Equal("Citizen", host.CharacterStatus(null!)!.Label);
        Assert.Single(reports);
    }

    [Fact]
    public void A_source_that_throws_is_dropped_and_reported_once_and_the_others_keep_their_values()
    {
        var (host, reports) = Host(r => r.AddCharacterStatusValue(_ => throw new InvalidOperationException("broken")),
            r => r.AddCharacterStatusValue(_ => "VOL 35"));

        Assert.Equal("VOL 35", host.CharacterStatusValue(null!));
        Assert.Equal("VOL 35", host.CharacterStatusValue(null!));
        Assert.Equal("mod0", Assert.Single(reports).Extension);
    }

    [Fact]
    public void Past_the_limit_the_extra_values_are_left_out_and_reported()
    {
        var sources = Enumerable.Range(0, CharacterPanelHooks.MaxStatusValues + 1)
            .Select(i => (Action<UiRegistration>)(r => r.AddCharacterStatusValue(_ => "V" + i)))
            .ToArray();
        var (host, reports) = Host(sources);

        Assert.Equal(CharacterPanelHooks.MaxStatusValues, Values(host).Count);
        Assert.Single(reports);
    }

    [Fact]
    public void Without_mods_nothing_is_shown()
    {
        var host = new UiHost();

        Assert.False(host.HasCharacterStatusValues);
        Assert.Null(host.CharacterStatusValue(null!));
    }
}
