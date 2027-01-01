using Meitou.Data.Fcs;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Saving;

/// <summary>
/// Which players may control a human faction's squad (<see cref="Player.FactionRoles.ControllersOf"/>) on its PLATOON record (docs/formats/save.md
/// "Player platoons"; Meitou only), only while the squad has a list: <c>meitou controlled</c> (bool) and <c>meitou controllers</c> (string: the
/// member keys, one per line; empty: the owner alone). <c>meitou owner stepped back</c> (bool) only while the owner chose not to control the squad.
/// </summary>
static class SquadControlSave
{
    /// <summary>
    /// The PLATOON keys: the squad has a list, and the member keys on it.
    /// </summary>
    const string ControlledKey = "meitou controlled", ControllersKey = "meitou controllers";

    /// <summary>
    /// The PLATOON key: the owner chose not to control the squad.
    /// </summary>
    const string SteppedBackKey = "meitou owner stepped back";

    /// <summary>
    /// Writes the squad's list and the owner's stepping back over the platoon's; a squad open to every player loses the keys.
    /// </summary>
    internal static void Write(FcsRecord platoon, World world, Squad squad)
    {
        var roles = world.Players.Of(squad.Faction)?.Roles;
        if (roles?.OwnerSteppedBack(squad.Id) == true) platoon.Bools[SteppedBackKey] = true;
        else platoon.Bools.Remove(SteppedBackKey);

        if (roles?.ControllersOf(squad.Id) is not { } keys)
        {
            platoon.Bools.Remove(ControlledKey);
            platoon.Strings.Remove(ControllersKey);
            return;
        }

        platoon.Bools[ControlledKey] = true;
        platoon.Strings[ControllersKey] = string.Join('\n', keys);
    }

    /// <summary>
    /// Writes each member key on the platoon's list as <paramref name="hide"/> names it (<see cref="SaveIdentities.Hide"/>).
    /// </summary>
    internal static void HideIdentities(FcsRecord platoon, Func<string, string> hide)
    {
        if (platoon.Strings.GetValueOrDefault(ControllersKey) is not { Length: > 0 } joined) return;

        platoon.Strings[ControllersKey] = string.Join('\n', joined.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(hide));
    }

    /// <summary>
    /// Gives a loaded squad of a human faction the list and the owner's stepping back its platoon record holds.
    /// </summary>
    internal static void Read(FcsRecord platoon, World world, Squad squad)
    {
        if (world.Players.Of(squad.Faction) is not { } faction) return;

        Read(platoon, faction.Roles, squad.Id);
    }

    /// <summary>
    /// Restore the same squad permissions when checking saved membership before a benchmark world exists.
    /// </summary>
    internal static void Read(FcsRecord platoon, FactionRoles roles, int squad)
    {
        if (platoon.Bools.GetValueOrDefault(SteppedBackKey)) roles.RestoreSteppedBack(squad);
        if (!platoon.Bools.GetValueOrDefault(ControlledKey)) return;

        string joined = platoon.Strings.GetValueOrDefault(ControllersKey) ?? "";
        roles.RestoreControl(squad, joined.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }
}
