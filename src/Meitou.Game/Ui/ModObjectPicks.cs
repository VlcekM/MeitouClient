using System.Numerics;
using Meitou.Game.Building;
using Meitou.Modding;

namespace Meitou.Game.Ui;

/// <summary>
/// The code mods' objects under the pointer (docs/modding.md "World objects"; <see cref="ModContext.AddWorldObjects"/>): a right click's target
/// among the game's own (<see cref="WorldPicking"/>), its menu or quick action, a left click's selection shown in the building panels, and the
/// ground presses a mod takes. Nothing without a mod that registered them.
/// </summary>
sealed class ModObjectPicks(PlayerInterface player)
{
    /// <summary>
    /// The prefix of a selected mod object's instance (followed by the mod's id, a slash and the object's id).
    /// </summary>
    const string Prefix = "mod:";

    /// <summary>
    /// The nearest mod object under <paramref name="pixel"/> for <paramref name="purpose"/>, with its owner; null for none.
    /// </summary>
    internal (string Owner, UiWorldObject Object)? PickAt(Vector2 pixel, UiPickPurpose purpose = UiPickPurpose.Target) =>
        player.ModObjects is { } objects && Context(pixel, purpose, false) is { } context ? objects.Pick(context) : null;

    /// <summary>
    /// A right press on a mod's object: its quick action, or its menu (the rows the mods add for it) on a held press; false when there is none.
    /// </summary>
    internal bool Press(Vector2 pixel)
    {
        if (player.SelectedIds().Count == 0 || PickAt(pixel) is not { } hit) return false;

        var (owner, o) = hit;
        var menus = player.ContextMenuWindow;
        var target = new UiMenuTarget(UiMenuTargetKind.ModObject, o.Name, o.Position) { Id = o.Id, Record = owner };
        ContextMenuWindow.ContextMenu? Menu(Vector2 at) => menus.Menu(o.Name, at, [.. player.ModTargetVerbs(target)]);
        Action quick = o.Quick ?? (() => menus.OpenMenu = Menu(pixel));
        if (!menus.ContextPressOn(pixel, Menu, quick)) quick();
        return true;
    }

    /// <summary>
    /// A right press on the ground nothing else took, offered to the mods (a walk onto a carrier's floor); false when none takes it.
    /// </summary>
    internal bool GroundPress(Vector2 pixel, bool queued) =>
        player.ModObjects is { } objects && player.SelectedIds().Count > 0 && Context(pixel, UiPickPurpose.Target, queued) is { } context
        && objects.Press(context);

    /// <summary>
    /// The selection of the mod object a left click picks, null for none.
    /// </summary>
    internal BuildingSelection.SelectedBuilding? SelectAt(Vector2 pixel)
    {
        if (PickAt(pixel, UiPickPurpose.Select) is not { } hit) return null;

        var (owner, o) = hit;
        return new BuildingSelection.SelectedBuilding(o.Name, null, null, null, null, Prefix + owner + "/" + o.Id, o.Position, null);
    }

    /// <summary>
    /// The panel of a selection that names a mod object, null for another selection or a mod object that is gone (<see cref="IsModObject"/>).
    /// </summary>
    internal UiObjectPanel? Panel(BuildingSelection.SelectedBuilding focus)
    {
        if (!IsModObject(focus) || player.ModObjects is not { } objects) return null;

        string rest = focus.Instance[Prefix.Length..];
        int slash = rest.IndexOf('/');
        return slash > 0 ? objects.Panel(rest[..slash], rest[(slash + 1)..]) : null;
    }

    /// <summary>
    /// Whether a selection names a mod object (gone or not).
    /// </summary>
    internal static bool IsModObject(BuildingSelection.SelectedBuilding focus) => focus.Instance.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// The building panels' lines of a mod object's panel.
    /// </summary>
    internal static (PlayerInterface.HudLine Name, PlayerInterface.HudLine[] State, PlayerInterface.HudLine[] Stats, string Status, bool Bad,
        PlayerInterface.HudLine[] Extended) Lines(UiObjectPanel panel)
    {
        PlayerInterface.HudLine[] state = [.. panel.Lines.Select(l => new PlayerInterface.HudLine(l.Label, l.Value))];
        return (new(panel.Name, ""), state, [], panel.Status, panel.Bad, []);
    }

    /// <summary>
    /// The medical panel's rows of a mod object's panel: its Condition bar, in the green layer as a building's.
    /// </summary>
    internal static List<PlayerInterface.MedicalRow> Rows(UiObjectPanel panel) => panel.Condition is { } c
        ? [new PlayerInterface.MedicalRow(c.Label, Math.Clamp(c.Share, 0, 1), 0, 0, c.Value, "", false, c.Tip)]
        : [];

    /// <summary>
    /// The context of a pick at <paramref name="pixel"/>; null without a ray.
    /// </summary>
    UiPickContext? Context(Vector2 pixel, UiPickPurpose purpose, bool shift)
    {
        if (player.Ray(pixel) is not { } ray) return null;

        var world = player.Session.World;
        return new UiPickContext(pixel, ray.Origin, ray.Direction, purpose, player.SelectedIds(), shift, player.Session.CurrentSnapshot,
            t => player.Obscured(ray, t), world.Tick, player.Say);
    }
}
