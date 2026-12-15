using Meitou.Data.Fcs;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Saving;

/// <summary>
/// Which players may control a human faction's squad (<see cref="Player.FactionRoles.ControllersOf"/>) on its PLATOON record (docs/formats/save.md
/// "Player platoons"; Meitou only), only while the squad has a list: <c>meitou controlled</c> (bool) and <c>meitou controllers</c> (string: the
/// member keys, one per line; empty: the owner alone).
/// </summary>
static class SquadControlSave
{
    /// <summary>
    /// The PLATOON keys: the squad has a list, and the member keys on it.
    /// </summary>
    const string ControlledKey = "meitou controlled", ControllersKey = "meitou controllers";

    /// <summary>
    /// Writes the squad's list over the platoon's; a squad open to every player loses the keys.
    /// </summary>
    internal static void Write(FcsRecord platoon, World world, Squad squad)
    {
        if (world.Players.Of(squad.Faction)?.Roles.ControllersOf(squad.Id) is not { } keys)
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
    /// Gives a loaded squad of a human faction the list its platoon record holds.
    /// </summary>
    internal static void Read(FcsRecord platoon, World world, Squad squad)
    {
        if (!platoon.Bools.GetValueOrDefault(ControlledKey) || world.Players.Of(squad.Faction) is not { } faction) return;

        string joined = platoon.Strings.GetValueOrDefault(ControllersKey) ?? "";
        faction.Roles.RestoreControl(squad.Id, joined.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }
}
