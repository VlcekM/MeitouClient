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
            (_entries, _keyframes) = ReadIndex(_stream, _reader);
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
    /// Reads the frame table and keyframe index arrays from the footer, validating counts against remaining stream length.
    /// </summary>
    static (Entry[] Entries, int[] Keyframes) ReadIndex(FileStream stream, BinaryReader reader)
    {
        const int entryBytes = 8 + 8 + 8 + 1;
        int count = reader.ReadInt32();
        if (count < 0 || (long)count * entryBytes > stream.Length - stream.Position)
            throw new InvalidDataException($"Invalid replay frame index count: {count}");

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
        if (keyCount < 0 || keyCount > count || (long)keyCount * sizeof(int) > stream.Length - stream.Position)
            throw new InvalidDataException($"Invalid replay keyframe index count: {keyCount}");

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
        if (e.Offset < ReplayFormat.HeaderBytes || e.Offset + 4 + 8 + 8 + 1 > _stream.Length)
            throw new InvalidDataException($"Replay frame {index} offset is out of range.");

        _stream.Seek(e.Offset, SeekOrigin.Begin);
        int length = _reader.ReadInt32();
        _stream.Seek(8 + 8 + 1, SeekOrigin.Current);
        if (length < 0 || length > _stream.Length - _stream.Position)
            throw new InvalidDataException($"Replay frame {index} length {length} is out of range.");

        byte[] payload = _reader.ReadBytes(length);
        if (payload.Length != length)
            throw new EndOfStreamException($"Replay frame {index} payload truncated.");

        return payload;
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
    /// Updates the display name stored inside a <c>.mrep</c> file's footer by streaming frame bytes directly to a temp file (O(1) RAM) and replacing
    /// the original atomically.
    /// </summary>
    public static bool TryUpdateName(string path, string newName)
    {
        string temp = path + ".new";
        try
        {
            RewriteWithName(path, temp, newName);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            TryDeleteTemp(temp);
            return false;
        }
    }

    /// <summary>
    /// Streams <paramref name="sourcePath"/> to <paramref name="tempPath"/> with an updated <see cref="ReplayMetadata.Name"/>.
    /// </summary>
    static void RewriteWithName(string sourcePath, string tempPath, string newName)
    {
        using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        using var srcReader = new BinaryReader(src, Encoding.UTF8, leaveOpen: true);
        if (!ReadHeader(src, srcReader, out ushort flags, out long footerOffset))
            throw new InvalidDataException($"Not a valid Meitou replay file: {sourcePath}");

        if (footerOffset >= ReplayFormat.HeaderBytes && footerOffset < src.Length)
        {
            src.Seek(footerOffset, SeekOrigin.Begin);
            int oldJsonLen = srcReader.ReadInt32();
            if (oldJsonLen <= 0 || oldJsonLen > 4 * 1024 * 1024 || src.Position + oldJsonLen > src.Length)
                throw new InvalidDataException($"Invalid metadata length in replay: {sourcePath}");

            byte[] oldJson = srcReader.ReadBytes(oldJsonLen);
            var meta = JsonSerializer.Deserialize<ReplayMetadata>(oldJson, ReplayFormat.JsonOptions)
                ?? new ReplayMetadata { Name = System.IO.Path.GetFileNameWithoutExtension(sourcePath) };
            long indexOffset = src.Position;

            using var dst = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
            src.Seek(0, SeekOrigin.Begin);
            CopyExact(src, dst, footerOffset);

            byte[] newJson = JsonSerializer.SerializeToUtf8Bytes(meta with { Name = newName }, ReplayFormat.JsonOptions);
            using var dstWriter = new BinaryWriter(dst, Encoding.UTF8, leaveOpen: true);
            dstWriter.Write(newJson.Length);
            dstWriter.Write(newJson);
            dstWriter.Flush();

            src.Seek(indexOffset, SeekOrigin.Begin);
            src.CopyTo(dst);
            return;
        }

        // Unfinalized file: stream frames one by one into a finalized temp file.
        src.Dispose();
        using var reader = Open(sourcePath);
        var updated = reader.Metadata with { Name = newName };
        using var writer = new ReplayWriter(tempPath, flags);
        for (int i = 0; i < reader.FrameCount; i++)
        {
            var info = reader.FrameAt(i);
            writer.WriteFrame(info.Tick, info.GameSeconds, info.IsKeyframe, reader.ReadPayload(i));
        }

        writer.Finish(updated);
    }

    /// <summary>
    /// Copies exactly <paramref name="count"/> bytes from <paramref name="src"/> to <paramref name="dst"/> using a fixed 64 KB buffer.
    /// </summary>
    static void CopyExact(Stream src, Stream dst, long count)
    {
        byte[] buf = new byte[64 * 1024];
        long remaining = count;
        while (remaining > 0)
        {
            int take = (int)Math.Min(buf.Length, remaining);
            int read = src.Read(buf, 0, take);
            if (read <= 0) throw new EndOfStreamException("Unexpected end of replay stream.");

            dst.Write(buf, 0, read);
            remaining -= read;
        }
    }

    /// <summary>
    /// Best-effort cleanup of a temporary rewrite file after a failed rename.
    /// </summary>
    static void TryDeleteTemp(string temp)
    {
        try
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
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
