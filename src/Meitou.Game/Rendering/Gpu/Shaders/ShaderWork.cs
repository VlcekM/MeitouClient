namespace Meitou.Game.Rendering.Gpu.Shaders;

/// <summary>
/// The shader work the run has done, counted from any thread, for the loading screen (it names the shaders while they go on): the stages compiled
/// from source (not in the disk cache) and the Vulkan pipelines made.
/// </summary>
static class ShaderWork
{
    /// <summary>
    /// The stages compiled from source so far.
    /// </summary>
    static long s_compiled;

    /// <summary>
    /// The pipelines made so far.
    /// </summary>
    static long s_pipelines;

    /// <summary>
    /// The stages compiled and the pipelines made so far, together: a change between two frames means a frame made shaders.
    /// </summary>
    public static long Total => Interlocked.Read(ref s_compiled) + Interlocked.Read(ref s_pipelines);

    /// <summary>
    /// A stage was compiled from source.
    /// </summary>
    internal static void CountCompile() => Interlocked.Increment(ref s_compiled);

    /// <summary>
    /// A pipeline was made.
    /// </summary>
    internal static void CountPipeline() => Interlocked.Increment(ref s_pipelines);

    /// <summary>
    /// The file in the shader cache's folder naming the build whose warm-up last ran to its end: absent or another build's, the first frames
    /// compile the shaders (a first start, an update).
    /// </summary>
    static string PrimedFile => Path.Combine(ShaderCache.DefaultDirectory, "primed");

    /// <summary>
    /// This build (the game assembly's module id: any change of its code gives another).
    /// </summary>
    static string BuildId => typeof(ShaderWork).Assembly.ManifestModule.ModuleVersionId.ToString();

    /// <summary>
    /// Whether this build's warm-up ran to its end before: its shaders are in the cache (false where the file cannot be read).
    /// </summary>
    public static bool Primed
    {
        get
        {
            try
            {
                return File.Exists(PrimedFile) && File.ReadAllText(PrimedFile) == BuildId;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// This build's warm-up ran to its end: <see cref="Primed"/> from now on (nothing where the folder cannot be written).
    /// </summary>
    public static void MarkPrimed()
    {
        try
        {
            Directory.CreateDirectory(ShaderCache.DefaultDirectory);
            File.WriteAllText(PrimedFile, BuildId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
