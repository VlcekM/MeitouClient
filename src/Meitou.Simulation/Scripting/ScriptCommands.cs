using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Scripting;

/// <summary>
/// A change a script mod (KenshiLua) makes to a character, applied at its tick like any input and while paused like the interface's commands
/// (docs/simulation.md "Script commands"). Each carries the bounds a script may ask for, so the world enforces them whoever sent it.
/// </summary>
public abstract record ScriptCommand(CharacterId Character) : SimCommand;

/// <summary>
/// Puts up to <see cref="ScriptCommandRules.MaxGiveCount"/> new items of record <see cref="Record"/> at grade <see cref="Level"/> (0 to 100) into the
/// character's inventory, stopping at the first that does not fit.
/// </summary>
public sealed record ScriptGiveItems(CharacterId Character, string Record, int Count, int Level = 0) : ScriptCommand(Character);

/// <summary>
/// Removes up to <see cref="ScriptCommandRules.MaxRemoveCount"/> items whose record, untranslated name (<see cref="Data.GameRecord.BaseName"/>) or
/// shown name is <see cref="Item"/> (ignoring case) from the character's inventory.
/// </summary>
public sealed record ScriptRemoveItems(CharacterId Character, string Item, int Count) : ScriptCommand(Character);

/// <summary>
/// Turns one limb of the character into a stump: <see cref="Limb"/> 0 the left arm, 1 the right arm, 2 the left leg, 3 the right leg.
/// </summary>
public sealed record ScriptAmputate(CharacterId Character, int Limb) : ScriptCommand(Character);

/// <summary>
/// Sets the character's blood to <see cref="Blood"/>, clamped to -200..200.
/// </summary>
public sealed record ScriptSetBlood(CharacterId Character, float Blood) : ScriptCommand(Character);

/// <summary>
/// Adds <see cref="Amount"/> (clamped to -10..10) to the character's fed level, kept within 0..100.
/// </summary>
public sealed record ScriptAddFed(CharacterId Character, float Amount) : ScriptCommand(Character);

/// <summary>
/// Updates the character's appearance record (<c>fdata</c>, <c>sdata</c>, <c>bdata</c>, <c>vecdata</c>, <c>race</c> reference) and optionally
/// rebuilds its visual look (<c>updatedAppearanceData = true</c> / <c>reload()</c>).
/// </summary>
public sealed record ScriptSetAppearance(CharacterId Character, FcsRecord Appearance, bool Rebuild = true) : ScriptCommand(Character);

/// <summary>
/// Switches the character to the <see cref="FcsRecordType.Race"/> record named by <see cref="RaceId"/>, keeping trained stats and carrying stumps
/// and prosthetics over onto the new race's body parts (the original's <c>Character::setRace</c>).
/// </summary>
public sealed record ScriptSetRace(CharacterId Character, string RaceId) : ScriptCommand(Character);

/// <summary>
/// Sets the stored value of stat <see cref="Stat"/> (<see cref="StatsEnumerated"/>) on the character, clamped to 0..1000.
/// </summary>
public sealed record ScriptSetStat(CharacterId Character, int Stat, float Value) : ScriptCommand(Character);

/// <summary>
/// Sets an organic body part's base max health (clamped to 1..2000) and flesh HP on the character; skips robotic/replaced limbs.
/// </summary>
public sealed record ScriptSetPartHealth(CharacterId Character, int PartIndex, float MaxHp, float Flesh) : ScriptCommand(Character);

/// <summary>
/// Renames the character (trimmed, capped at <see cref="Editing.CharacterEditing.MaxNameLength"/>).
/// </summary>
public sealed record ScriptSetName(CharacterId Character, string Name) : ScriptCommand(Character);

/// <summary>
/// Forces a knockout on the character for <see cref="Seconds"/> seconds (clamped to 0..86400).
/// </summary>
public sealed record ScriptKnockOut(CharacterId Character, float Seconds) : ScriptCommand(Character);

/// <summary>
/// Applies the <see cref="ScriptCommand"/>s in the inputs phase (<see cref="Player.PlayerSystem"/>): a command for a character that is gone, or with
/// a value that is not finite, does nothing.
/// </summary>
public static class ScriptCommandRules
{
    /// <summary>
    /// The most items one <see cref="ScriptGiveItems"/> creates.
    /// </summary>
    public const int MaxGiveCount = 20;

    /// <summary>
    /// The most items one <see cref="ScriptRemoveItems"/> removes.
    /// </summary>
    public const int MaxRemoveCount = 50;

    /// <summary>
    /// The limbs <see cref="ScriptAmputate.Limb"/> names, by number: matched against the body parts' string ids.
    /// </summary>
    static readonly string[] Limbs = ["left arm", "right arm", "left leg", "right leg"];

    /// <summary>
    /// Applies <paramref name="command"/> to <paramref name="world"/>, its items made by <paramref name="data"/>'s factory (a loaded world's own
    /// when there is none); inputs phase only.
    /// </summary>
    internal static void Apply(World world, PopulationData? data, ScriptCommand command)
    {
        if (!world.Characters.TryResolveNext(command.Character, out int slot)
            || world.Characters.Cold(slot) is not { } cold) return;

        ItemFactory? items = data?.Items ?? world.Fixtures.Items;
        switch (command)
        {
            case ScriptGiveItems give:
                GiveItems(items, cold, give);
                break;
            case ScriptRemoveItems remove:
                RemoveItems(items, cold, remove);
                break;
            case ScriptAmputate amputate:
                Amputate(cold, amputate.Limb);
                break;
            case ScriptSetBlood blood:
                SetBlood(cold, blood.Blood);
                break;
            case ScriptAddFed fed:
                AddFed(cold, fed.Amount);
                break;
            case ScriptSetAppearance app:
                SetAppearance(data, cold, app);
                break;
            case ScriptSetRace race:
                SetRace(world, data, command.Character, slot, cold, race.RaceId);
                break;
            case ScriptSetStat stat:
                SetStat(cold, stat.Stat, stat.Value);
                break;
            case ScriptSetPartHealth part:
                SetPartHealth(cold, part.PartIndex, part.MaxHp, part.Flesh);
                break;
            case ScriptSetName rename:
                SetName(cold, rename.Name);
                break;
            case ScriptKnockOut ko:
                KnockOut(cold, ko.Seconds);
                break;
        }
    }

    /// <summary>
    /// Creates the asked items in the character's inventory, stopping at the first that does not fit.
    /// </summary>
    static void GiveItems(ItemFactory? items, CharacterCold cold, ScriptGiveItems give)
    {
        if (cold.Inventory is not { } inventory) return;
        if (items is not { } factory) return;
        if (string.IsNullOrEmpty(give.Record)) return;

        int count = Math.Clamp(give.Count, 1, MaxGiveCount);
        int level = Math.Clamp(give.Level, 0, 100);
        bool mainShut = InventoryCommands.MainClosed(cold);
        for (int i = 0; i < count; i++)
        {
            ItemInstance? item = factory.Create(give.Record, 1, level);
            if (item is null || !inventory.Add(item, mainShut)) break;
        }
    }

    /// <summary>
    /// Removes the asked items from the character's inventory, one at a time, while any matches.
    /// </summary>
    static void RemoveItems(ItemFactory? items, CharacterCold cold, ScriptRemoveItems remove)
    {
        if (cold.Inventory is not { } inventory) return;
        if (string.IsNullOrEmpty(remove.Item)) return;

        int left = Math.Clamp(remove.Count, 1, MaxRemoveCount);
        while (left > 0)
        {
            ItemInstance? match = FindItem(items, inventory, remove.Item);
            if (match is null || !inventory.RemoveOne(match)) break;

            left--;
        }
    }

    /// <summary>
    /// The first item of <paramref name="inventory"/> whose record, untranslated record name or shown name is <paramref name="id"/> (ignoring case);
    /// null when there is none.
    /// </summary>
    static ItemInstance? FindItem(ItemFactory? items, Inventory inventory, string id)
    {
        foreach (ItemInstance item in inventory.Items)
        {
            string? baseName = items?.Db.Find(item.Record)?.BaseName;
            bool named = string.Equals(item.Record, id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(baseName, id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Name, id, StringComparison.OrdinalIgnoreCase);
            if (named) return item;
        }

        return null;
    }

    /// <summary>
    /// Turns the first body part whose string id names limb <paramref name="limb"/> into a stump; nothing for another number.
    /// </summary>
    static void Amputate(CharacterCold cold, int limb)
    {
        if (cold.Medical is not { } medical) return;
        if (limb < 0 || limb >= Limbs.Length) return;

        foreach (HealthPart part in medical.Parts)
        {
            if (!part.Template.StringId.Contains(Limbs[limb], StringComparison.OrdinalIgnoreCase)) continue;

            part.Limb = LimbState.Stump;
            part.Flesh = Math.Min(part.Flesh, -part.MaxHp);
            break;
        }
    }

    /// <summary>
    /// Sets the character's blood, clamped to -200..200.
    /// </summary>
    static void SetBlood(CharacterCold cold, float blood)
    {
        if (cold.Medical is not { } medical) return;
        if (!float.IsFinite(blood)) return;

        medical.Blood = Math.Clamp(blood, -200, 200);
    }

    /// <summary>
    /// Adds to the character's fed level, the step clamped to -10..10 and the level to 0..100.
    /// </summary>
    static void AddFed(CharacterCold cold, float amount)
    {
        if (cold.Medical is not { } medical) return;
        if (!float.IsFinite(amount)) return;

        medical.Fed = Math.Clamp(medical.Fed + Math.Clamp(amount, -10, 10), 0, 100);
    }

    /// <summary>
    /// Applies an updated appearance <see cref="FcsRecord"/> onto <paramref name="cold"/>, keeping all custom script keys and rebuilding the live
    /// appearance when the world has an appearance factory.
    /// </summary>
    static void SetAppearance(PopulationData? data, CharacterCold cold, ScriptSetAppearance cmd)
    {
        if (cmd.Appearance is null) return;

        FcsRecord copy = CharacterDraft.Copy(cmd.Appearance);
        if (cold.Appearance is { } look)
        {
            if (cmd.Rebuild && data?.Appearances is { } factory)
            {
                var worn = cold.Inventory is { } inventory ? SavedKit.FromInventory(inventory) : [];
                var kit = SavedKit.LoadoutOf(copy, worn, data.Db, look.Loadout?.Seed ?? 0, null, cold.HiddenSlots);
                if (kit is not null)
                {
                    SavedKit.SetLimbs(kit, cold.Medical, data.Db, cold.HiddenSlots);
                    if (factory.Create(cold.RecordId, kit, cold.Shaved) is { } updated)
                    {
                        cold.Appearance = updated;
                        cold.LookEdited = true;
                        return;
                    }
                }
            }

            if (look.Loadout?.Appearance.Record is { } existing)
            {
                CopyRecordKeys(copy, existing);
                cold.LookEdited = true;
            }
            else if (look.Body?.Record is { } bodyRec)
            {
                CopyRecordKeys(copy, bodyRec);
                cold.LookEdited = true;
            }
        }
    }

    /// <summary>
    /// Switches <paramref name="cold"/> to the race named by <paramref name="raceId"/>, preserving trained stats and prosthetics/stumps, and
    /// updating its appearance record's <c>race</c> reference.
    /// </summary>
    static void SetRace(World world, PopulationData? data, CharacterId id, int slot, CharacterCold cold, string raceId)
    {
        if (string.IsNullOrWhiteSpace(raceId) || data is null) return;
        if (data.Db.Find(raceId) is not { Type: FcsRecordType.Race } proposedRace) return;

        var (raceData, _, _) = data.Bodies.Create(proposedRace, data.Db.Find(cold.RecordId), world.Seed, Rng.Key(id));
        float strength = cold.Stats?[StatsEnumerated.Strength] ?? 1f;
        var medical = MedicalState.Create(raceData, strength);
        if (!raceData.IsRobot && cold.Medical is { } previous) medical.Hunger = previous.Hunger;

        CarryLimbs(cold.Medical, medical);
        cold.Race = raceData;
        cold.Medical = medical;
        cold.FootprintRadius = raceData.PathfindFootprintRadius;
        world.Characters.Next[slot].WalkSpeed = raceData.WalkSpeed;

        if (cold.Appearance is { } look)
        {
            FcsRecord? source = look.Loadout?.Appearance.Record ?? look.Body?.Record;
            if (source is not null)
            {
                FcsRecord copy = CharacterDraft.Copy(source);
                copy.References["race"] = [new FcsReference(proposedRace.StringId, 0, 0, 0)];
                if (data.Appearances is { } factory)
                {
                    var worn = cold.Inventory is { } inventory ? SavedKit.FromInventory(inventory) : [];
                    var kit = SavedKit.LoadoutOf(copy, worn, data.Db, look.Loadout?.Seed ?? 0, null, cold.HiddenSlots);
                    if (kit is not null)
                    {
                        SavedKit.SetLimbs(kit, cold.Medical, data.Db, cold.HiddenSlots);
                        if (factory.Create(cold.RecordId, kit, cold.Shaved) is { } updated)
                        {
                            cold.Appearance = updated;
                            cold.LookEdited = true;
                            return;
                        }
                    }
                }

                CopyRecordKeys(copy, source);
                cold.LookEdited = true;
            }
        }
    }

    /// <summary>
    /// Copies limbs (stumps, crushed limbs, fitted prosthetics) from <paramref name="previous"/> onto <paramref name="medical"/>.
    /// </summary>
    static void CarryLimbs(MedicalState? previous, MedicalState medical)
    {
        for (int k = 0; k < 4; k++)
        {
            if (previous?.LimbPart(k) is not { } old || medical.LimbPart(k) is not { } part) continue;

            if (old is { Limb: LimbState.Replaced, Replacement: { } limb }) medical.FitReplacement(limb, old.ReplacementItem);
            else if (old.Limb is LimbState.Stump or LimbState.Crushed) part.Limb = old.Limb;
            part.WasDown = part.IsDown;
        }
    }

    /// <summary>
    /// Sets one stat on <paramref name="cold"/>, clamped to 0..1000.
    /// </summary>
    static void SetStat(CharacterCold cold, int stat, float value)
    {
        if (cold.Stats is not { } stats || !float.IsFinite(value)) return;
        if (stat <= 0 || stat >= StatsInfo.Count) return;

        stats[(StatsEnumerated)stat] = Math.Clamp(value, 0f, 1000f);
    }

    /// <summary>
    /// Scales one organic body part's base max health and flesh HP on <paramref name="cold"/>; robotic/replaced limbs are left untouched.
    /// </summary>
    static void SetPartHealth(CharacterCold cold, int partIndex, float maxHp, float flesh)
    {
        if (cold.Medical is not { } medical) return;
        if ((uint)partIndex >= (uint)medical.Parts.Count) return;
        if (!float.IsFinite(maxHp) || !float.IsFinite(flesh)) return;

        HealthPart part = medical.Parts[partIndex];
        if (part.Limb == LimbState.Replaced) return;

        float clampedMax = Math.Clamp(maxHp, 1f, 2000f);
        float scale = MathF.Max(0.01f, part.HpMultiplier * part.BodyScale);
        part.BaseHp = (clampedMax + part.Wear) / scale;
        part.Flesh = Math.Clamp(flesh, -clampedMax * 3f, clampedMax);
    }

    /// <summary>
    /// Renames <paramref name="cold"/> to <paramref name="name"/> (preserving non-empty names up to <see cref="Editing.CharacterEditing.MaxNameLength"/>).
    /// </summary>
    static void SetName(CharacterCold cold, string name)
    {
        if (string.IsNullOrEmpty(name)) return;
        string trimmed = name.Length > Editing.CharacterEditing.MaxNameLength ? name[..Editing.CharacterEditing.MaxNameLength] : name;
        if (string.IsNullOrWhiteSpace(trimmed)) return;
        cold.Name = trimmed;
    }

    /// <summary>
    /// Knocks <paramref name="cold"/> out for <paramref name="seconds"/> seconds (clamped to 0..86400).
    /// </summary>
    static void KnockOut(CharacterCold cold, float seconds)
    {
        if (cold.Medical is not { } medical || !float.IsFinite(seconds) || seconds <= 0f) return;
        medical.KnockOut(Math.Clamp(seconds, 0f, 86400f));
    }

    /// <summary>
    /// Replaces all key tables of <paramref name="target"/> with those of <paramref name="source"/>.
    /// </summary>
    static void CopyRecordKeys(FcsRecord source, FcsRecord target)
    {
        target.Bools.Clear();
        foreach (var (k, v) in source.Bools) target.Bools[k] = v;
        target.Floats.Clear();
        foreach (var (k, v) in source.Floats) target.Floats[k] = v;
        target.Ints.Clear();
        foreach (var (k, v) in source.Ints) target.Ints[k] = v;
        target.Strings.Clear();
        foreach (var (k, v) in source.Strings) target.Strings[k] = v;
        target.Vector3S.Clear();
        foreach (var (k, v) in source.Vector3S) target.Vector3S[k] = v;
        target.References.Clear();
        foreach (var (k, v) in source.References) target.References[k] = [.. v];
    }
}
