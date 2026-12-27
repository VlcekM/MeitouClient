namespace Meitou.Services;

/// <summary>
/// Bounds attachment storage for the single service process that owns the volume. Submitted reports keep their issue links.
/// </summary>
sealed class FeedbackFiles(string root)
{
    /// <summary>
    /// Total allowance for existing attachments and writes in progress.
    /// </summary>
    const long Capacity = 32L << 30;

    /// <summary>
    /// Serializes reservations, file replacement and deletion, never network reads.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// One writer per attachment. A deletion cancels the writer's right to publish.
    /// </summary>
    readonly Dictionary<string, bool> _writing = [];

    /// <summary>
    /// Bytes in use, including reservations and files left on disk across restarts.
    /// </summary>
    long _used = InitialSize(root);

    /// <summary>
    /// Reserves enough space for the temporary copy and releases it on every exit.
    /// </summary>
    public async Task<(long Size, (int Status, string Error)? Error)> Upload(string token, string name, HttpRequest request, long max)
    {
        string folder = Path.Combine(root, token);
        string path = Path.Combine(folder, name);
        long reserved = request.ContentLength ?? max;
        lock (_gate)
        {
            if (reserved > Capacity - _used) return (0, (507, "attachment storage full"));
            if (!_writing.TryAdd(path, true)) return (0, (409, "upload already in progress"));

            _used += reserved;
        }

        string part = Path.Combine(root, $"{token}-{name}.part");
        try
        {
            Directory.CreateDirectory(root);
            long size = await Copy(request, part, reserved);
            if (size == 0) return (0, (400, "empty upload"));
            if (size > reserved) return (0, (413, "upload too large"));

            return Publish(part, path, size) ? (size, null) : (0, (404, "no such form"));
        }
        finally
        {
            lock (_gate)
            {
                _writing.Remove(path);
                if (File.Exists(part)) File.Delete(part);

                _used -= reserved;
            }
        }
    }

    /// <summary>
    /// Replaces the attachment only if the form survived the upload.
    /// </summary>
    bool Publish(string part, string path, long size)
    {
        lock (_gate)
        {
            if (!_writing[path]) return false;

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            long previous = File.Exists(path) ? new FileInfo(path).Length : 0;
            File.Move(part, path, overwrite: true);
            _used += size - previous;

            return true;
        }
    }

    /// <summary>
    /// Copies at most the reserved number of bytes, returning a larger count if the request exceeds it.
    /// </summary>
    static async Task<long> Copy(HttpRequest request, string part, long reserved)
    {
        await using var file = File.Create(part);
        var buffer = new byte[81920];
        long size = 0;
        int read;
        while ((read = await request.Body.ReadAsync(buffer, request.HttpContext.RequestAborted)) > 0)
        {
            size += read;
            if (size > reserved) break;

            await file.WriteAsync(buffer.AsMemory(0, read), request.HttpContext.RequestAborted);
        }

        return size;
    }

    /// <summary>
    /// Frees the bytes of a removed form. Temporary copies are already counted by their reservations.
    /// </summary>
    public void Delete(string token)
    {
        string folder = Path.Combine(root, token);
        lock (_gate)
        {
            foreach (string path in _writing.Keys)
            {
                if (Path.GetDirectoryName(path) == folder) _writing[path] = false;
            }

            if (!Directory.Exists(folder)) return;

            long size = SizeOf(folder);
            Directory.Delete(folder, recursive: true);
            _used -= size;
        }
    }

    /// <summary>
    /// Clears interrupted writes from the previous process before measuring the volume.
    /// </summary>
    static long InitialSize(string folder)
    {
        if (!Directory.Exists(folder)) return 0;

        foreach (string part in Directory.EnumerateFiles(folder, "*.part"))
        {
            string name = Path.GetFileName(part);
            if (name.Length > 33 && name[32] == '-' && Feedback.ValidToken(name[..32])) File.Delete(part);
        }

        return SizeOf(folder);
    }

    /// <summary>
    /// The total size of files in the tree.
    /// </summary>
    static long SizeOf(string folder) => Directory.Exists(folder)
        ? new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length)
        : 0;
}
