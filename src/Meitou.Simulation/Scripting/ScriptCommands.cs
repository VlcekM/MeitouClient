using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Editing;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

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
                SetAppearance(world, data, command.Character, slot, cold, app);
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
    /// Applies an updated appearance <see cref="FcsRecord"/> onto <paramref name="cold"/> through <see cref="CharacterEditing.ApplyAppearance"/>
    /// (sanitizing pickers/sliders against the character's race, keeping custom script keys, and rebuilding both shown and own looks).
    /// </summary>
    static void SetAppearance(World world, PopulationData? data, CharacterId id, int slot, CharacterCold cold, ScriptSetAppearance cmd)
    {
        if (cmd.Appearance is null || data is null || cold.Appearance is not { } look) return;

        GameRecord targetRace = look.Race;
        if (cmd.Appearance.References.TryGetValue("race", out var refs) && refs.Count > 0
            && data.Db.Find(refs[0].TargetStringId) is { Type: FcsRecordType.Race } proposed)
        {
            targetRace = proposed;
        }

        CharacterEditing.ApplyAppearance(world, data, id, slot, cold, cmd.Appearance, targetRace, keepStats: true);
    }

    /// <summary>
    /// Switches <paramref name="cold"/> to the race named by <paramref name="raceId"/> through <see cref="CharacterEditing.ApplyAppearance"/>,
    /// preserving trained stats and prosthetics/stumps and rebuilding both shown and own looks.
    /// </summary>
    static void SetRace(World world, PopulationData? data, CharacterId id, int slot, CharacterCold cold, string raceId)
    {
        if (string.IsNullOrWhiteSpace(raceId) || data is null || cold.Appearance is not { } look) return;
        if (data.Db.Find(raceId) is not { Type: FcsRecordType.Race } proposedRace) return;

        FcsRecord? source = look.Loadout?.Appearance.Record ?? look.Body?.Record;
        FcsRecord copy = source is not null ? CharacterDraft.Copy(source) : new FcsRecord();
        copy.References["race"] = [new FcsReference(proposedRace.StringId, 0, 0, 0)];
        CharacterEditing.ApplyAppearance(world, data, id, slot, cold, copy, proposedRace, keepStats: true);
    }

    /// <summary>
    /// Sets one stat (built-in or code mod skill) on <paramref name="cold"/> via <see cref="DebugCheats.SetStat"/>, clamped to 0..1000.
    /// </summary>
    static void SetStat(CharacterCold cold, int stat, float value)
    {
        if (cold.Stats is not { } stats || !float.IsFinite(value) || stat <= 0) return;

        DebugCheats.SetStat(stats, (StatsEnumerated)stat, Math.Clamp(value, 0f, 1000f));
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
        part.ScriptBaseHp = (clampedMax + part.Wear) / scale;
        part.Flesh = Math.Clamp(flesh, -clampedMax * 3f, clampedMax);
    }
}
