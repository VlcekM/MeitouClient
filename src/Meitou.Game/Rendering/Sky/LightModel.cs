using System.Numerics;

namespace Meitou.Game.Rendering.Sky;

/// <summary>
/// How the world's lights are summed and how bright their highlights are (docs/formats/lighting.md "Light model"): the <c>pbrspec</c> and
/// <c>linear</c> switches, read by <c>kenshiLight</c> and <c>lampLight</c> through <c>uLightModel</c> (<see cref="Uniform"/>).
/// </summary>
public static class LightModel
{
    #region Constants

    /// <summary>
    /// The factor the game's sun and lamp specular lacks against its own diffuse, π³/4 (lightingFunctions.hlsl <c>CalcPunctualLight</c>: the diffuse
    /// is π N·L C, the specular C · GGX_OPT3 / π, and OPT3 leaves out the microfacet denominator's 1/4; KenshiNative <c>KN_PBR_PUNCTUAL_NORM</c>).
    /// </summary>
    public const float SpecularNormalisation = 7.7515691f;

    /// <summary>
    /// The lamps' response in linear lighting: a lamp's fraction of its light (N·L times attenuation, cone and visibility) is raised to it, so one
    /// lamp shows as the game shows it while lamps still add as light (KenshiNative's fit to the game's gamma lamps, <c>KN_LIGHT2.y</c>).
    /// </summary>
    public const float LampResponse = 2.08f;

    #endregion

    #region Switches

    /// <summary>
    /// The <c>pbrspec</c> switch: the sun's and lamps' specular times <see cref="SpecularNormalisation"/>.
    /// </summary>
    public static bool NormalisedSpecular { get; set; } = true;

    /// <summary>
    /// The <c>linear</c> switch: the game's composition of sun and sky is kept and stored as light, and the lamps add to it as light.
    /// </summary>
    public static bool Linear { get; set; } = true;

    /// <summary>
    /// Whether the lamps' linear light is written apart (<c>lampLightOut</c>, <see cref="Post.LinearLightPass"/>): set by the frame from the opaque scene's
    /// start to the pass that adds it, while the scene's passes have its target.
    /// </summary>
    public static bool Apart { get; set; }

    /// <summary>
    /// <c>uLightModel</c>: x 1 for the normalised specular, y 1 for linear lighting, z <see cref="LampResponse"/> (0: untuned), w 1 while the lamps
    /// are written apart (<see cref="Apart"/>). All zero, what a renderer that never publishes it reads, is the game's lighting.
    /// </summary>
    public static Vector4 Uniform => new(NormalisedSpecular ? 1f : 0f, Linear ? 1f : 0f, LampResponse, Linear && Apart ? 1f : 0f);

    #endregion
}
