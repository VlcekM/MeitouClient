using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Editing;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Scripting;

/// <summary>
/// A change a script mod (KenshiLua) makes to a character, applied at its tick like any input and while paused like the interface's commands
/// (docs/simulation.md "Script commands"). Each carries the bounds a script may ask for, so the world enforces them whoever sent it.
/// </summary>
public abstract record ScriptCommand(CharacterId Character) : SimCommand;

/// <summary>
/// A character factory call. The Lua host applies it synchronously in inputs so the caller can use the returned handle.
/// </summary>
public sealed record ScriptSpawnCharacter(int Faction, int? SquadId, string Record, Vector3 Position, float Age, string? Home)
    : ScriptCommand(CharacterId.None)
{
    /// <summary>
    /// Creates one character during inputs. The supplied faction must own the squad.
    /// </summary>
    public CharacterId Spawn(World world)
    {
        if (world.Characters.Phase != TablePhase.Inputs || world.SystemOf<PopulationSystem>() is not { } population) return CharacterId.None;
        if (Faction < 0 || !float.IsFinite(Position.Y) || string.IsNullOrWhiteSpace(Record)) return CharacterId.None;

        var id = population.SpawnScriptMember(world, this);
        if (!id.IsNone && Home is { } building) AssignHome(world, population.Data, id, building);

        return id;
    }

    /// <summary>
    /// The first eligible home sticks. Ownerships belongs to the player faction as a whole, or to the NPC platoon.
    /// </summary>
    void AssignHome(World world, PopulationData data, CharacterId id, string building)
    {
        var site = world.Buildings.Find(building);
        var placed = world.Fixtures.PropertyBuilding(building) ?? data.BuildingsNamed(building)
            .Select(x => x.Building)
            .FirstOrDefault();
        if ((site?.Record ?? placed?.BuildingId) is not { } record) return;
        if (world.SystemOf<ConstructionSystem>()?.Data(record) is not { } details || !PlayerHome.Accepts(details)) return;

        if (world.Players.Of(Faction) is { } player)
        {
            player.Home ??= site?.Id ?? placed?.Key;
            return;
        }

        if (world.Characters.Cold(id.Slot) is not { } cold || world.Squads.Find(cold.SquadId) is not { HomeBuilding: null } squad) return;

        AiSystem.SetHome(squad, site is null ? placed : SquadAutonomy.BuiltHome(site));
    }
}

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
/// Sets the character's name under the editor's length and whitespace rules.
/// </summary>
public sealed record ScriptRename(CharacterId Character, string Name) : ScriptCommand(Character);

/// <summary>
/// Replaces the knockout timer in seconds, including when shortening or clearing it.
/// </summary>
public sealed record ScriptSetKnockoutTimer(CharacterId Character, float Seconds) : ScriptCommand(Character);

/// <summary>
/// Sets the character's blood to <see cref="Blood"/>, clamped to -200..200.
/// </summary>
public sealed record ScriptSetBlood(CharacterId Character, float Blood) : ScriptCommand(Character);

/// <summary>
/// Adds <see cref="Amount"/> (clamped to -10..10) to the character's fed level, kept within 0..100.
/// </summary>
public sealed record ScriptAddFed(CharacterId Character, float Amount) : ScriptCommand(Character);

/// <summary>
/// Updates the character's appearance record (<c>fdata</c>, <c>sdata</c>, <c>bdata</c>, <c>vecdata</c>, <c>References</c>) merged onto its
/// existing record (preserving <c>Ints</c>, <c>Vector4S</c>, <c>Filenames</c>, and reference values) and rebuilds its visual look.
/// </summary>
public sealed record ScriptSetAppearance(CharacterId Character, FcsRecord Appearance) : ScriptCommand(Character);

/// <summary>
/// Switches the character to the <see cref="FcsRecordType.Race"/> record named by <see cref="RaceId"/>, keeping trained stats and existing
/// medical vitals and carrying stumps and prosthetics onto the new race's body parts (the original's <c>Character::setRace</c>).
/// </summary>
public sealed record ScriptSetRace(CharacterId Character, string RaceId) : ScriptCommand(Character);

/// <summary>
/// Sets the stored value of stat <see cref="Stat"/> (<see cref="StatsEnumerated"/>) on the character, clamped to 0..1000.
/// </summary>
public sealed record ScriptSetStat(CharacterId Character, int Stat, float Value) : ScriptCommand(Character);

/// <summary>
/// Sets an organic body part's base max health (clamped to 1..2000) and/or flesh HP on the character; skips stumps and robotic/replaced limbs.
/// </summary>
public sealed record ScriptSetPartHealth(CharacterId Character, int PartIndex, float? MaxHp, float? Flesh) : ScriptCommand(Character);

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
        if (command is ScriptSpawnCharacter spawn)
        {
            spawn.Spawn(world);
            return;
        }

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
            case ScriptRename rename when !string.IsNullOrWhiteSpace(rename.Name):
                CharacterEditing.Rename(cold, rename.Name);
                break;
            case ScriptSetKnockoutTimer timer when float.IsFinite(timer.Seconds) && cold.Medical is { } medical:
                medical.KoTimer = timer.Seconds;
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
        if (cold.Medical is not { HasStatsObject: true } medical) return;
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
    /// Merges the Lua-managed tables (<c>Floats</c>, <c>Strings</c>, <c>Bools</c>, <c>Vector3S</c>, <c>References</c>) from <paramref name="cmd"/>
    /// onto a copy of <paramref name="cold"/>'s existing appearance <see cref="FcsRecord"/> (preserving <c>Ints</c>, <c>Vector4S</c>,
    /// <c>Filenames</c>, and reference values) and applies it through <see cref="CharacterEditing.ApplyAppearance"/>.
    /// </summary>
    static void SetAppearance(World world, PopulationData? data, CharacterId id, int slot, CharacterCold cold, ScriptSetAppearance cmd)
    {
        if (cmd.Appearance is null || data is null || cold.Appearance is not { Animal: null } look || cold.Animal is not null) return;

        // A character with no appearance record gave the script nothing to edit: its tables would build a blank look.
        if ((look.Loadout?.Appearance.Record ?? look.Body?.Record) is not { } current) return;

        FcsRecord merged = CharacterDraft.Copy(current);
        MergeLuaAppearanceTables(cmd.Appearance, merged);

        GameRecord targetRace = look.Race;
        if (merged.References.TryGetValue("race", out var refs) && refs.Count > 0
            && data.Db.Find(refs[0].TargetStringId) is { Type: FcsRecordType.Race } proposed)
        {
            targetRace = proposed;
        }

        CharacterEditing.ApplyAppearance(world, data, id, slot, cold, merged, targetRace, keepMedical: true);
    }

    /// <summary>
    /// Replaces only the Lua-exposed tables on <paramref name="target"/> with those from <paramref name="source"/>, keeping non-Lua fields
    /// (<c>Ints</c>, <c>Vector4S</c>, <c>Filenames</c>) and existing reference integer values intact.
    /// </summary>
    static void MergeLuaAppearanceTables(FcsRecord source, FcsRecord target)
    {
        target.Floats.Clear();
        foreach (var (k, v) in source.Floats) target.Floats[k] = v;
        target.Strings.Clear();
        foreach (var (k, v) in source.Strings) target.Strings[k] = v;
        target.Bools.Clear();
        foreach (var (k, v) in source.Bools) target.Bools[k] = v;
        target.Vector3S.Clear();
        foreach (var (k, v) in source.Vector3S) target.Vector3S[k] = v;

        foreach (var (listName, refs) in source.References)
        {
            if (target.References.TryGetValue(listName, out var existing)
                && existing.Count == refs.Count
                && SameRefTargets(existing, refs))
            {
                continue;
            }

            target.References[listName] = [.. refs];
        }
    }

    /// <summary>
    /// Whether two reference lists name the exact same target string ids in order.
    /// </summary>
    static bool SameRefTargets(IReadOnlyList<FcsReference> a, IReadOnlyList<FcsReference> b)
    {
        for (int i = 0; i < a.Count; i++)
            if (!string.Equals(a[i].TargetStringId, b[i].TargetStringId, StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>
    /// Switches <paramref name="cold"/> to the race named by <paramref name="raceId"/> through <see cref="CharacterEditing.ApplyAppearance"/>,
    /// preserving trained stats, existing medical vitals, and prosthetics/stumps while rebuilding both shown and own looks.
    /// </summary>
    static void SetRace(World world, PopulationData? data, CharacterId id, int slot, CharacterCold cold, string raceId)
    {
        if (string.IsNullOrWhiteSpace(raceId) || data is null || cold.Appearance is not { Animal: null } look || cold.Animal is not null) return;
        if (data.Db.Find(raceId) is not { Type: FcsRecordType.Race } proposedRace) return;

        FcsRecord? source = look.Loadout?.Appearance.Record ?? look.Body?.Record;
        FcsRecord copy = source is not null ? CharacterDraft.Copy(source) : new FcsRecord();
        copy.References["race"] = [new FcsReference(proposedRace.StringId, 0, 0, 0)];
        CharacterEditing.ApplyAppearance(world, data, id, slot, cold, copy, proposedRace, keepMedical: true);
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
    /// Updates an organic body part's base max health and/or flesh HP on <paramref name="cold"/>; skips stumps and robotic/replaced limbs.
    /// </summary>
    static void SetPartHealth(CharacterCold cold, int partIndex, float? maxHp, float? flesh)
    {
        if (cold.Medical is not { } medical) return;
        if ((uint)partIndex >= (uint)medical.Parts.Count) return;

        HealthPart part = medical.Parts[partIndex];
        if (part.Limb is LimbState.Replaced or LimbState.Stump) return;

        if (maxHp is { } mh && float.IsFinite(mh))
        {
            float clampedMax = Math.Clamp(mh, 1f, 2000f);
            float scale = MathF.Max(0.01f, part.HpMultiplier * part.BodyScale);
            part.ScriptBaseHp = (clampedMax + part.Wear) / scale;
        }

        if (flesh is { } fl && float.IsFinite(fl))
        {
            float max = MathF.Max(1f, part.MaxHp);
            part.Flesh = Math.Clamp(fl, -max * 3f, max);
        }
    }
}
