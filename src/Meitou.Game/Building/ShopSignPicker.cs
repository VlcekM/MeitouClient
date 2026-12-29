using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Building;

/// <summary>
/// The shop sign picker (docs/simulation.md "Shop signs"): opened by a shop counter's Shop sign button, it lists every sign model of the game data
/// (BUILDING records with <c>is sign</c>) and No sign. The sign hovered, or the one picked until the world shows it, hangs on the shop in the
/// renderer only (<see cref="Preview"/>); picking one sends <see cref="SetShopSign"/>. The Meitou UI draws it as a grid
/// (<see cref="Ui.Hud.MeitouShopSignPicker"/>), the Faithful one as a list window (<see cref="ScreenId"/>).
/// </summary>
sealed class ShopSignPicker(PlayerInterface player)
{
    #region State

    /// <summary>
    /// The Faithful window's screen id.
    /// </summary>
    internal const string ScreenId = "shop-sign";

    /// <summary>
    /// The Faithful window's list and search box.
    /// </summary>
    internal const string ListName = "SignList", SearchName = "SignSearch";

    /// <summary>
    /// The counter the picker was opened on; null while closed.
    /// </summary>
    string? _counter;

    /// <summary>
    /// The sign the player picked last ("" none), shown until the world shows it; null when nothing was picked since opening.
    /// </summary>
    string? _picked;

    /// <summary>
    /// The sign the pointer is over in the Meitou grid ("" the No sign cell); null over none.
    /// </summary>
    string? _hovered;

    /// <summary>
    /// The search typed in the Meitou grid.
    /// </summary>
    internal string Search = "";

    /// <summary>
    /// Whether the picker is open (either UI).
    /// </summary>
    internal bool IsOpen => _counter is not null;

    #endregion

    #region Open and close

    /// <summary>
    /// Opens the picker on shop counter <paramref name="counter"/>.
    /// </summary>
    internal void Open(string counter)
    {
        (_counter, _picked, _hovered, Search) = (counter, null, null, "");
        if (player.UiMode != UiMode.Meitou) player.FaithfulScreens.Open(ScreenId);
    }

    /// <summary>
    /// Closes the picker; the shop shows the world's sign again.
    /// </summary>
    internal void Close()
    {
        (_counter, _picked, _hovered) = (null, null, null);
        player.FaithfulScreens.Close(ScreenId);
    }

    /// <summary>
    /// Once a frame while open: closes the picker when its counter is gone, no longer the player's, or its building has no sign spot.
    /// </summary>
    internal void Step()
    {
        if (_counter is null) return;
        if (Spot() is null) Close();
    }

    #endregion

    #region Signs

    /// <summary>
    /// The sign models of the game data by shown name, cached with the database they came from.
    /// </summary>
    (GameDatabase? Db, IReadOnlyList<GameRecord> Signs) _signs;

    /// <summary>
    /// Every BUILDING with <c>is sign</c>, by shown name.
    /// </summary>
    internal IReadOnlyList<GameRecord> Signs
    {
        get
        {
            var db = player.GameDb?.Invoke();
            if (ReferenceEquals(db, _signs.Db)) return _signs.Signs;

            IEnumerable<GameRecord> signs = db is null
                ? []
                : db.OfType(FcsRecordType.Building)
                    .Where(r => r.GetBool("is sign"))
                    .OrderBy(SignName, StringComparer.CurrentCultureIgnoreCase);
            _signs = (db, [.. signs]);
            return _signs.Signs;
        }
    }

    /// <summary>
    /// The signs the open picker's shop has a spot for whose name holds <paramref name="search"/> (all for an empty one).
    /// </summary>
    internal IEnumerable<GameRecord> Matching(string search)
    {
        if (Spot() is not { } spot || player.GameDb?.Invoke() is not { } db) return [];

        return Signs.Where(r => spot.SpotFor(SignFamilies.Of(db, r)) is not null
            && (search.Length == 0 || SignName(r).Contains(search, StringComparison.CurrentCultureIgnoreCase)));
    }

    /// <summary>
    /// A sign's shown name as the list shows it: its record's name with underscores and dashes as single spaces, capitalised (the game data names
    /// many signs like <c>sign2- -boots</c>).
    /// </summary>
    internal static string SignName(GameRecord sign)
    {
        string[] words = sign.ShownName().Split([' ', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return sign.StringId;

        string name = string.Join(' ', words);
        return char.ToUpper(name[0], System.Globalization.CultureInfo.CurrentCulture) + name[1..];
    }

    /// <summary>
    /// The sign spot of the counter's building as the world published it; null when it has none (or the counter is not the player's shop counter).
    /// </summary>
    ShopSignPlacement? Spot() => _counter is { } counter ? SpotOf(player, counter) : null;

    /// <summary>
    /// The sign spot of shop counter <paramref name="counter"/>'s building; null when the counter is not a complete, standing shop counter of
    /// the viewer's or its building has no sign spot. What the counter's panel offers the Shop sign button by.
    /// </summary>
    internal static ShopSignPlacement? SpotOf(PlayerInterface player, string counter)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (snapshot.Buildings.FirstOrDefault(s => s.Id == counter) is not { Parent: { } parent } site) return null;
        if (site.Owner != snapshot.Viewer.Faction || !player.Build.IsPlayerShopCounter(site)) return null;

        // The signs name a town house by its key, the counter by its instance id.
        string? house = player.PopulationOf?.Invoke()?.NearestBuilding(parent, site.Position)?.Building.Key;
        return snapshot.ShopSigns.FirstOrDefault(s => s.Building == parent || s.Building == house);
    }

    /// <summary>
    /// The sign shown as chosen: the one picked last, else the world's ("" none).
    /// </summary>
    internal string Chosen => _picked ?? Spot()?.Sign ?? "";

    /// <summary>
    /// The sign the renderer hangs on the open picker's shop in place of the world's: the hovered one, else the one picked until the world shows it;
    /// null to show the world's.
    /// </summary>
    internal (string Building, string Sign)? Preview
    {
        get
        {
            if (Spot() is not { } spot) return null;
            if (_hovered is { } hovered) return (spot.Building, hovered);

            return _picked is { } picked && picked != spot.Sign ? (spot.Building, picked) : null;
        }
    }

    #endregion

    #region Choosing

    /// <summary>
    /// The pointer is over <paramref name="sign"/> ("" No sign; null over none): the shop shows it meanwhile.
    /// </summary>
    internal void Hover(string? sign) => _hovered = sign;

    /// <summary>
    /// Picks <paramref name="sign"/> ("" takes the sign down): the counter's building shows it from now on.
    /// </summary>
    internal void Pick(string sign)
    {
        if (_counter is not { } counter) return;

        player.InterfaceSounds.Sound("General_Click");
        _picked = sign;
        player.Say(new SetShopSign(counter, sign.Length > 0 ? sign : null) { Tick = player.Session.CommandTick });
    }

    #endregion

    #region Faithful window

    /// <summary>
    /// The Faithful window's title, list and button for this frame.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        Step();
        b.Text["lbTitle"] = FrontendScreens.UpperCaption("Shop sign");
        b.Text["CancelButton"] = FrontendScreens.UpperCaption("Close");
        b.Disabled.Remove("CancelButton");
        b.Actions["CancelButton"] = "CancelButton";
        b.Columns[ListName] = [new(Loc.Tr("Sign"), 200 * player.UiScale, MyGuiResizingPolicy.Fill)];

        var rows = Rows(player.FaithfulScreens.GetText(ScreenId, SearchName)).ToList();
        b.Lists[ListName] = rows;
        b.SelectedItems[ListName] = rows.FindIndex(r => r.Id == RowId(Chosen));
    }

    /// <summary>
    /// An event of the Faithful window: a row picked or Close.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (e.Widget == "CancelButton")
        {
            player.InterfaceSounds.Sound("General_Click");
            Close();
        }
        else if (e.Widget == ListName && e.Action == "select")
        {
            Pick(e.Text == NoSignRow ? "" : e.Text);
        }
    }

    /// <summary>
    /// The No sign row's id (no record id is empty).
    /// </summary>
    const string NoSignRow = "-";

    /// <summary>
    /// A sign's row id.
    /// </summary>
    static string RowId(string sign) => sign.Length > 0 ? sign : NoSignRow;

    /// <summary>
    /// The list's rows: No sign, then the signs matching <paramref name="search"/>.
    /// </summary>
    IEnumerable<UiListItem> Rows(string search)
    {
        string none = Loc.Tr("No sign");
        yield return new(NoSignRow, none, [none]);

        foreach (var sign in Matching(search))
        {
            string name = SignName(sign);
            yield return new(sign.StringId, name, [name]);
        }
    }

    #endregion
}
