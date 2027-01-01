using Meitou.Data.Gameplay.Bodies;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// <c>LimbState</c> of a body part (docs/game/character-stats.md, <b>Verified</b>: the editor enum and the tests in the medical code).
/// </summary>
public enum LimbState
{
    /// <summary>
    /// The part as it grew.
    /// </summary>
    Original = 0,
    /// <summary>
    /// Cut off: a stump.
    /// </summary>
    Stump = 1,
    /// <summary>
    /// A prosthetic is fitted (<see cref="HealthPart.Replacement"/>).
    /// </summary>
    Replaced = 2,
    /// <summary>
    /// Crushed: destroyed and not cut off; it does not heal (docs/game/character-stats.md).
    /// </summary>
    Crushed = 3,
}

/// <summary>
/// One body part's state (<c>MedicalSystem::HealthPartStatus</c>, docs/game/character-stats.md "Per-part state"). Field names follow the save keys
/// <c>flesh</c>, <c>hit</c>, <c>bandage</c>, <c>rig</c>, <c>stun</c>, <c>wear</c>, <c>hitmult</c> and <c>sid</c> (docs/formats/save.md); in the
/// formulas they are h, s, b, extra and w. Owned by one <see cref="MedicalState"/>.
/// </summary>
public sealed class HealthPart(BodyPartTemplate template, int hitWeight, float baseHp)
{
    /// <summary>
    /// The LOCATIONAL_DAMAGE record; its string id is the save's <c>sid&lt;k&gt;</c>.
    /// </summary>
    public BodyPartTemplate Template { get; } = template;

    /// <summary>
    /// Save key <c>hit&lt;k&gt;</c>: the relative chance to be struck (the race's anatomy weight).
    /// </summary>
    public int HitWeight { get; set; } = hitWeight;

    /// <summary>
    /// Save key <c>hitmult&lt;k&gt;</c>: the transient hit-focus multiplier, 1 at rest, +1 per hit up to 4, decaying back.
    /// </summary>
    public float HitMult { get; set; } = 1;

    /// <summary>
    /// Save key <c>flesh&lt;k&gt;</c>: flesh HP, h. May go negative, down to -3 times the maximum.
    /// </summary>
    public float Flesh { get; set { if (field != value) { field = value; Version++; } } }

    /// <summary>
    /// Save key <c>stun&lt;k&gt;</c>: s. Blunt damage lands here and recovers.
    /// </summary>
    public float Stun { get; set { if (field != value) { field = value; Version++; } } }

    /// <summary>
    /// Save key <c>bandage&lt;k&gt;</c>: b, damage that has been treated and waits to be healed.
    /// </summary>
    public float Bandage { get; set { if (field != value) { field = value; Version++; } } }

    /// <summary>
    /// Save key <c>rig&lt;k&gt;</c>: the extra buffer used by the health fraction.
    /// </summary>
    public float Rig { get; set { if (field != value) { field = value; Version++; } } }

    /// <summary>
    /// Save key <c>wear&lt;k&gt;</c>: w, the permanent loss of maximum (robots and fitted limbs).
    /// </summary>
    public float Wear { get; set { if (field != value) { field = value; Version++; } } }

    /// <summary>
    /// The race's base HP for this part (100 for humans), before the stump and replacement rules.
    /// </summary>
    public float BaseHp { get; set { if (field != value) { field = value; Version++; } } } = baseHp;

    /// <summary>
    /// Optional script-set base HP override (<see cref="Scripting.ScriptSetPartHealth"/>), saved as <c>meitou basehp&lt;k&gt;</c> when set;
    /// null for untouched parts (no key written to saves).
    /// </summary>
    public float? ScriptBaseHp { get; set { if (field != value) { field = value; Version++; } } }

    /// <summary>
    /// The HP multiplier (the character's scale slot; 1.0 for humans).
    /// </summary>
    public float HpMultiplier { get; set { if (field != value) { field = value; Version++; } } } = 1;

    /// <summary>
    /// The body scale (the character's scale slot; 1.0 for humans).
    /// </summary>
    public float BodyScale { get; set { if (field != value) { field = value; Version++; } } } = 1;

    /// <summary>
    /// RACE <c>self healing</c>: untreated damage turns slowly into treated damage while the owner is conscious.
    /// </summary>
    public bool SelfHealing { get; set; }

    /// <summary>
    /// The part's limb state; a change bumps <see cref="Version"/>.
    /// </summary>
    public LimbState Limb
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Version++;
            _changes?.OnLimbChanged();
        }
    }

    /// <summary>
    /// How the engine last cut this limb off, for the next limb notice (<see cref="LimbChange.Cause"/>), which clears it. Not saved or hashed.
    /// </summary>
    public LimbCause LossCause { get; set; }

    /// <summary>
    /// The attacker of a <see cref="LimbCause.Blow"/> loss or the surgeon of a <see cref="LimbCause.Surgery"/> one, for the next limb notice (<see
    /// cref="LimbChange.By"/>), which clears it. Not saved or hashed.
    /// </summary>
    public CharacterId LossBy { get; set; } = CharacterId.None;

    /// <summary>
    /// The fitted prosthetic when <see cref="Limb"/> is <see cref="LimbState.Replaced"/>.
    /// </summary>
    public LimbReplacement? Replacement { get; set { if (field != value) { field = value; Version++; } } }

    /// <summary>
    /// The prosthetic's quality interpolation parameter: the item's level x 0.01, not limited to 1.
    /// </summary>
    public float ReplacementQuality { get; set { if (field != value) { field = value; Version++; } } }

    /// <summary>
    /// The fitted prosthetic as an item (its level, quality and saved record), when <see cref="Limb"/> is <see cref="LimbState.Replaced"/>; null for
    /// one fitted without an item.
    /// </summary>
    public Items.ItemInstance? ReplacementItem { get; set; }

    /// <summary>
    /// Counts the changes to the values the health figures read (flesh, stun, bandage, rig, wear, the maximum's terms, the limb):
    /// <see cref="MedicalState"/> keeps its part summaries until it moves. Only grows.
    /// </summary>
    internal int Version
    {
        get;
        private set
        {
            field = value;
            _changes?.OnPartChanged(Template.Collapses);
        }
    }

    /// <summary>
    /// Shared by the parts of one body. The simulation writes a character on one worker at a time.
    /// </summary>
    PartChanges? _changes;

    /// <summary>
    /// Attach once so constructing another medical state with the same parts cannot steal the first body's notifications.
    /// </summary>
    internal bool Attach(PartChanges changes) => Interlocked.CompareExchange(ref _changes, changes, null) is null;

    /// <summary>
    /// The part's own state flag for edge detection of <see cref="MedicalEventKind.PartDown"/> events.
    /// </summary>
    internal bool WasDown { get; set; }

    /// <summary>
    /// Base HP in force: 5 for a stump, the prosthetic's HP when one is fitted, else the race's.
    /// </summary>
    public float EffectiveBaseHp => Limb switch
    {
        LimbState.Stump => 5,
        LimbState.Replaced when Replacement is not null => Replacement.Hp(ReplacementQuality),
        _ => ScriptBaseHp ?? BaseHp,
    };

    /// <summary>
    /// M = base x multiplier x scale - wear: the effective maximum HP, times the factor the max-health filters set (<see cref="IPartMaxFilter"/>; 1
    /// without one), as every read of the original's <c>maxHealth</c> getter sees a hook on it.
    /// </summary>
    public float MaxHp => StoredMaxHp * MaxFactor;

    /// <summary>
    /// base x multiplier x scale - wear: the maximum as the game stores and saves its terms (<c>HealthPartStatus::maxHealth</c>,
    /// <c>FUN_140296c70</c>, <b>Verified</b> decompile), before the max-health filters.
    /// </summary>
    public float StoredMaxHp => BaseMaximum - Wear;

    /// <summary>
    /// Maximum before robot wear and code mod filters.
    /// </summary>
    float BaseMaximum => EffectiveBaseHp * HpMultiplier * BodyScale;

    /// <summary>
    /// The medical tick ignores temporary rig HP. Check the same threshold before committing a sparring hit, including its wear.
    /// </summary>
    internal bool DestroyedWithoutRig(float flesh, float stun, float wear) => flesh - stun < -(BaseMaximum - wear) * MaxFactor;

    /// <summary>
    /// The max-health filters' factor on <see cref="StoredMaxHp"/> from the owner's last body step (<see cref="PartMaxFilters"/>; 1 without a
    /// filter). Derived each step, not saved; hashed through what it changes.
    /// </summary>
    internal float MaxFactor { get; set { if (field != value) { field = value; Version++; } } } = 1;

    /// <summary>
    /// The health fraction <c>((h - s) + extra) / M</c> (<c>+0x60</c>); -1 when the maximum has worn away.
    /// </summary>
    public float Fraction => MaxHp > 0 ? (Flesh - Stun + Rig) / MaxHp : -1;

    /// <summary>
    /// The part is down when h - s + extra &lt; 0: its collapse mask applies, and a vital part knocks the character out.
    /// </summary>
    public bool IsDown => Flesh - Stun + Rig < 0;

    /// <summary>
    /// The part is a leg: its <c>collapse part</c> has the left (0x20) or right (0x10) leg bit.
    /// </summary>
    public bool IsLeg => (Template.CollapsePart & 0x30) != 0;

    /// <summary>
    /// A leg's collapse test in the medical tick (<c>FUN_140644450</c>, <b>Verified</b> disassembly <c>0x1406444e7..0x140644505</c>,
    /// docs/game/ragdolls.md "Triggers"): down when it is a stump or crushed, when h - s is under -<see cref="StoredMaxHp"/>, or when h - s + b is
    /// under <paramref name="koPoint"/> (<see cref="MedicalState.KoPoint"/>), not 0, and without the rig.
    /// </summary>
    public bool LegDown(float koPoint) => Limb is LimbState.Stump or LimbState.Crushed
        || Flesh - Stun < -StoredMaxHp
        || Flesh - Stun + Bandage < koPoint;

    /// <summary>
    /// A part is destroyed in the hit path when h - s + extra &lt; -M.
    /// </summary>
    public bool IsDestroyed => Flesh - Stun + Rig < -MaxHp;

    /// <summary>
    /// Whether the part is vital (its template's <c>vital</c>): a vital part down keeps the character out, one destroyed kills it.
    /// </summary>
    public bool IsVital => Template.Vital;

    /// <summary>
    /// Parts of robots, and parts with a prosthetic, heal by repair, wear and do not degenerate (unless vital).
    /// </summary>
    public bool IsRobotic(RaceData race) => race.IsRobot || Limb == LimbState.Replaced;
}

/// <summary>
/// A body's change counter. Retaining a detached part need not keep its former body alive.
/// </summary>
internal sealed class PartChanges
{
    /// <summary>
    /// Advances whenever a part changes a value used by a cached health figure.
    /// </summary>
    internal int Version;

    /// <summary>
    /// The anatomy's eight saved limb bits, or -1 until read after a limb change. Parallel readers compute the same mask.
    /// </summary>
    internal int LimbBits = -1;

    /// <summary>
    /// The owning <see cref="MedicalState"/> bound to a table slot, if any; cleared when unbound so a detached part never holds a table alive.
    /// </summary>
    internal MedicalState? BoundOwner;

    /// <summary>
    /// Records a part change and notifies the bound medical state (if any) to refresh dirty and posture columns.
    /// </summary>
    internal void OnPartChanged(bool collapses)
    {
        Version++;
        BoundOwner?.NotifyPartChanged(collapses);
    }

    /// <summary>
    /// Records a limb state change for character state observers.
    /// </summary>
    internal void OnLimbChanged()
    {
        LimbBits = -1;
        BoundOwner?.NotifyLimbChanged();
    }

    /// <summary>
    /// An independent body gets constant-time version reads. A second body sharing parts still checks their individual versions.
    /// </summary>
    internal static PartChanges? Track(ReadOnlySpan<HealthPart> parts)
    {
        var changes = new PartChanges();
        foreach (var part in parts)
            if (!part.Attach(changes)) return null;

        return changes;
    }
}
