using System.Text;
using System.Text.Json;

namespace Meitou.Simulation.Replays;

/// <summary>
/// Random-access reader for <c>.mrep</c> replay files on disk: peeks metadata from the footer in O(1) without reading frames, recovers unfinalized
/// recordings by scanning frame headers linearly, and serves any frame payload on demand.
/// </summary>
public sealed class ReplayReader : IReplaySource
{
    #region State

    /// <summary>
    /// Per-frame disk location and timing entry.
    /// </summary>
    readonly record struct Entry(long Offset, long Tick, double GameSeconds, bool IsKeyframe);

    /// <summary>
    /// Underlying read-only file stream.
    /// </summary>
    readonly FileStream _stream;

    /// <summary>
    /// Binary reader over <see cref="_stream"/>.
    /// </summary>
    readonly BinaryReader _reader;

    /// <summary>
    /// Frame index table.
    /// </summary>
    readonly Entry[] _entries;

    /// <summary>
    /// Sorted list of keyframe indices for binary search.
    /// </summary>
    readonly int[] _keyframes;

    /// <summary>
    /// File path opened by this reader.
    /// </summary>
    public string Path { get; }

    /// <inheritdoc/>
    public ReplayMetadata Metadata { get; }

    /// <inheritdoc/>
    public int FrameCount => _entries.Length;

    #endregion

    #region Opening and peeking

    /// <summary>
    /// Reads only the <see cref="ReplayMetadata"/> from <paramref name="path"/> without loading frame payloads; returns null for invalid files.
    /// </summary>
    public static ReplayMetadata? TryReadMetadata(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (!ReadHeader(stream, reader, out ushort flags, out long footerOffset)) return null;

            if (footerOffset >= ReplayFormat.HeaderBytes && footerOffset < stream.Length)
            {
                stream.Seek(footerOffset, SeekOrigin.Begin);
                return ReadMetadataJson(reader);
            }

            // Unfinalized file: scan frames to synthesize basic metadata.
            var (entries, _) = ScanFrames(stream, reader);
            if (entries.Length == 0) return null;

            return new ReplayMetadata
            {
                Name = System.IO.Path.GetFileNameWithoutExtension(path),
                CreatedUtc = File.GetLastWriteTimeUtc(path),
                FrameCount = entries.Length,
                DurationSeconds = entries.Length < 2 ? 0 : Math.Max(0, entries[^1].GameSeconds - entries[0].GameSeconds),
                StartTick = entries[0].Tick,
                EndTick = entries[^1].Tick,
                Multiplayer = (flags & ReplayFormat.FlagMultiplayer) != 0,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// Opens <paramref name="path"/> for random-access playback.
    /// </summary>
    public static ReplayReader Open(string path) => new(path);

    /// <summary>
    /// Reads the header and index of <paramref name="path"/>.
    /// </summary>
    ReplayReader(string path)
    {
        Path = path;
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        _reader = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);

        if (!ReadHeader(_stream, _reader, out ushort flags, out long footerOffset))
        {
            Dispose();
            throw new InvalidDataException($"Not a valid Meitou replay file: {path}");
        }

        if (footerOffset >= ReplayFormat.HeaderBytes && footerOffset < _stream.Length)
        {
            _stream.Seek(footerOffset, SeekOrigin.Begin);
            Metadata = ReadMetadataJson(_reader) ?? new ReplayMetadata { Name = System.IO.Path.GetFileNameWithoutExtension(path) };
            (_entries, _keyframes) = ReadIndex(_reader);
        }
        else
        {
            (_entries, _keyframes) = ScanFrames(_stream, _reader);
            Metadata = new ReplayMetadata
            {
                Name = System.IO.Path.GetFileNameWithoutExtension(path),
                CreatedUtc = File.GetLastWriteTimeUtc(path),
                FrameCount = _entries.Length,
                DurationSeconds = _entries.Length < 2 ? 0 : Math.Max(0, _entries[^1].GameSeconds - _entries[0].GameSeconds),
                StartTick = _entries.Length > 0 ? _entries[0].Tick : 0,
                EndTick = _entries.Length > 0 ? _entries[^1].Tick : 0,
                Multiplayer = (flags & ReplayFormat.FlagMultiplayer) != 0,
            };
        }
    }

    /// <summary>
    /// Validates and reads the 16-byte <c>.mrep</c> header.
    /// </summary>
    static bool ReadHeader(FileStream stream, BinaryReader reader, out ushort flags, out long footerOffset)
    {
        (flags, footerOffset) = (0, 0);
        if (stream.Length < ReplayFormat.HeaderBytes) return false;

        stream.Seek(0, SeekOrigin.Begin);
        var magic = reader.ReadBytes(4);
        if (magic.Length != 4 || !magic.AsSpan().SequenceEqual(ReplayFormat.Magic)) return false;

        ushort version = reader.ReadUInt16();
        if (version != ReplayFormat.Version) return false;

        flags = reader.ReadUInt16();
        footerOffset = reader.ReadInt64();
        return true;
    }

    /// <summary>
    /// Reads the length-prefixed UTF-8 metadata JSON at the current position.
    /// </summary>
    static ReplayMetadata? ReadMetadataJson(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length <= 0 || length > 4 * 1024 * 1024) return null;

        byte[] bytes = reader.ReadBytes(length);
        return JsonSerializer.Deserialize<ReplayMetadata>(bytes, ReplayFormat.JsonOptions);
    }

    /// <summary>
    /// Reads the frame table and keyframe index arrays from the footer.
    /// </summary>
    static (Entry[] Entries, int[] Keyframes) ReadIndex(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        var entries = new Entry[count];
        for (int i = 0; i < count; i++)
        {
            long offset = reader.ReadInt64();
            long tick = reader.ReadInt64();
            double gameSeconds = reader.ReadDouble();
            byte flags = reader.ReadByte();
            entries[i] = new Entry(offset, tick, gameSeconds, (flags & ReplayFormat.FrameFlagKeyframe) != 0);
        }

        int keyCount = reader.ReadInt32();
        var keyframes = new int[keyCount];
        for (int i = 0; i < keyCount; i++) keyframes[i] = reader.ReadInt32();

        return (entries, keyframes);
    }

    /// <summary>
    /// Recovers a frame index by linearly scanning frame headers from byte 16 (used if recording was interrupted before writing the footer).
    /// </summary>
    static (Entry[] Entries, int[] Keyframes) ScanFrames(FileStream stream, BinaryReader reader)
    {
        stream.Seek(ReplayFormat.HeaderBytes, SeekOrigin.Begin);
        var entries = new List<Entry>();
        var keyframes = new List<int>();
        const int recordHeader = 4 + 8 + 8 + 1;

        while (stream.Position + recordHeader <= stream.Length)
        {
            long offset = stream.Position;
            int length = reader.ReadInt32();
            long tick = reader.ReadInt64();
            double gameSeconds = reader.ReadDouble();
            byte flags = reader.ReadByte();
            if (length <= 0 || stream.Position + length > stream.Length) break;

            bool keyframe = (flags & ReplayFormat.FrameFlagKeyframe) != 0;
            if (keyframe) keyframes.Add(entries.Count);
            entries.Add(new Entry(offset, tick, gameSeconds, keyframe));
            stream.Seek(length, SeekOrigin.Current);
        }

        return ([.. entries], [.. keyframes]);
    }

    #endregion

    #region Random access

    /// <inheritdoc/>
    public ReplayFrameInfo FrameAt(int index)
    {
        var e = _entries[index];
        return new ReplayFrameInfo(e.Tick, e.GameSeconds, e.IsKeyframe);
    }

    /// <inheritdoc/>
    public byte[] ReadPayload(int index)
    {
        var e = _entries[index];
        _stream.Seek(e.Offset, SeekOrigin.Begin);
        int length = _reader.ReadInt32();
        _stream.Seek(8 + 8 + 1, SeekOrigin.Current);
        return _reader.ReadBytes(length);
    }

    /// <inheritdoc/>
    public int KeyframeAtOrBefore(int index)
    {
        if (_keyframes.Length == 0) return 0;

        int pos = Array.BinarySearch(_keyframes, index);
        if (pos >= 0) return _keyframes[pos];

        int before = ~pos - 1;
        return before >= 0 ? _keyframes[before] : 0;
    }

    /// <summary>
    /// Updates the display name stored inside a finalized <c>.mrep</c> file's footer by renaming the file on disk or rewriting its metadata.
    /// </summary>
    public static bool TryUpdateName(string path, string newName)
    {
        try
        {
            using var reader = Open(path);
            var frames = new List<ReplayBufferedFrame>(reader.FrameCount);
            for (int i = 0; i < reader.FrameCount; i++)
            {
                var info = reader.FrameAt(i);
                frames.Add(new ReplayBufferedFrame(info.Tick, info.GameSeconds, info.IsKeyframe, reader.ReadPayload(i)));
            }

            var updated = reader.Metadata with { Name = newName };
            ushort flags = (ushort)(ReplayFormat.FlagHasEvents | (updated.Multiplayer ? ReplayFormat.FlagMultiplayer : 0));
            string temp = path + ".new";
            ReplayWriter.WriteAll(temp, updated, frames, flags);
            reader.Dispose();
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _reader.Dispose();
        _stream.Dispose();
    }

    #endregion
}
