using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Items;

/// <summary>
/// A resolved weapon grade from the loaded game data: its manufacturer (<c>WEAPON_MANUFACTURER</c> string id), model
/// (<c>MATERIAL_SPECS_WEAPON</c> string id), and level (<see cref="ItemInstance.Level"/>).
/// </summary>
public readonly record struct WeaponGradeInfo(string ManufacturerId, string ModelId, int Level);

/// <summary>
/// Helpers for inspecting and changing weapon grades (manufacturer, model, and level) on <see cref="ItemInstance"/>s from code mods and server
/// plugins (docs/modding.md "Weapon grades"). Changes applied during serial simulation steps propagate to multiplayer clients through the standard
/// inventory and appearance sync once refreshed via <see cref="CharacterRefresh.Refresh"/> or <see cref="SetGrade"/>.
/// </summary>
public static class WeaponGrades
{
    /// <summary>
    /// Whether <paramref name="item"/> is a weapon of Meitou grade (<see cref="ShopQuality.WeaponGrade"/> equals <see cref="ShopQuality.MaxGrade"/>).
    /// </summary>
    public static bool IsMeitou(ItemInstance item) =>
        item.Type == FcsRecordType.Weapon && ShopQuality.WeaponGrade(item.Level) == ShopQuality.MaxGrade;

    /// <summary>
    /// Resolves a weapon grade by model id or untranslated name (for example <c>"Edge Type 3"</c> or <c>"Meitou"</c>), choosing a
    /// <c>WEAPON_MANUFACTURER</c> whose <c>weapon models</c> list carries that model (preferring non-<c>PLAYER_WEAPONS</c> manufacturers first, then
    /// ordinal record id order).
    /// </summary>
    public static bool TryResolve(GameDatabase db, string model, out WeaponGradeInfo grade) =>
        TryResolve(db, manufacturer: null, model, out grade);

    /// <summary>
    /// Resolves a weapon grade by optional manufacturer (<c>WEAPON_MANUFACTURER</c> id or untranslated name; null searches all manufacturers) and
    /// model (<c>MATERIAL_SPECS_WEAPON</c> id or untranslated name). Returns false when no matching manufacturer/model pair exists in
    /// <paramref name="db"/>.
    /// </summary>
    public static bool TryResolve(GameDatabase db, string? manufacturer, string model, out WeaponGradeInfo grade)
    {
        ArgumentNullException.ThrowIfNull(db);
        grade = default;
        if (string.IsNullOrWhiteSpace(model)) return false;

        GameRecord? modelRecord = FindRecord(db, model, FcsRecordType.MaterialSpecsWeapon);
        if (modelRecord is null) return false;

        if (!string.IsNullOrWhiteSpace(manufacturer))
        {
            GameRecord? maker = FindRecord(db, manufacturer, FcsRecordType.WeaponManufacturer);
            if (maker is null) return false;

            return TryFromManufacturer(maker, modelRecord.StringId, out grade);
        }

        // Search all manufacturers deterministically, preferring non-PLAYER_WEAPONS (e.g. Edgewalkers, Cross) over PLAYER_WEAPONS.
        WeaponGradeInfo? playerFallback = null;
        foreach (GameRecord maker in db.OfType(FcsRecordType.WeaponManufacturer).OrderBy(r => r.StringId, StringComparer.Ordinal))
        {
            if (!TryFromManufacturer(maker, modelRecord.StringId, out var candidate)) continue;

            if (!string.Equals(maker.StringId, CraftBench.PlayerWeapons, StringComparison.Ordinal))
            {
                grade = candidate;
                return true;
            }

            playerFallback ??= candidate;
        }

        if (playerFallback is { } fallback)
        {
            grade = fallback;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Applies <paramref name="grade"/> to weapon <paramref name="item"/> (updating its <see cref="ItemInstance.CompanyId"/>,
    /// <see cref="ItemInstance.MaterialId"/>, and <see cref="ItemInstance.Level"/>). Returns false without modifying non-weapon items.
    /// Call <see cref="CharacterRefresh.Refresh"/> with <see cref="CharacterRefreshKind.Equipment"/> (or use <see cref="SetGrade"/>) after modifying
    /// equipped weapons so combat stats and character appearance update.
    /// </summary>
    public static bool Apply(ItemInstance item, in WeaponGradeInfo grade)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Type != FcsRecordType.Weapon) return false;

        item.CompanyId = grade.ManufacturerId;
        item.MaterialId = grade.ModelId;
        item.Level = grade.Level;
        return true;
    }

    /// <summary>
    /// Applies <paramref name="grade"/> to weapon <paramref name="item"/> on <paramref name="cold"/> and refreshes the character's equipment
    /// (<see cref="CharacterRefresh.Refresh"/> with <see cref="CharacterRefreshKind.Equipment"/>) so its fighter stats, drawn weapon, weight, and
    /// replicated appearance update immediately. Serial phases only.
    /// </summary>
    public static bool SetGrade(PopulationData data, CharacterCold cold, ItemInstance item, in WeaponGradeInfo grade)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(cold);
        if (!Apply(item, in grade)) return false;

        CharacterRefresh.Refresh(data, cold, CharacterRefreshKind.Equipment);
        return true;
    }

    /// <summary>
    /// Looks up <paramref name="modelId"/> in <paramref name="maker"/>'s <c>weapon models</c> reference list.
    /// </summary>
    static bool TryFromManufacturer(GameRecord maker, string modelId, out WeaponGradeInfo grade)
    {
        foreach (var reference in maker.GetReferences("weapon models"))
        {
            if (!string.Equals(reference.TargetStringId, modelId, StringComparison.Ordinal)) continue;
            if (reference.Values.Value0 == 0) continue;

            int level = (int)(reference.Values.Value0 + maker.GetFloat("overall level"));
            grade = new WeaponGradeInfo(maker.StringId, modelId, level);
            return true;
        }

        grade = default;
        return false;
    }

    /// <summary>
    /// Finds a record of <paramref name="type"/> by exact string id, else by case-insensitive <see cref="GameRecord.BaseName"/> (deterministic in
    /// string id order).
    /// </summary>
    static GameRecord? FindRecord(GameDatabase db, string key, FcsRecordType type)
    {
        if (db.Find(key) is { } exact && exact.Type == type) return exact;

        return db.OfType(type)
            .Where(r => r.BaseName.Equals(key, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.StringId, StringComparer.Ordinal)
            .FirstOrDefault();
    }
}
