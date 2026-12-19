using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Objects;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// One character's or ground item's last answer to <see cref="InteriorView.InClosedBuilding(IObjectSpace, Vector3, ref ClosedCover)"/>: kept while
/// it stays put, so a still one asks neither the zones nor the floor collision again.
/// </summary>
struct ClosedCover
{
    /// <summary>
    /// The memoized building lookup.
    /// </summary>
    public WorldObjectRenderer.InteriorMemo Interior;

    /// <summary>
    /// The building whose cover was last asked, null before.
    /// </summary>
    public InteriorVolume? Room;

    /// <summary>
    /// Where the cover was last asked.
    /// </summary>
    public Vector3 At;

    /// <summary>
    /// The cover's answer, good for good once the building's floor collision is built (<see cref="InteriorVolume.CoverReady"/>).
    /// </summary>
    public bool Covered;
}
