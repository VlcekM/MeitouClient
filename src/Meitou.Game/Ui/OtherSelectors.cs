using System.Numerics;
using Meitou.Localisation;
using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// The faction's other players who select the viewer's characters (<see cref="WorldSnapshot.SeatSelections"/>, the viewer's own seat left out),
/// as the name tags' pale-blue line (<see cref="StealthView"/>) and the note above the squad bar in both UI modes name them (docs/simulation.md
/// "Players"; <b>engine</b>, multiplayer).
/// </summary>
static class OtherSelectors
{
    /// <summary>
    /// The colour of their names: a pale blue, apart from the names' white and grey (MyGUI colour text).
    /// </summary>
    public const string Colour = "0.6 0.8 1";

    /// <summary>
    /// <see cref="Colour"/> as the Meitou HUD draws it.
    /// </summary>
    public static readonly Vector4 HudColour = new(0.6f, 0.8f, 1f, 1f);

    /// <summary>
    /// The names of the other players who select any of <paramref name="ids"/>, joined by commas; null when none does.
    /// </summary>
    public static string? Of(PlayerInterface player, IReadOnlyList<CharacterId> ids)
    {
        var seats = player.Session.CurrentSnapshot.SeatSelections;
        if (seats.Count == 0 || ids.Count == 0) return null;

        List<string>? names = null;
        foreach (var seat in seats)
        {
            if (seat.Seat == player.Viewer.SeatId || !seat.Selected.Any(ids.Contains)) continue;

            names ??= [];
            names.Add(seat.Name);
        }

        return names is null ? null : string.Join(", ", names);
    }

    /// <summary>
    /// The note above the squad bar: who else controls the viewer's selected characters; null when nobody does.
    /// </summary>
    public static string? SquadBarNote(PlayerInterface player) =>
        Of(player, player.SelectedIds()) is { } names ? Loc.Tr("Also controlled by {1}", names) : null;
}
