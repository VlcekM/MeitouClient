using System.Numerics;
using System.Text.Json;

namespace Meitou.Simulation.Replays;

/// <summary>
/// Constants and JSON serializer options for the <c>.mrep</c> replay container format (docs/replay.md).
/// </summary>
public static class ReplayFormat
{
    /// <summary>
    /// Four-byte file magic (<c>MREP</c>).
    /// </summary>
    public static readonly byte[] Magic = [(byte)'M', (byte)'R', (byte)'E', (byte)'P'];

    /// <summary>
    /// Current container format version.
    /// </summary>
    public const ushort Version = 1;

    /// <summary>
    /// Fixed file header length in bytes (4 magic + 2 version + 2 flags + 8 footer offset).
    /// </summary>
    public const int HeaderBytes = 16;

    /// <summary>
    /// File extension for saved Meitou replays.
    /// </summary>
    public const string Extension = ".mrep";

    /// <summary>
    /// Default simulation ticks between periodic seek keyframes (2 game seconds at 30 Hz for responsive timeline scrubbing).
    /// </summary>
    public const int DefaultKeyframeIntervalTicks = 60;

    /// <summary>
    /// Frame record flag bit indicating a self-contained seek keyframe.
    /// </summary>
    public const byte FrameFlagKeyframe = 1;

    /// <summary>
    /// Container header flag bit indicating the recording contains event segments.
    /// </summary>
    public const ushort FlagHasEvents = 1;

    /// <summary>
    /// Container header flag bit indicating the recording came from a multiplayer replica session.
    /// </summary>
    public const ushort FlagMultiplayer = 2;

    /// <summary>
    /// JSON options for <see cref="ReplayMetadata"/> serialization.
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };
}

/// <summary>
/// Saved camera pose (strategy pivot or free camera) stored in <see cref="ReplayMetadata"/> so playback starts looking at the action.
/// </summary>
public sealed record ReplayCamera(
    float TargetX,
    float TargetY,
    float TargetZ,
    float Yaw,
    float Pitch,
    float Distance,
    bool IsFree = false,
    float EyeX = 0,
    float EyeY = 0,
    float EyeZ = 0)
{
    /// <summary>
    /// World target position as a <see cref="Vector3"/>.
    /// </summary>
    public Vector3 Target => new(TargetX, TargetY, TargetZ);

    /// <summary>
    /// World eye position as a <see cref="Vector3"/>.
    /// </summary>
    public Vector3 Eye => new(EyeX, EyeY, EyeZ);
}

/// <summary>
/// Summary metadata stored in the footer of every <c>.mrep</c> replay file so the replay browser can list clips without reading frame payloads.
/// </summary>
public sealed record ReplayMetadata
{
    /// <summary>
    /// Display name of the replay clip.
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// UTC creation timestamp.
    /// </summary>
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;

    /// <summary>
    /// Total duration of the replay in game seconds.
    /// </summary>
    public double DurationSeconds { get; init; }

    /// <summary>
    /// Number of recorded frames.
    /// </summary>
    public int FrameCount { get; init; }

    /// <summary>
    /// Nominal recording cadence in frames per game second (30 for single-player, server send rate for multiplayer).
    /// </summary>
    public double FrameRate { get; init; } = 30;

    /// <summary>
    /// Replication wire protocol version (<see cref="Replication.Protocol.HubProtocol.Version"/>) active when this replay was recorded (0 for legacy
    /// files without a recorded version).
    /// </summary>
    public int WireVersion { get; init; }

    /// <summary>
    /// Simulation tick of the first frame.
    /// </summary>
    public long StartTick { get; init; }

    /// <summary>
    /// Simulation tick of the last frame.
    /// </summary>
    public long EndTick { get; init; }

    /// <summary>
    /// In-game day number at the start of the clip.
    /// </summary>
    public long StartGameDay { get; init; }

    /// <summary>
    /// In-game hour of day (0..24) at the start of the clip.
    /// </summary>
    public double StartHourOfDay { get; init; }

    /// <summary>
    /// Peak or start character count recorded in the clip.
    /// </summary>
    public int CharacterCount { get; init; }

    /// <summary>
    /// Seat ID the recording was captured for.
    /// </summary>
    public int SeatId { get; init; }

    /// <summary>
    /// Whether the recording came from a multiplayer client (<c>ReplicaSession</c>) rather than a local world.
    /// </summary>
    public bool Multiplayer { get; init; }

    /// <summary>
    /// Initial camera pose captured when recording began.
    /// </summary>
    public ReplayCamera? InitialCamera { get; init; }

    /// <summary>
    /// Active mod names recorded for reference.
    /// </summary>
    public string[] Mods { get; init; } = [];
}

/// <summary>
/// Index entry describing one recorded frame in a replay source.
/// </summary>
/// <param name="Tick">Simulation tick of the frame.</param>
/// <param name="GameSeconds">Total game seconds at this frame.</param>
/// <param name="IsKeyframe">Whether this frame is a self-contained seek keyframe.</param>
public readonly record struct ReplayFrameInfo(long Tick, double GameSeconds, bool IsKeyframe);

/// <summary>
/// Read-only random-access source of recorded replay frames, backed either by a <c>.mrep</c> file on disk (<see cref="ReplayReader"/>) or an
/// in-memory snapshot of the rolling instant-replay buffer (<see cref="ReplayMemorySource"/>).
/// </summary>
public interface IReplaySource : IDisposable
{
    /// <summary>
    /// Summary metadata describing this replay.
    /// </summary>
    ReplayMetadata Metadata { get; }

    /// <summary>
    /// Total number of frames in the replay.
    /// </summary>
    int FrameCount { get; }

    /// <summary>
    /// Returns the index metadata for frame <paramref name="index"/>.
    /// </summary>
    ReplayFrameInfo FrameAt(int index);

    /// <summary>
    /// Reads the raw <see cref="Replication.ReplicationFrame"/> payload bytes for frame <paramref name="index"/>.
    /// </summary>
    byte[] ReadPayload(int index);

    /// <summary>
    /// Returns the largest keyframe index less than or equal to <paramref name="index"/> (0 when none precedes it).
    /// </summary>
    int KeyframeAtOrBefore(int index);
}
