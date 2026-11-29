namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// The renderers' warning lists, which decode workers and the render thread both write: every access takes the list's own lock.
/// </summary>
static class WarningLines
{
    /// <summary>
    /// Adds <paramref name="line"/> to <paramref name="list"/> under the list's lock.
    /// </summary>
    public static void Add(List<string> list, string line)
    {
        lock (list) list.Add(line);
    }

    /// <summary>
    /// The lines of <paramref name="list"/>, copied and cleared under its lock, so a worker adding one meanwhile neither throws nor is lost.
    /// </summary>
    public static string[] Drain(List<string> list)
    {
        lock (list)
        {
            var lines = list.ToArray();
            list.Clear();
            return lines;
        }
    }
}
