using Meitou.Data.Characters;

namespace Meitou.Simulation;

/// <summary>
/// What one layer of look bulges does to a character, for diagnostics (<see cref="CharacterCold.LookBulgeLayers"/>): the mod that owns it, how
/// many bulges it holds, its strength, and whether it is drawn (not when its mod has faulted or its strength is 0).
/// </summary>
public readonly record struct LookBulgeLayer(string Mod, int Bulges, float Strength, bool Drawn);

/// <summary>
/// A code mod's own layer of look bulges (docs/modding.md "Look bulges"), only from <c>ModContext.AddLookBulges</c>: the mod's systems set each
/// character's list and strength on it, and the drawn look combines every mod's layer in load order, so two mods never undo each other's.
/// </summary>
public sealed class ModLookBulges
{
    #region Registration

    /// <summary>
    /// Every layer the registry has taken, by <see cref="Order"/>.
    /// </summary>
    static readonly List<ModLookBulges> TakenLayers = [];

    /// <summary>
    /// Makes a layer for the mod <paramref name="mod"/>, used once the registry has taken it (<see cref="Take"/>).
    /// </summary>
    internal ModLookBulges(string mod) => Mod = mod;

    /// <summary>
    /// The id of the mod that owns the layer.
    /// </summary>
    public string Mod { get; }

    /// <summary>
    /// The layer's place among all mods' layers (load order); -1 until the registry takes it, when it sets and reads nothing.
    /// </summary>
    public int Order { get; private set; } = -1;

    /// <summary>
    /// Bumps whenever any layer flips <see cref="HideableInEditor"/> so cached drawn appearances refresh.
    /// </summary>
    static int s_hideableVersion;

    /// <summary>
    /// Current revision of <see cref="HideableInEditor"/> across all layers.
    /// </summary>
    internal static int HideableVersion => Volatile.Read(ref s_hideableVersion);

    /// <summary>
    /// How many steps from 0 to 1 a strength is rounded to (8: eighths), so a growing strength rebuilds the look only at each step; 0, the default:
    /// not rounded. Set it before the layer's first strength.
    /// </summary>
    public int Steps
    {
        get;
        set => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Steps is 0 or more.");
    }

    /// <summary>
    /// Whether the character editor offers a built-in preview toggle beside CLOTHES that can hide this layer while editing (default
    /// <see langword="false"/>). Set in <c>Initialize</c> right after <c>AddLookBulges</c>. Preview only: toggling never saves or alters the world,
    /// layers left false always remain visible, and when no drawn layer on the shown character sets this flag the button stays hidden.
    /// </summary>
    public bool HideableInEditor
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Interlocked.Increment(ref s_hideableVersion);
        }
    }

    /// <summary>
    /// Gives the layer the next place, once; the registry calls it as it commits each mod's registrations in load order.
    /// </summary>
    internal void Take()
    {
        lock (TakenLayers)
        {
            if (Order >= 0) return;

            Order = TakenLayers.Count;
            TakenLayers.Add(this);
        }
    }

    /// <summary>
    /// The mod owning the layer at <paramref name="order"/>; empty for an unknown place.
    /// </summary>
    internal static string ModAt(int order)
    {
        lock (TakenLayers)
        {
            return (uint)order < (uint)TakenLayers.Count ? TakenLayers[order].Mod : "";
        }
    }

    /// <summary>
    /// Whether the layer at <paramref name="order"/> has <see cref="HideableInEditor"/> set.
    /// </summary>
    internal static bool IsHideableAt(int order)
    {
        lock (TakenLayers)
        {
            return (uint)order < (uint)TakenLayers.Count && TakenLayers[order].HideableInEditor;
        }
    }

    #endregion

    #region Per character

    /// <summary>
    /// The mods already warned about a bulge they set that can move nothing.
    /// </summary>
    static readonly HashSet<string> WarnedMods = [];

    /// <summary>
    /// Replaces this layer's bulges on <paramref name="cold"/> with a copy of <paramref name="bulges"/> (null or empty takes the layer off, its
    /// strength too). Serial phases only; display only, neither hashed nor saved, so the mod sets them again after a load. A bulge without a bone
    /// throws; one that can move nothing (<see cref="LookBulge.Problem"/>) is left out and logged once for the mod.
    /// </summary>
    public void Set(CharacterCold cold, IReadOnlyList<LookBulge>? bulges)
    {
        ArgumentNullException.ThrowIfNull(cold);
        if (bulges is not null)
        {
            foreach (var bulge in bulges)
                if (bulge.Bone is null) throw new ArgumentException("A look bulge needs a bone.", nameof(bulges));
        }

        if (Order >= 0) cold.SetBulges(Order, Valid(bulges));
    }

    /// <summary>
    /// Sets how strongly this layer's bulges push on <paramref name="cold"/>: each push is multiplied by it (1, the default, as set; 0 draws none;
    /// negative turns each push around), rounded to <see cref="Steps"/>. Serial phases only; nothing when the strength is the same already.
    /// </summary>
    public void SetStrength(CharacterCold cold, float strength)
    {
        ArgumentNullException.ThrowIfNull(cold);
        if (!float.IsFinite(strength)) throw new ArgumentOutOfRangeException(nameof(strength), strength, "A strength is a finite number.");

        if (Order >= 0) cold.SetBulgeStrength(Order, Stepped(strength));
    }

    /// <summary>
    /// Takes this layer's bulges and strength off <paramref name="cold"/>.
    /// </summary>
    public void Clear(CharacterCold cold) => Set(cold, null);

    /// <summary>
    /// This layer's bulges on <paramref name="cold"/>, without the other mods'; empty for none or a layer not taken.
    /// </summary>
    public IReadOnlyList<LookBulge> Of(CharacterCold cold) => Order < 0 ? [] : cold.BulgesOf(Order);

    /// <summary>
    /// This layer's strength on <paramref name="cold"/> (1 when never set or the layer is not taken).
    /// </summary>
    public float StrengthOf(CharacterCold cold) => Order < 0 ? 1 : cold.BulgeStrengthOf(Order);

    /// <summary>
    /// <paramref name="strength"/> rounded to <see cref="Steps"/> (unrounded with none).
    /// </summary>
    float Stepped(float strength) => Steps == 0 ? strength : MathF.Round(strength * Steps) / Steps;

    /// <summary>
    /// <paramref name="bulges"/> without those that can move nothing, each such mod warned once.
    /// </summary>
    IReadOnlyList<LookBulge>? Valid(IReadOnlyList<LookBulge>? bulges)
    {
        if (bulges is null) return null;

        List<LookBulge>? kept = null;
        for (int i = 0; i < bulges.Count; i++)
        {
            if (bulges[i].Problem() is not { } problem)
            {
                kept?.Add(bulges[i]);
                continue;
            }

            kept ??= [.. bulges.Take(i)];
            Warn(problem);
        }

        return kept ?? bulges;
    }

    /// <summary>
    /// Logs, once for this layer's mod, that a bulge was left out for <paramref name="problem"/>.
    /// </summary>
    void Warn(string problem)
    {
        lock (WarnedMods)
        {
            if (!WarnedMods.Add(Mod)) return;
        }

        Console.Error.WriteLine($"mod       {Mod}: a look bulge was left out because {problem} (logged once)");
    }

    #endregion
}
