using System.Collections.Concurrent;
using Meitou.Data.Textures;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Whether a cut-out texture's alpha is a binary mask, whose coarser levels are the share of it covered: at least half the texels of its first level
/// no larger than <see cref="LargestSide"/> on a side are at an end of the range (<see cref="LowEnd"/> or below, <see cref="HighEnd"/> or above;
/// KenshiNative's census of the foliage masks). A mask that is not (most texels between, near its cut) averages to a uniform grey and is no
/// coverage. Measured once per file on a worker thread.
/// </summary>
static class AlphaBinary
{
    /// <summary>
    /// The alpha at and below which a texel counts as empty, of 255.
    /// </summary>
    const int LowEnd = 13;

    /// <summary>
    /// The alpha at and above which a texel counts as covered, of 255.
    /// </summary>
    const int HighEnd = 242;

    /// <summary>
    /// The side the level measured may have at most (a larger file is measured at the first level that fits).
    /// </summary>
    const int LargestSide = 1024;

    /// <summary>
    /// Each file's answer by its path, worked out on a worker thread.
    /// </summary>
    static readonly ConcurrentDictionary<string, Task<bool>> Answers = new();

    /// <summary>
    /// Whether the texture at <paramref name="path"/> is a binary mask: false until its measure is done, and for a file that is no DDS or cannot be
    /// read.
    /// </summary>
    public static bool Of(string path)
    {
        var answer = Answers.GetOrAdd(path, p => Task.Run(() => Measure(p)));
        return answer.IsCompletedSuccessfully && answer.Result;
    }

    /// <summary>
    /// The measure of one file (<see cref="Of"/>).
    /// </summary>
    static bool Measure(string path)
    {
        try
        {
            var dds = DdsReader.ReadFile(path);
            int level = 0;
            while (level + 1 < dds.MipCount && (dds.Surface(0, level).Width > LargestSide || dds.Surface(0, level).Height > LargestSide)) level++;

            byte[] pixels = DdsDecoder.Decode(dds, 0, level).Pixels;
            long texels = 0, ends = 0;
            for (int i = 3; i < pixels.Length; i += 4)
            {
                texels++;
                if (pixels[i] <= LowEnd || pixels[i] >= HighEnd) ends++;
            }

            return texels > 0 && ends * 2 >= texels;
        }
        catch (Exception e) when (e is IOException or DdsFormatException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
