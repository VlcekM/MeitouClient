using Meitou.Simulation.Bodies;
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
        if (TargetCold(world, command.Character) is not { } cold) return;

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
        }
    }

    /// <summary>
    /// The cold state of <paramref name="character"/>; null when it names none in the world.
    /// </summary>
    static CharacterCold? TargetCold(World world, CharacterId character) =>
        world.Characters.TryResolveNext(character, out int slot) ? world.Characters.Cold(slot) : null;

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
}
