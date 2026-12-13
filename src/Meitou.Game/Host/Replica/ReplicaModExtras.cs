using Meitou.Simulation;
using Meitou.Simulation.Network;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The code mods' snapshot extras on a replica (docs/modding.md "Networked snapshot extras"): the server sends them as bytes
/// (<see cref="WorldSnapshot.ModExtras"/>), and each frame gets them back as <see cref="WorldSnapshot.Extras"/> through the codecs this machine's mods
/// registered. Used by the receive thread alone, so the codecs' <c>Read</c> runs there.
/// </summary>
sealed class ReplicaModExtras
{
    /// <summary>
    /// The bytes <see cref="_extras"/> were decoded from: a frame that carries the same list again reuses them.
    /// </summary>
    IReadOnlyList<ModExtraBlob>? _decodedFrom;

    /// <summary>
    /// The extras decoded last.
    /// </summary>
    IReadOnlyList<object> _extras = [];

    /// <summary>
    /// <paramref name="snapshot"/> with the extras its bytes hold through <paramref name="codecs"/> (the mods' snapshot extra types,
    /// <see cref="SimulationExtensions.SnapshotExtras"/>); the snapshot itself when it carries none or no mod registered a type.
    /// </summary>
    public WorldSnapshot Fill(WorldSnapshot snapshot, ModSnapshotExtras? codecs)
    {
        if (codecs is not { Count: > 0 } || snapshot.ModExtras.Count == 0) return snapshot;

        if (!Same(snapshot.ModExtras, _decodedFrom)) _extras = codecs.Decode(snapshot.ModExtras);

        _decodedFrom = snapshot.ModExtras;
        return snapshot with { Extras = _extras };
    }

    /// <summary>
    /// Whether <paramref name="blobs"/> hold the bytes of <paramref name="decoded"/>: the same list, or a list made again with the same keys and
    /// payloads (a keyframe or a resync), whose extras are then kept as they are.
    /// </summary>
    static bool Same(IReadOnlyList<ModExtraBlob> blobs, IReadOnlyList<ModExtraBlob>? decoded)
    {
        if (ReferenceEquals(blobs, decoded)) return true;
        if (decoded is null || decoded.Count != blobs.Count) return false;

        for (int i = 0; i < blobs.Count; i++)
        {
            if (blobs[i].Key != decoded[i].Key || !blobs[i].Payload.AsSpan().SequenceEqual(decoded[i].Payload)) return false;
        }

        return true;
    }
}
