using System.Text;
using System.Text.Json;

namespace Meitou.Simulation.Replays;

/// <summary>
/// Streams recorded replay frames sequentially into a <c>.mrep</c> file on disk and writes the seek index and metadata footer on completion.
/// </summary>
public sealed class ReplayWriter : IDisposable
{
    #region State

    /// <summary>
    /// Frame index entry kept in memory until the footer is written.
    /// </summary>
    readonly record struct IndexEntry(long Offset, long Tick, double GameSeconds, byte Flags);

    /// <summary>
    /// Output file stream.
    /// </summary>
    readonly FileStream _stream;

    /// <summary>
    /// Buffered binary writer over <see cref="_stream"/>.
    /// </summary>
    readonly BinaryWriter _writer;

    /// <summary>
    /// Container header flags.
    /// </summary>
    readonly ushort _flags;

    /// <summary>
    /// Index of every written frame.
    /// </summary>
    readonly List<IndexEntry> _entries = [];

    /// <summary>
    /// Frame indices marked as self-contained keyframes.
    /// </summary>
    readonly List<int> _keyframes = [];

    /// <summary>
    /// Whether the footer has been written and the stream closed.
    /// </summary>
    bool _finished;

    /// <summary>
    /// Path of the replay file being written.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// Number of frames written so far.
    /// </summary>
    public int FrameCount => _entries.Count;

    /// <summary>
    /// Game-time duration between the first and last written frame in seconds.
    /// </summary>
    public double DurationSeconds => _entries.Count < 2 ? 0 : Math.Max(0, _entries[^1].GameSeconds - _entries[0].GameSeconds);

    /// <summary>
    /// Approximate bytes written to disk so far.
    /// </summary>
    public long BytesWritten => _finished ? 0 : _stream.Position;

    #endregion

    #region Construction and writing

    /// <summary>
    /// Creates a new <c>.mrep</c> file at <paramref name="path"/> and writes the placeholder header.
    /// </summary>
    public ReplayWriter(string path, ushort flags = ReplayFormat.FlagHasEvents)
    {
        Path = path;
        _flags = flags;
        string? dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
        _writer = new BinaryWriter(_stream, Encoding.UTF8, leaveOpen: true);

        _writer.Write(ReplayFormat.Magic);
        _writer.Write(ReplayFormat.Version);
        _writer.Write(_flags);
        _writer.Write(0L);   // FooterOffset patched on Finish
    }

    /// <summary>
    /// Appends one recorded frame to the file.
    /// </summary>
    public void WriteFrame(long tick, double gameSeconds, bool isKeyframe, ReadOnlySpan<byte> payload)
    {
        if (_finished) throw new ObjectDisposedException(nameof(ReplayWriter));

        _writer.Flush();
        long offset = _stream.Position;
        byte flags = isKeyframe ? ReplayFormat.FrameFlagKeyframe : (byte)0;

        _writer.Write(payload.Length);
        _writer.Write(tick);
        _writer.Write(gameSeconds);
        _writer.Write(flags);
        _writer.Write(payload);

        int index = _entries.Count;
        _entries.Add(new IndexEntry(offset, tick, gameSeconds, flags));
        if (isKeyframe) _keyframes.Add(index);
    }

    /// <summary>
    /// Writes the metadata and seek index footer, patches the header's footer offset, and closes the file.
    /// </summary>
    public ReplayMetadata Finish(ReplayMetadata metadata)
    {
        if (_finished) return metadata;

        _finished = true;
        var final = metadata with
        {
            FrameCount = _entries.Count,
            DurationSeconds = DurationSeconds,
            StartTick = _entries.Count > 0 ? _entries[0].Tick : metadata.StartTick,
            EndTick = _entries.Count > 0 ? _entries[^1].Tick : metadata.EndTick,
        };

        _writer.Flush();
        long footerOffset = _stream.Position;

        byte[] json = JsonSerializer.SerializeToUtf8Bytes(final, ReplayFormat.JsonOptions);
        _writer.Write(json.Length);
        _writer.Write(json);

        _writer.Write(_entries.Count);
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            _writer.Write(e.Offset);
            _writer.Write(e.Tick);
            _writer.Write(e.GameSeconds);
            _writer.Write(e.Flags);
        }

        _writer.Write(_keyframes.Count);
        for (int i = 0; i < _keyframes.Count; i++) _writer.Write(_keyframes[i]);

        _writer.Flush();
        _stream.Seek(8, SeekOrigin.Begin);
        _writer.Write(footerOffset);
        _writer.Flush();

        _writer.Dispose();
        _stream.Dispose();
        return final;
    }

    /// <summary>
    /// Writes an in-memory frame sequence directly to a <c>.mrep</c> file on disk with no re-encoding.
    /// </summary>
    public static ReplayMetadata WriteAll(string path, ReplayMetadata metadata, IReadOnlyList<ReplayBufferedFrame> frames,
        ushort flags = ReplayFormat.FlagHasEvents)
    {
        using var writer = new ReplayWriter(path, flags);
        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            writer.WriteFrame(f.Tick, f.GameSeconds, f.IsKeyframe, f.Payload);
        }

        return writer.Finish(metadata);
    }

    /// <summary>
    /// Finalizes the file with minimal metadata if not already finished, then closes the stream.
    /// </summary>
    public void Dispose()
    {
        if (!_finished)
            Finish(new ReplayMetadata { Name = System.IO.Path.GetFileNameWithoutExtension(Path) });
    }

    #endregion
}
