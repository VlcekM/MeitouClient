namespace Meitou.Game.Host;

/// <summary>
/// Writes the player's screenshots on a worker, so the frame waits only for the picture's readback and not for its PNG encoding (0.7 s and more at
/// 3840 x 2160). One picture at a time, in the order they were taken: <see cref="GameScreenshots.Save(string, Action{string})"/> picks a name no
/// earlier picture has. Called from the thread that draws; <see cref="Finish"/> when the game ends.
/// </summary>
sealed class ScreenshotWriter(string root)
{
    /// <summary>
    /// Pixels held for pictures not yet written, at most: eight pictures of 3840 x 2160. Past it the frame waits for the oldest.
    /// </summary>
    const long MaxWaitingBytes = 256L << 20;

    /// <summary>
    /// The pictures not yet written, oldest first, with their size in bytes.
    /// </summary>
    readonly Queue<(Task Write, long Bytes)> _waiting = new();

    /// <summary>
    /// The sizes in <see cref="_waiting"/>, summed.
    /// </summary>
    long _waitingBytes;

    /// <summary>
    /// The last picture handed over, which the next one is written after.
    /// </summary>
    Task _last = Task.CompletedTask;

    /// <summary>
    /// Hands over RGBA8 <paramref name="pixels"/> (rows from the top), which nothing may change afterwards; <paramref name="note"/> ends the log's
    /// line.
    /// </summary>
    public void Save(int width, int height, byte[] pixels, string note = "")
    {
        MakeRoom(pixels.LongLength);

        _last = _last.ContinueWith(_ => Write(width, height, pixels, note), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        _waiting.Enqueue((_last, pixels.LongLength));
        _waitingBytes += pixels.LongLength;
    }

    /// <summary>
    /// Waits until every picture is on disk.
    /// </summary>
    public void Finish()
    {
        while (_waiting.Count > 0) WaitForOldest();
    }

    /// <summary>
    /// Forgets the pictures already written, then waits for the oldest while <paramref name="bytes"/> more would pass <see cref="MaxWaitingBytes"/>.
    /// A picture larger than that waits for all of them.
    /// </summary>
    void MakeRoom(long bytes)
    {
        while (_waiting.TryPeek(out var oldest) && (oldest.Write.IsCompleted || _waitingBytes + bytes > MaxWaitingBytes)) WaitForOldest();
    }

    /// <summary>
    /// Waits for the oldest picture and forgets it.
    /// </summary>
    void WaitForOldest()
    {
        var (write, bytes) = _waiting.Dequeue();
        write.Wait();
        _waitingBytes -= bytes;
    }

    /// <summary>
    /// On the worker: writes one picture and logs its path. A failure is logged; it never reaches the frame or the next picture.
    /// </summary>
    void Write(int width, int height, byte[] pixels, string note)
    {
        try
        {
            if (GameScreenshots.Save(root, file => GameScreenshots.WritePng(file, width, height, pixels)) is { } saved)
                Console.WriteLine($"saved     {saved}{note}");
        }
        catch (Exception e)
        {
            Console.WriteLine($"shot      failed: {e.Message}");
        }
    }
}
