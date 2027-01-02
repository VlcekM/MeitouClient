using System.Numerics;
using Meitou.Simulation;

namespace Meitou.Game.Host;

/// <summary>
/// What this client tells the simulation about the seat it plays: what the pointer and the open windows look at, where the camera is, which
/// interiors are shown, how far the characters are drawn. A local session writes each input straight into its world as the game always did; a
/// replica session keeps them and sends them to the server with the seat's commands (docs/replication.md "Client session seam").
/// </summary>
public interface ISeatInterest
{
    /// <summary>
    /// The character under the pointer (<see cref="CharacterId.None"/>: none); the simulation reads it for the pointer's talk and treatment facts.
    /// </summary>
    CharacterId Pointed { get; set; }

    /// <summary>
    /// The camera's focus while the Highlight key (Alt) is held, null otherwise: the simulation then publishes the talk facts the outline colours
    /// read for every NPC within <see cref="ClientSession.HighlightReach"/> of it, not only for the pointed and inspected ones.
    /// </summary>
    Vector3? HighlightCentre { get; set; }

    /// <summary>
    /// The machines (production sites by key) whose windows are shown: only their storages are published with their items. A new list each time
    /// it changes, never altering one handed over.
    /// </summary>
    IReadOnlyList<string> ShownMachines { get; set; }

    /// <summary>
    /// Whether every selected character's inventory grids are published, not only the inspected one's (the agent control channel reads them).
    /// </summary>
    bool AllSelectedGrids { get; set; }

    /// <summary>
    /// The eye the simulation takes as the camera's instead of the camera rig's, while the host holds the view elsewhere (a character flight, a
    /// cinema take); null: the rig's.
    /// </summary>
    Vector3? ViewEye { get; set; }

    /// <summary>
    /// The buildings whose interior the player sees, by key; the interior view sets a new set each time it changes, never altering a set it
    /// handed over. Null: no view (no gate).
    /// </summary>
    IReadOnlySet<string>? ShownInteriors { get; set; }

    /// <summary>
    /// Whether the storages' own put and take levels count: the host sets it each frame (<see cref="GameHost.StorageLevelsCount"/>).
    /// </summary>
    bool StorageLevelsApply { get; set; }

    /// <summary>
    /// The near radii of the far cadence (the near and the gigantic one): the character renderer's reach, which follows the NPC View Range.
    /// Null, or a null answer: the simulation keeps its own.
    /// </summary>
    Func<(float Near, float Gigantic)?>? NearReach { get; set; }

    /// <summary>
    /// Formation drag (docs/game/formations.md): the world keeps each squad's spacing while it follows.
    /// </summary>
    bool FormationDrag { get; set; }

    /// <summary>
    /// Advanced squad formations: each squad's shape and leader-ahead choice are used by the drag and the simulation.
    /// </summary>
    bool SquadFormations { get; set; }
}
