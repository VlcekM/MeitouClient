namespace Meitou.Data.Save;

/// <summary>
/// Shares a single write buffer across a save's thousands of sequential record files. Each file closes before the next one opens.
/// </summary>
sealed class SaveFileOutput : Stream
{
    /// <summary>
    /// Small writes from the record writer, drained before switching files.
    /// </summary>
    readonly byte[] _buffer = new byte[SaveFile.WriteBufferSize];

    /// <summary>
    /// Occupied prefix of the buffer.
    /// </summary>
    int _used;

    /// <summary>
    /// The current unbuffered destination during a synchronous write.
    /// </summary>
    FileStream? _file;

    /// <summary>
    /// Opens one destination and discards buffered data if the write fails.
    /// </summary>
    internal void WriteFile(SaveFile file, string path)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 1);
        _file = stream;
        try
        {
            file.Write(this);
            Flush();
        }
        finally
        {
            _used = 0;
            _file = null;
        }
    }

    /// <summary>
    /// Drains the prefix to the current file.
    /// </summary>
    public override void Flush()
    {
        if (_used == 0) return;

        _file!.Write(_buffer, 0, _used);
        _used = 0;
    }

    /// <summary>
    /// Appends a byte, including the record writer's individual booleans.
    /// </summary>
    public override void WriteByte(byte value)
    {
        if (_used == _buffer.Length) Flush();
        _buffer[_used++] = value;
    }

    /// <summary>
    /// Buffers small writes and sends blocks of at least a full buffer directly to the file.
    /// </summary>
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length > _buffer.Length - _used) Flush();
        if (buffer.Length >= _buffer.Length)
        {
            _file!.Write(buffer);
            return;
        }

        buffer.CopyTo(_buffer.AsSpan(_used));
        _used += buffer.Length;
    }

    /// <summary>
    /// Writes a slice of a byte array.
    /// </summary>
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    /// <summary>
    /// The record writer only writes.
    /// </summary>
    public override bool CanRead => false;

    /// <summary>
    /// The record writer emits the saved sizes directly, so it never seeks.
    /// </summary>
    public override bool CanSeek => false;

    /// <summary>
    /// The destination is available during a file write.
    /// </summary>
    public override bool CanWrite => _file is not null;

    /// <summary>
    /// Length is unavailable on this sequential stream.
    /// </summary>
    public override long Length => throw new NotSupportedException();

    /// <summary>
    /// Position is unavailable on this sequential stream.
    /// </summary>
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>
    /// Reading is unsupported.
    /// </summary>
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>
    /// Seeking is unsupported.
    /// </summary>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <summary>
    /// Resizing is unsupported.
    /// </summary>
    public override void SetLength(long value) => throw new NotSupportedException();
}
