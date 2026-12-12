namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// The flags byte of a frame's header (<see cref="ReplicationFrame.WriteHeader"/>).
/// </summary>
[Flags]
public enum FrameFlags : byte
{
    /// <summary>
    /// None.
    /// </summary>
    None = 0,

    /// <summary>
    /// The hub made this frame for a client that holds no baseline (its first frame, one after the hub fell back to keyframes, one after a world
    /// load): every segment is a keyframe, and a receiver that dropped frames it could not apply resumes at this one.
    /// </summary>
    Reset = 1,
}
