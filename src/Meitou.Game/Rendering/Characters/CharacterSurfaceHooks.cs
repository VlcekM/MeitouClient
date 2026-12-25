using System.Numerics;
using System.Text;
using Meitou.Content;
using Meitou.Data.Characters;
using Meitou.Simulation;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// The code mods' hooks into the characters' colour program (docs/modding.md "Character surface hooks"). A mod's <c>meitou.json</c> names a GLSL
/// file defining <c>void hookSurface(inout vec3 albedo, inout float gloss, inout float metal, inout float alpha, vec2 uv, vec4 meshColour,
/// vec3 bind)</c>; the game pastes the files into <see cref="CharacterShaders.FragmentBody"/> once, before a character program is compiled, and
/// runs a hook on the parts its mod marks (<see cref="Mark"/>): their material record carries the hook's number. A part marked as an overlay is
/// drawn by the blended see-through pass alone, over what lies under it by the hook's <c>alpha</c>, and left out of the depth, shadow, motion,
/// prepass and visibility-buffer passes. Without an installed hook the programs are the game's own, character for character.
/// </summary>
static class CharacterSurfaceHooks
{
    /// <summary>
    /// The most hooks the programs hold (the material record keeps the hook's number in 8 bits of <c>vestCount</c>).
    /// </summary>
    public const int MaxHooks = 32;

    /// <summary>
    /// The material record's <c>vestCount</c> bits: the hook's number + 1 from bit 8, and the overlay bit (its vest layers use bits 0 to 2).
    /// </summary>
    public const uint HookShift = 8, HookMask = 255, Overlay = 1u << 16;

    /// <summary>
    /// One installed hook: the mod and its GLSL with its names made its own.
    /// </summary>
    internal sealed record Hook(string ModId, string Text, int Index);

    /// <summary>
    /// A hook to install: the mod, its manifest's declaration and its file's text.
    /// </summary>
    internal readonly record struct Source(string ModId, CodeModCharacterSurface Declared, string Text);

    /// <summary>
    /// What a mod marks: which parts its hook runs on, and whether they are overlays.
    /// </summary>
    sealed record Rule(Hook Hook, Func<CharacterSurfaceAsk, bool> Applies, bool Overlay);

    /// <summary>
    /// The installed hooks, in install order (a hook's <see cref="Hook.Index"/> is its place here).
    /// </summary>
    static Hook[] s_hooks = [];

    /// <summary>
    /// The mods' marks in registration order; replaced whole under <see cref="RulesLock"/>, so a worker reads it without the lock.
    /// </summary>
    static Rule[] s_rules = [];

    /// <summary>
    /// The mods' values by hook, character and slot (<see cref="SetValue"/>); written on the game's thread, read once a frame there.
    /// </summary>
    static readonly Dictionary<(int Hook, CharacterId Character, AttachSlot Slot), Vector4> CharacterValues = [];

    /// <summary>
    /// Whether the colour program's text has taken the hooks (<see cref="Block"/>): none can be installed after.
    /// </summary>
    static bool s_applied;

    /// <summary>
    /// Serialises the writers of <see cref="s_rules"/>.
    /// </summary>
    static readonly Lock RulesLock = new();

    /// <summary>
    /// The hooks in the programs.
    /// </summary>
    internal static IReadOnlyList<Hook> Installed => s_hooks;

    /// <summary>
    /// The hook of a mod, or null when it has none in the programs.
    /// </summary>
    internal static Hook? Of(string modId) => s_hooks.FirstOrDefault(h => h.ModId == modId);

    /// <summary>
    /// Installs the mods' hooks, once, before a character program is compiled: each file checked and its names made its own
    /// (<see cref="LightingHookFile.ParseSurface"/>), and the hooks together compiled in a scratch program; one that fails is left out and its
    /// reason returned for the log.
    /// </summary>
    internal static List<(string ModId, string Reason)> Install(IReadOnlyList<Source> sources)
    {
        var refused = new List<(string, string)>();
        if (s_applied)
        {
            refused.AddRange(sources.Select(s => (s.ModId, "the character shaders are made already")));
            return refused;
        }

        var hooks = new List<Hook>();
        foreach (var source in sources)
        {
            if (hooks.Count >= MaxHooks)
            {
                refused.Add((source.ModId, $"at most {MaxHooks} character surface hooks"));
                continue;
            }

            string? text = LightingHookFile.ParseSurface(source.Text, hooks.Count, out string? reason);
            var hook = text is null ? null : new Hook(source.ModId, text, hooks.Count);
            reason ??= hook is null ? null : CompileProblem([.. hooks, hook]);
            if (hook is null || reason is not null)
            {
                refused.Add((source.ModId, reason ?? "it holds no hook"));
                continue;
            }

            hooks.Add(hook);
        }
        s_hooks = [.. hooks];
        return refused;
    }

    /// <summary>
    /// Has <paramref name="hook"/> run on the parts <paramref name="applies"/> accepts, as overlays when <paramref name="overlay"/>. Asked when a
    /// part's material is made (a look built, its meshes loaded), so a look built before stays as it is until it is built again.
    /// </summary>
    internal static void Mark(Hook hook, Func<CharacterSurfaceAsk, bool> applies, bool overlay)
    {
        lock (RulesLock) s_rules = [.. s_rules, new Rule(hook, applies, overlay)];
    }

    /// <summary>
    /// The four numbers <paramref name="hook"/> reads on the parts <paramref name="character"/> wears in <paramref name="slot"/>; zero drops them.
    /// A value that is not finite is taken as zero.
    /// </summary>
    internal static void SetValue(Hook hook, CharacterId character, AttachSlot slot, Vector4 value)
    {
        var key = (hook.Index, character, slot);
        if (value == default || !float.IsFinite(value.X + value.Y + value.Z + value.W)) CharacterValues.Remove(key);
        else CharacterValues[key] = value;
    }

    /// <summary>
    /// Drops every value (a new world: its characters may have the old ones' ids).
    /// </summary>
    internal static void ClearValues() => CharacterValues.Clear();

    /// <summary>
    /// Every value set, for the frame's characters.
    /// </summary>
    internal static IReadOnlyDictionary<(int Hook, CharacterId Character, AttachSlot Slot), Vector4> Values => CharacterValues;

    /// <summary>
    /// Drops every mark of a mod (it faulted, or was stopped).
    /// </summary>
    internal static void Unmark(string modId)
    {
        lock (RulesLock) s_rules = [.. s_rules.Where(r => r.Hook.ModId != modId)];
        if (Of(modId) is { } hook)
            foreach (var key in CharacterValues.Keys.Where(k => k.Hook == hook.Index).ToList()) CharacterValues.Remove(key);
    }

    /// <summary>
    /// The hook and overlay a part's material takes: the first mark (in registration order) that accepts it. A mark that throws is skipped.
    /// </summary>
    internal static void Apply(PartMaterial material, CharacterAppearance look, CharacterPart part, string meshPath)
    {
        var rules = s_rules;
        if (rules.Length == 0) return;

        var ask = new CharacterSurfaceAsk(look, part, meshPath);
        foreach (var rule in rules)
        {
            bool applies;
            try
            {
                applies = rule.Applies(ask);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"mod       {rule.Hook.ModId}: character surface mark failed: {e.GetBaseException().Message}");
                continue;
            }

            if (!applies) continue;
            material.SurfaceHook = rule.Hook.Index + 1;
            material.Overlay = rule.Overlay;
            return;
        }
    }

    /// <summary>
    /// The hooks' file-scope text for the colour program; empty without a hook. Reading it fixes the hooks: none can be installed after.
    /// </summary>
    internal static string Block()
    {
        s_applied = true;
        if (s_hooks.Length == 0) return "";

        var block = new StringBuilder("// The code mods' character surface hooks (CharacterSurfaceHooks).\n")
            .Append(ValueGlobal)
            .Append(EmissiveGlobal);
        foreach (var hook in s_hooks) block.Append(hook.Text).Append('\n');
        return block.ToString();
    }

    /// <summary>
    /// The global a hook reads its mod's value from (<see cref="SetValue"/>).
    /// </summary>
    const string ValueGlobal = "#define MEITOU_CHARACTER_VALUE 1\nvec4 meitouCharacterValue = vec4(0.0);\n";

    /// <summary>
    /// The global a hook writes self-lit HDR colour to (added after lighting, before fog; not on icons).
    /// </summary>
    const string EmissiveGlobal = "#define MEITOU_CHARACTER_EMISSIVE 1\nvec3 meitouCharacterEmissive = vec3(0.0);\n";

    /// <summary>
    /// The vertex program's output of the value, the colour program's input of it and the vertex step (the instance's last-frame matrix rows
    /// carry it in their w, which the motion vectors do not read; the body's fourth carries its hidden regions, so its vertices read 0 there); all empty
    /// without a hook.
    /// </summary>
    internal static string VertexOut() => s_hooks.Length == 0 ? "" : "flat out vec4 vSurfaceValue;";

    /// <inheritdoc cref="VertexOut"/>
    internal static string FragmentIn() => s_hooks.Length == 0 ? "" : "flat in vec4 vSurfaceValue;";

    /// <inheritdoc cref="VertexOut"/>
    internal static string VertexStep() => s_hooks.Length == 0 ? "" : "vSurfaceValue = vec4(aPrev0.w, aPrev1.w, aPrev2.w, bodyVertex ? 0.0 : aPrev3.w);";

    /// <summary>
    /// The colour program's call of the hooks: the part's hook by its material's number; empty without a hook.
    /// </summary>
    internal static string Call()
    {
        if (s_hooks.Length == 0) return "";

        var call = new StringBuilder("meitouCharacterValue = vSurfaceValue;\n            meitouCharacterEmissive = vec3(0.0);\n            uint surfaceHook = (m.vestCount >> ").Append(HookShift).Append("u) & ").Append(HookMask).Append("u;\n");
        foreach (var hook in s_hooks)
        {
            call.Append("            if (surfaceHook == ").Append(hook.Index + 1).Append("u) ")
                .Append(SurfaceName(hook.Index))
                .Append("(albedo, gloss, metal, surfaceAlpha, uv, vMeshColour, vBind);\n");
        }

        return call.ToString();
    }

    /// <summary>
    /// The colour program's addition of a hook's emissive light after lighting (not on icons); empty without a hook.
    /// </summary>
    internal static string EmissiveCall() => s_hooks.Length == 0 ? "" : "if (!icon) colour += meitouCharacterEmissive;";

    /// <summary>
    /// The renamed <c>hookSurface</c> of the hook at <paramref name="index"/>.
    /// </summary>
    static string SurfaceName(int index) => $"meitouSurface{index}_hookSurface";

    /// <summary>
    /// Why the hooks together do not compile in a scratch fragment stage, or null.
    /// </summary>
    static string? CompileProblem(IReadOnlyList<Hook> hooks)
    {
        string vertex = "#version 330 core\nvoid main() { gl_Position = vec4(0.0, 0.0, 0.0, 1.0); }\n";
        var fragment = new StringBuilder("#version 330 core\n");
        fragment.Append(ValueGlobal).Append(EmissiveGlobal);
        foreach (var hook in hooks) fragment.Append(hook.Text).Append('\n');

        fragment.Append("out vec4 fragColour;\nvoid main()\n{\n")
            .Append("    vec3 albedo = vec3(0.5); float gloss = 0.2, metal = 0.0, alpha = 1.0;\n");
        foreach (var hook in hooks)
            fragment.Append("    ").Append(SurfaceName(hook.Index)).Append("(albedo, gloss, metal, alpha, vec2(0.5), vec4(1.0), vec3(0.0));\n");
        fragment.Append("    fragColour = vec4(albedo * (gloss + metal) + meitouCharacterEmissive, alpha);\n}\n");

        try
        {
            new GlslProgramCompiler().Compile(vertex, fragment.ToString());
            return null;
        }
        catch (ShaderCompileException e)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// Clears the hooks and marks (tests).
    /// </summary>
    internal static void Reset()
    {
        s_hooks = [];
        s_rules = [];
        CharacterValues.Clear();
        s_applied = false;
    }
}

/// <summary>
/// The part a character surface mark is asked about (<c>CharacterSurface.Mark</c>): the look it is drawn in, the part, and the mesh's path.
/// </summary>
public readonly record struct CharacterSurfaceAsk(CharacterAppearance Look, CharacterPart Part, string MeshPath);
