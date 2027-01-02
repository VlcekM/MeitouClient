using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation;

/// <summary>
/// The game's F10 debug menu and dev console (Meitou only, docs/game/ui-input.md "Debug menu", "Dev console"): cheats sent as commands, so they apply
/// between ticks like any input.
/// </summary>
public abstract record DebugCommand : SimCommand;

/// <summary>
/// Adds <see cref="Delta"/> cats to the player's money (negative takes it away, never below 0).
/// </summary>
public sealed record DebugMoney(long Delta) : DebugCommand;

/// <summary>
/// Sets the relation of faction <see cref="A"/> and faction <see cref="B"/> (every other faction when null) to <see cref="Value"/> (-100 to 100),
/// both ways, with the game's threshold messages when one is the player's faction (the debug menu's Faction relations sub-view).
/// </summary>
public sealed record DebugSetRelation(int A, int? B, float Value) : DebugCommand;

/// <summary>
/// Puts the characters (the selection when empty) on the ground at <see cref="Target"/> (side by side, 10 units apart) and drops their orders.
/// </summary>
public sealed record DebugTeleport(IReadOnlyList<CharacterId> Characters, Vector3 Target) : DebugCommand;

/// <summary>
/// Heals the characters (<see cref="MedicalState.Heal"/>); with <see cref="Limbs"/> their lost and crushed limbs come back first
/// (<see cref="MedicalState.RestoreLimbs"/>).
/// </summary>
public sealed record DebugHeal(IReadOnlyList<CharacterId> Characters, bool Limbs = false) : DebugCommand;

/// <summary>
/// Heals every living character (players, NPCs and animals) within <see cref="Radius"/> metres of <see cref="At"/> (X, Z); with
/// <see cref="Limbs"/> their lost and crushed limbs come back first (<see cref="MedicalState.RestoreLimbs"/>).
/// </summary>
public sealed record DebugHealArea(Vector2 At, float Radius = 40, bool Limbs = false, string On = "") : DebugCommand;

/// <summary>
/// Resuscitates dead characters (<see cref="MedicalState.Resuscitate"/>): restores health, blood and hunger, clears corpse decay and flies, returns
/// buried player characters to a living squad of their own faction, and restores unique and platoon status; living characters are left alone.
/// </summary>
public sealed record DebugResuscitate(IReadOnlyList<CharacterId> Characters) : DebugCommand;

/// <summary>
/// Sets the characters' hunger to <see cref="Value"/> in HUD units and empties their stomachs.
/// </summary>
public sealed record DebugSetHunger(IReadOnlyList<CharacterId> Characters, int Value) : DebugCommand;

/// <summary>
/// Sets every stat of the characters to 100.
/// </summary>
public sealed record DebugMaxSkills(IReadOnlyList<CharacterId> Characters) : DebugCommand;

/// <summary>
/// Reports each animal's age, or sets it to the given fraction (0 to 1.5) through the growth path, refreshing its drawn size immediately.
/// Non-animals are skipped with a message; null queries without changing anything.
/// </summary>
public sealed record DebugAnimalAge(IReadOnlyList<CharacterId> Characters, float? Age = null) : DebugCommand;

/// <summary>
/// Sets the given stats of the characters to <see cref="Value"/> (the debug menu's Edit characters window).
/// </summary>
public sealed record DebugSetStats(IReadOnlyList<CharacterId> Characters, IReadOnlyList<StatsEnumerated> Stats, float Value) : DebugCommand;

/// <summary>
/// Sets the levels of the code mods' skills with the given ids (<see cref="ModSkill.Id"/>; an unknown id is skipped) of the characters to
/// <see cref="Value"/> (the debug menu's Edit characters window).
/// </summary>
public sealed record DebugSetModSkills(IReadOnlyList<CharacterId> Characters, IReadOnlyList<string> Skills, float Value) : DebugCommand;

/// <summary>
/// Sets each of the given stats of the characters to its own value, and each code mod's skill with the given ids (an unknown id is skipped) to its
/// own (the Edit characters window's Paste values).
/// </summary>
public sealed record DebugSetStatValues(IReadOnlyList<CharacterId> Characters, IReadOnlyDictionary<StatsEnumerated, float> Stats,
    IReadOnlyDictionary<string, float> ModSkills) : DebugCommand;

/// <summary>
/// Recruits the character into the player's faction and active squad (the debug menu's Recruit row): refused when it is already a player
/// character, dead, or the active squad is missing or full (<see cref="DialogueSystem.RecruitRefusal"/>).
/// </summary>
public sealed record DebugRecruit(CharacterId Character) : DebugCommand;

/// <summary>
/// Turns the debug "Set stats to 1000" on or off (<see cref="PlayerState.StatsTo1000"/>). While on, every player character (also one recruited later)
/// has all stats at <see cref="DebugCheats.Stat1000"/> (10 x the game's maximum of 100); off, each gets back exactly the stats it had.
/// </summary>
public sealed record DebugStats1000(bool On) : DebugCommand;

/// <summary>
/// Turns the debug "Auto heal" on or off (<see cref="PlayerState.AutoHeal"/>): while on, every living player character is healed
/// <see cref="DebugCheats.HealPerSecond"/> times a second.
/// </summary>
public sealed record DebugAutoHeal(bool On) : DebugCommand;

/// <summary>
/// Turns the debug "Move instantly" on or off (<see cref="PlayerState.InstantMove"/>): while on, a player-issued move teleports the selected
/// characters instead of walking them.
/// </summary>
public sealed record DebugInstantMove(bool On) : DebugCommand;

/// <summary>
/// Turns the debug "One-punch man mode" on or off (<see cref="PlayerState.OnePunch"/>): while on, every hit landed by a player character kills.
/// </summary>
public sealed record DebugOnePunch(bool On) : DebugCommand;

/// <summary>
/// Turns the debug "No stumbling" on or off (<see cref="PlayerState.NoStumble"/>): while on, a hit no longer staggers a player character.
/// </summary>
public sealed record DebugNoStumble(bool On) : DebugCommand;

/// <summary>
/// Turns the debug "1s build" on or off (<see cref="PlayerState.FastBuild"/>): while on, a player character's build work finishes a site in
/// <see cref="DebugCheats.FastWorkSeconds"/>.
/// </summary>
public sealed record DebugFastBuild(bool On) : DebugCommand;

/// <summary>
/// Turns the debug "1s craft" on or off (<see cref="PlayerState.FastCraft"/>): while on, a player character's work at a crafting bench makes an item
/// in <see cref="DebugCheats.FastWorkSeconds"/>.
/// </summary>
public sealed record DebugFastCraft(bool On) : DebugCommand;

/// <summary>
/// Turns the debug "Free building" on or off (<see cref="PlayerState.FreeBuild"/>): while on, the faction's sites need no materials.
/// </summary>
public sealed record DebugFreeBuild(bool On) : DebugCommand;

/// <summary>
/// Discovers every placed town (not nests) for the giving seat's faction, as reading a map does: each new one is marked recently discovered.
/// </summary>
public sealed record DebugDiscoverTowns : DebugCommand;

/// <summary>
/// The level editor's Reset Population (docs/game/level-editor.md "Reset Population"): everybody in the world is gone, the player's squads too
/// (<see cref="PopulationSystem"/> applies it in the tick's slow phase).
/// </summary>
public sealed record DebugResetPopulation : DebugCommand;

/// <summary>
/// Forces the world's weather to the WEATHER record <see cref="WeatherId"/> everywhere, or returns to each region's schedule when null.
/// </summary>
public sealed record DebugSetWeather(string? WeatherId) : DebugCommand;

/// <summary>
/// Removes NPC and optionally player corpses (unless carried or held in a cage/bed) and severed limbs on the ground, either across the loaded world or within
/// <see cref="Radius"/> metres of <see cref="At"/> when <see cref="Radius"/> is positive.
/// </summary>
public sealed record DebugClearCorpses(Vector2? At = null, float Radius = 0) : DebugCommand
{
    /// <summary>
    /// Also remove dead player characters for this clear only.
    /// </summary>
    public bool IncludePlayers { get; init; }
}

/// <summary>
/// Removes dropped loose items on the ground (skipping building item-slot and camp/nest items), either across the loaded world or within
/// <see cref="Radius"/> metres of <see cref="At"/> when <see cref="Radius"/> is positive.
/// </summary>
public sealed record DebugClearItems(Vector2? At = null, float Radius = 0) : DebugCommand;

/// <summary>
/// Toggles hiding the giving admin seat's player name from overhead nametags and co-selector labels (<see cref="PlayerSeat.HideName"/>).
/// </summary>
public sealed record DebugHideName(bool On) : DebugCommand;

/// <summary>
/// Toggles allowing the giving admin seat to select and issue orders to non-player characters (<see cref="PlayerSeat.ControlNpcs"/>), including
/// hostile NPCs. Turning it off deselects any non-player characters currently selected by the seat.
/// </summary>
public sealed record DebugControlNpcs(bool On) : DebugCommand;

/// <summary>
/// The console's gigachad mode: "Set stats to 1000" and "Auto heal" together (<see cref="PlayerState.StatsTo1000"/>,
/// <see cref="PlayerState.AutoHeal"/>).
/// </summary>
public sealed record DebugGigachadmode(bool On) : DebugCommand;

/// <summary>
/// Turns the debug guard on or off (<see cref="PlayerState.Guard"/>): while on, four times a second the hostile characters within
/// <see cref="Radius"/> metres of the selected (else first) player character are killed as <c>kill --radius</c> kills (<see cref="DebugKillArea"/>;
/// animals only with <see cref="Animals"/> or while one attacks a player character) and the player characters are healed as "Auto heal" heals them.
/// </summary>
public sealed record DebugGuard(bool On, float Radius = 30, bool Animals = false) : DebugCommand;

/// <summary>
/// A debug explosion at <see cref="At"/> (X, Z): every living character within <see cref="Radius"/> metres (not the player's own unless
/// <see cref="Squad"/>) takes <see cref="Damage"/> cut damage falling off linearly with the distance (to 0.35 at the radius edge), is knocked out,
/// and is thrown away from the centre with <see cref="Force"/> world units/s (also falling off), by the combat system's knock-down push.
/// </summary>
public sealed record DebugExplode(Vector2 At, float Radius = 40, float Force = 100, float Damage = 40, bool Squad = false, string On = "",
    int Level = ExplodeLevels.Normal) : DebugCommand;

/// <summary>
/// The explosion's five strength levels (<c>explode --level</c>, F10 "Explosion level"): radius m / force / damage per level; the level only sets
/// those three numbers, flags after it override them.
/// </summary>
public static class ExplodeLevels
{
    /// <summary>
    /// The level the console's explode uses by default.
    /// </summary>
    public const int Normal = 3;
    /// <summary>
    /// The levels' names, level 1 first.
    /// </summary>
    public static readonly string[] Names = ["underkill", "light", "normal", "overkill", "ridiculous"];

    /// <summary>
    /// The blast of a level; <paramref name="click"/> is the explode-on-click variant, whose normal level is larger (80 / 160 / 100).
    /// </summary>
    public static (float Radius, float Force, float Damage) Values(int level, bool click) => level switch
    {
        1 => (12, 35, 15),
        2 => (25, 65, 35),
        4 => (80, 200, 300),
        5 => (250, 600, 1000),
        _ => click ? (80, 160, 100) : (40, 100, 40),
    };

    /// <summary>
    /// A level from "1" to "5" or its name.
    /// </summary>
    public static bool TryParse(string word, out int level)
    {
        level = 0;
        if (int.TryParse(word, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n)
            && n is >= 1 and <= 5)
        {
            level = n;
            return true;
        }

        int at = Array.FindIndex(Names, name => name.Equals(word, StringComparison.OrdinalIgnoreCase));
        level = at + 1;
        return at >= 0;
    }

    /// <summary>
    /// The level's label for the console: its number and name.
    /// </summary>
    public static string Label(int level) => $"level {level} ({Names[Math.Clamp(level, 1, 5) - 1]})";
}

/// <summary>
/// Who a radius kill hits, shared by the console's <c>kill --radius</c> and the guard: never a player character or the player's faction, never the
/// dead, animals only when asked for.
/// </summary>
public static class DebugKillArea
{
    /// <summary>
    /// Whether a radius kill hits a character (see the class remarks).
    /// </summary>
    public static bool Hits(bool isPlayer, int faction, int playerFaction, bool animal, bool dead, bool includeAnimals) =>
        !(isPlayer || (playerFaction >= 0 && faction == playerFaction) || (animal && !includeAnimals) || dead);
}

/// <summary>
/// One cut of <see cref="Cut"/> damage to each character: on the part whose template string id is <see cref="Part"/> (a character without one is
/// skipped), else on a part chosen as a blow's is.
/// </summary>
public sealed record DebugDamage(IReadOnlyList<CharacterId> Characters, float Cut, string? Part = null) : DebugCommand;

/// <summary>
/// Removes the limb whose template string id is <see cref="Part"/> (or every limb when null) on each character: an original or crushed limb is
/// severed as a cut-off (<see cref="LimbSurgery.Amputate"/>), a fitted prosthetic is taken off and dropped, and a stump is skipped.
/// </summary>
public sealed record DebugRemoveLimb(IReadOnlyList<CharacterId> Characters, string? Part = null) : DebugCommand;

/// <summary>
/// Makes every blow land on <see cref="Part"/> (template string id, name) from now on, or as usual when null
/// (<see cref="BodyOptions.ForcedHitPart"/>).
/// </summary>
public sealed record DebugForceHits((string Id, string Name)? Part) : DebugCommand;

/// <summary>
/// Sets the <b>Global damage multiplier</b> (<see cref="BodyOptions.GlobalDamageMultiplier"/>) of the running world: blows and XP read it at once, a
/// crossbow when it is next equipped.
/// </summary>
public sealed record DebugDamageMultiplier(float Multiplier) : DebugCommand;

/// <summary>
/// Puts <see cref="Quantity"/> of item record <see cref="Record"/> on the character, at <see cref="Quality"/> (0 to 100) for the types that have one:
/// one unit into its free equipment slot (<see cref="Items.InventoryCommands.TryEquip"/>), the rest into the inventory (a live animal's worn bag
/// only); what does not fit is dropped at the character's feet.
/// </summary>
public sealed record DebugGiveItem(CharacterId Character, string Record, int Quantity, int Quality = 0) : DebugCommand
{
    /// <summary>
    /// A weapon's exact grade (maker, model, level) in place of the <see cref="Grade"/> of its quality; null: by quality.
    /// </summary>
    public DebugWeaponGrade? Exact { get; init; }

    /// <summary>
    /// Wear the unit even when its armour slot is taken: the worn item goes to the grids; with no room nothing changes and nothing is dropped (a
    /// message says so). A backpack goes into the attach slot when it is free.
    /// </summary>
    public bool Equip { get; init; }

    /// <summary>
    /// The most items one give makes (the F10 menu, the dev console, RCON); fewer than 1 make 1.
    /// </summary>
    public const int MaxQuantity = 1000;

    /// <summary>
    /// <paramref name="quantity"/> cut to 1 to <see cref="MaxQuantity"/>.
    /// </summary>
    public static int ClampQuantity(int quantity) => Math.Clamp(quantity, 1, MaxQuantity);

    /// <summary>
    /// <paramref name="quality"/> cut to 0 to 100.
    /// </summary>
    public static int ClampQuality(int quality) => Math.Clamp(quality, 0, 100);

    /// <summary>
    /// The record types whose items have a quality (grade): armour's is <see cref="Items.ItemInstance.Quality"/>, the others' the
    /// <see cref="Items.ItemInstance.Level"/> their stats read. A weapon gets the model of <see cref="Grade"/> instead, so its name shows the grade.
    /// </summary>
    public static readonly FcsRecordType[] QualityTypes = [FcsRecordType.Weapon, FcsRecordType.Armour, FcsRecordType.Crossbow,
        FcsRecordType.LimbReplacement];

    /// <summary>
    /// A new item of <paramref name="record"/> at <paramref name="quality"/> (0 to 100; a weapon's exact grade <paramref name="exact"/> instead),
    /// made as giving it makes it; null for an unknown record or an exact grade that is not in the data.
    /// </summary>
    public static Items.ItemInstance? Make(PopulationData data, string record, int quantity, int quality, DebugWeaponGrade? exact = null)
    {
        if (data.Items.Create(record, quantity) is not { } item) return null;

        return DebugCheats.ApplyQuality(data, exact, quality, item, out _) ? item : null;
    }

    /// <summary>
    /// The <c>PLAYER_WEAPONS</c> models a weapon can be given (model record, name, level), in record order.
    /// </summary>
    public static IReadOnlyList<(string Model, string Name, int Level)> Grades(GameDatabase db) =>
        [.. (db.Find(CraftBench.PlayerWeapons)?.GetReferences("weapon models") ?? [])
            .Select(r => (Record: db.Find(r.TargetStringId), Level: r.Values.Value0))
            .Where(m => m.Record is not null)
            .Select(m => (m.Record!.StringId, m.Record.Name, m.Level))];

    /// <summary>
    /// The <c>PLAYER_WEAPONS</c> model a weapon of <paramref name="quality"/> gets: the highest level at or below it, else the lowest (null without
    /// models).
    /// </summary>
    public static (string Model, string Name, int Level)? Grade(GameDatabase db, int quality)
    {
        var models = Grades(db);
        if (models.Count == 0) return null;

        var below = models.Where(m => m.Level <= quality).ToList();
        return below.Count > 0 ? below.MaxBy(m => m.Level) : models.MinBy(m => m.Level);
    }

    /// <summary>
    /// Makes <paramref name="item"/>, a weapon, a <c>PLAYER_WEAPONS</c> one of <paramref name="grade"/>'s model and level, as a weaponsmith makes it.
    /// </summary>
    public static void SetGrade(Items.ItemInstance item, (string Model, string Name, int Level) grade) =>
        (item.CompanyId, item.MaterialId, item.Level) = (CraftBench.PlayerWeapons, grade.Model, grade.Level);

    /// <summary>
    /// The record types an item can be made from.
    /// </summary>
    public static readonly FcsRecordType[] ItemTypes =
        [FcsRecordType.Weapon, FcsRecordType.Armour, FcsRecordType.Item, FcsRecordType.Container, FcsRecordType.Blueprint, FcsRecordType.MapItem,
            FcsRecordType.Crossbow, FcsRecordType.LimbReplacement];
}

/// <summary>
/// The record a debug command's typed name means (the F10 menu, the dev console, RCON): the record id, else the name in any case, else the shortest
/// name containing the text (then by name), among the records whose type fits.
/// </summary>
static class DebugRecords
{
    /// <summary>
    /// The character or animal record (<paramref name="character"/>), else the item record (<see cref="DebugGiveItem.ItemTypes"/>), that
    /// <paramref name="text"/> means; null for none.
    /// </summary>
    public static GameRecord? Find(GameDatabase db, string text, bool character) =>
        Find(db, text, character ? IsCharacter : DebugGiveItem.ItemTypes.Contains);

    /// <summary>
    /// The record of a type <paramref name="fits"/> takes that <paramref name="text"/> means; null for none.
    /// </summary>
    public static GameRecord? Find(GameDatabase db, string text, Func<FcsRecordType, bool> fits)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (db.Find(text) is { } exact && fits(exact.Type)) return exact;

        var candidates = db.Records.Values.Where(r => fits(r.Type));
        return candidates.FirstOrDefault(r => string.Equals(r.Name, text, StringComparison.OrdinalIgnoreCase))
            ?? candidates
                .Where(r => r.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.Name.Length)
                .ThenBy(r => r.Name, StringComparer.Ordinal)
                .FirstOrDefault();
    }

    /// <summary>
    /// Whether records of <paramref name="type"/> are characters a debug spawn makes.
    /// </summary>
    static bool IsCharacter(FcsRecordType type) => type is FcsRecordType.Character or FcsRecordType.AnimalCharacter;
}

/// <summary>
/// Puts a new item on the mouse (the debug menu's Items window): <see cref="Quantity"/> of record <see cref="Record"/> in one stack, made as
/// <see cref="DebugGiveItem.Make"/> makes it, held by <see cref="Actor"/> as a lift by that character would be, from
/// <see cref="Items.ItemOwner.Nowhere"/>, so going back deletes it. Nothing while an item is held. A held command rather than a
/// <see cref="DebugCommand"/>, so the interface's picture of the held item follows it by its serial.
/// </summary>
public sealed record DebugHoldItem(CharacterId Actor, string Record, int Quantity, int Quality = 0) : Items.HeldCommand
{
    /// <summary>
    /// A weapon's exact grade (maker, model, level) in place of the grade of its quality; null: by quality.
    /// </summary>
    public DebugWeaponGrade? Exact { get; init; }
}

/// <summary>
/// Deletes the item on the mouse (an item let go over the debug menu's Items window); nothing when none is held. A lift has already taken it out
/// of its window, so nothing else changes.
/// </summary>
public sealed record DebugDestroyHeld : Items.HeldCommand;

/// <summary>
/// Removes the characters' bounties (every player character when <see cref="Characters"/> is empty): only <see cref="Faction"/>'s entry, or every
/// entry when null. A character left without bounties is no longer recently wanted.
/// </summary>
public sealed record DebugClearBounties(IReadOnlyList<CharacterId> Characters, int? Faction = null) : DebugCommand;

/// <summary>
/// Destroys carried items of a character (a test character: nothing is dropped, nothing moves to a container): <see cref="BackpackOnly"/> the worn
/// backpack with everything in it; otherwise every item in every section (grids, worn clothing and weapons, backpack with contents) except prosthetic
/// limbs and locked-on shackles.
/// </summary>
public sealed record DebugStripItems(CharacterId Character, bool BackpackOnly) : DebugCommand;

/// <summary>
/// Kills the characters (<see cref="MedicalState.Kill"/>), as a lethal hit would: the medical state says dead, the body pass does the rest.
/// </summary>
public sealed record DebugKill(IReadOnlyList<CharacterId> Characters) : DebugCommand;

/// <summary>
/// Knocks the characters out for <see cref="Seconds"/> seconds of character time (<see cref="MedicalState.KnockOut"/>; agent-playtest control
/// channel: ko), standing them down as a blow's knock-out does.
/// </summary>
public sealed record DebugKnockOut(IReadOnlyList<CharacterId> Characters, float Seconds) : DebugCommand;

/// <summary>
/// Wakes the unconscious characters at once (<see cref="MedicalState.WakeUp"/>; agent-playtest control channel: wake); the dead and the conscious are
/// left alone.
/// </summary>
public sealed record DebugWake(IReadOnlyList<CharacterId> Characters) : DebugCommand;

/// <summary>
/// Says <see cref="Text"/> over the character as a speech bubble (<see cref="World.Bark"/>; agent-playtest control channel: say); display only,
/// nothing in the world changes.
/// </summary>
public sealed record DebugSay(CharacterId Speaker, string Text) : DebugCommand;

/// <summary>
/// Finishes every research and repetition (<see cref="Construction.ResearchState.CompleteAll"/>).
/// </summary>
public sealed record DebugUnlockResearch : DebugCommand;

/// <summary>
/// Action performed by <see cref="DebugResearch"/> on a player faction's research state.
/// </summary>
public enum DebugResearchAction : byte
{
    /// <summary>
    /// Completes one repetition of <see cref="DebugResearch.ResearchId"/>.
    /// </summary>
    Unlock,

    /// <summary>
    /// Forgets one completed repetition of <see cref="DebugResearch.ResearchId"/>.
    /// </summary>
    Forget,

    /// <summary>
    /// Completes every research and repetition for the target faction.
    /// </summary>
    UnlockAll,

    /// <summary>
    /// Forgets every completed research and clears the queue for the target faction.
    /// </summary>
    ResetAll,
}

/// <summary>
/// Unlocks or forgets one or all technologies for a player faction (<see cref="Faction"/>, or the giving seat's own faction when null) in the
/// debug menu's Research window.
/// </summary>
public sealed record DebugResearch(DebugResearchAction Action, string? ResearchId = null, int? Faction = null) : DebugCommand;

/// <summary>
/// Spawns a character of record <see cref="Record"/> (of the RACE <see cref="Race"/> when given: control channel `spawn-at --race`) at
/// <see cref="At"/>: into the player's active squad (else a led squad with room, else a new blank squad) as a player character when
/// <see cref="Faction"/> (or the record's own faction) is the player's ("player", its id or its name; "player" from another seat than the first:
/// that seat's faction and squads, a server admin's or an RCON target's clan), else alone in a squad of <see cref="Faction"/>
/// (<see cref="HostileFaction"/>: the first faction hostile to the player's; else a faction id or name), else of the faction its record lists (the
/// first hostile one for a record that lists none). <see cref="PopulationSystem"/> applies it.
/// </summary>
public sealed record DebugSpawn(string Record, Vector2 At, string? Faction = null, string? Race = null) : DebugCommand
{
    /// <summary>
    /// The <see cref="Faction"/> that means the first faction hostile to the player's: the debug menu's "Spawn NPC (hostile)" row, whatever faction
    /// the record lists.
    /// </summary>
    public const string HostileFaction = "hostile";

    /// <summary>
    /// The spawn must aggro: its members get the "Attack enemies" goal (16) even though their synthetic template lists no packages (the debug menu's
    /// "Spawn NPC (hostile)" row).
    /// </summary>
    public bool Aggro { get; init; }
}

/// <summary>
/// The debug menu's Spawn window (docs/game/ui-input.md "Spawn window"): <see cref="Count"/> of record <see cref="Record"/> round <see cref="At"/>.
/// A SQUAD_TEMPLATE makes that many squads of it, each as the template plans it and run by its AI; a CHARACTER or ANIMAL_CHARACTER makes one
/// squad of that many, standing idle. <see cref="Faction"/> reads as <see cref="DebugSpawn.Faction"/> (null: the template's or record's own); in
/// the player's faction every member joins the player's squads as <see cref="DebugSpawn"/> does. <see cref="PopulationSystem"/> applies it.
/// </summary>
public sealed record DebugSpawnSquad(string Record, Vector2 At, string? Faction, int Count) : DebugCommand
{
    /// <summary>
    /// The most squads or characters one command makes; a larger count is cut to it.
    /// </summary>
    public const int MaxCount = 30;

    /// <summary>
    /// The spawn must aggro, as <see cref="DebugSpawn.Aggro"/>.
    /// </summary>
    public bool Aggro { get; init; }
}

/// <summary>
/// A building placed in the level editor (docs/game/level-editor.md "Simulation side"): <see cref="Building"/>, made by the host as the boot pass
/// makes a level building (<see cref="TownBuildingBuilder"/>), joins the building list of the town with placement id <see cref="Town"/> and is
/// registered as a loaded one (<see cref="TownEdits.Place"/>).
/// </summary>
public sealed record DebugPlaceBuilding(string Town, TownBuilding Building) : DebugCommand
{
    /// <summary>
    /// The key the building had before the level editor moved it (null: a new building): that one is taken out, its containers' contents go into
    /// the moved building's containers and the goods lying in its item slots go (the slots fill afresh).
    /// </summary>
    public string? MovedFrom { get; init; }

    /// <summary>
    /// The layout objects whose contents stay when the level editor changed the building's layouts: each one's id after the building's key
    /// (<c>/3</c>, <c>/exterior/0</c>) before, and what it is now. Null: the layouts are the same.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Pieces { get; init; }
}

/// <summary>
/// A weapon's maker (WEAPON_MANUFACTURER) and model (MATERIAL_SPECS_WEAPON) by record id or name, and its level; unset parts keep the item's.
/// </summary>
public sealed record DebugWeaponGrade(string? Maker, string? Model, int? Level)
{
    /// <summary>
    /// Sets <paramref name="item"/>'s company, material and level; false (with the reason in <paramref name="error"/>) when a record is not found.
    /// </summary>
    public bool Apply(GameDatabase db, Items.ItemInstance item, out string error)
    {
        error = "";
        GameRecord? maker = null, model = null;
        if (Maker is { Length: > 0 } && (maker = Find(db, Maker, FcsRecordType.WeaponManufacturer)) is null)
        {
            error = $"no WEAPON_MANUFACTURER '{Maker}'";
            return false;
        }

        if (Model is { Length: > 0 } && (model = Find(db, Model, FcsRecordType.MaterialSpecsWeapon)) is null)
        {
            error = $"no MATERIAL_SPECS_WEAPON '{Model}'";
            return false;
        }

        if (maker is not null) item.CompanyId = maker.StringId;
        if (model is not null) item.MaterialId = model.StringId;
        if (Level is { } level) item.Level = level;

        return true;
    }

    /// <summary>
    /// The record of <paramref name="type"/> whose id or name is <paramref name="key"/>.
    /// </summary>
    static GameRecord? Find(GameDatabase db, string key, FcsRecordType type) =>
        db.Find(key) is { } r && r.Type == type
            ? r
            : db.Records.Values.FirstOrDefault(x => x.Type == type && x.BaseName.Equals(key, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Lays a loose item of record <see cref="Record"/> (<see cref="Quantity"/> in a stack) on the ground at <see cref="At"/> turned <see cref="Yaw"/>
/// radians (agent-playtest control channel: place-item; the debug menu's Items window).
/// </summary>
public sealed record DebugPlaceItem(string Record, int Quantity, Vector3 At, float Yaw) : DebugCommand
{
    /// <summary>
    /// A weapon's exact grade (the console's <c>--maker</c>, <c>--model</c>, <c>--level</c>).
    /// </summary>
    public DebugWeaponGrade? Exact { get; init; }

    /// <summary>
    /// The quality (0 to 100) for the types that have one, set as <see cref="DebugGiveItem"/> sets it: armour's quality and level, a weapon's grade,
    /// a crossbow's and a limb's level; null: the record's defaults (or <see cref="Exact"/> alone).
    /// </summary>
    public int? Quality { get; init; }
}

/// <summary>
/// Puts items into the inventory of the container fixture <see cref="Container"/> (agent-playtest control channel: container-put); what does not fit
/// is reported.
/// </summary>
public sealed record DebugPutItem(string Container, string Record, int Quantity) : DebugCommand;

/// <summary>
/// A building cleared in the level editor, placed or loaded: leaves its town's list and registries (<see cref="TownEdits.Clear"/>). <see cref="Key"/>
/// is its <see cref="TownBuilding.Key"/>.
/// </summary>
public sealed record DebugClearBuilding(string Key) : DebugCommand
{
    /// <summary>
    /// The items lying in its item slots go with it (the level editor moved it and lays it out afresh, as a house furnished anew); else they stay on
    /// the ground.
    /// </summary>
    public bool TakeSlotItems { get; init; }
}

/// <summary>
/// A town of the level editor's Town Placement, new or standing elsewhere (docs/game/level-editor.md "Town placement"), with the zones its level
/// state lists. Its buildings follow as <see cref="DebugPlaceBuilding"/> (<see cref="TownEdits.PutTown"/>).
/// </summary>
public sealed record DebugPutTown(TownPlacement Town, IReadOnlyList<ZoneCoordinate> Zones) : DebugCommand;

/// <summary>
/// The town with placement id <see cref="Town"/> deleted in the level editor (<see cref="TownEdits.RemoveTown"/>).
/// </summary>
public sealed record DebugRemoveTown(string Town) : DebugCommand;

/// <summary>
/// Replaces the running world's road network with <see cref="Roads"/> (the level editor's Navmesh Tools, docs/game/level-editor.md).
/// </summary>
public sealed record DebugSetRoads(IReadOnlyList<RoadPath> Roads) : DebugCommand;

/// <summary>
/// The debug commands' work: the stat and heal cheats, explosions, kills, damage and the level editor's buildings.
/// </summary>
static class DebugCheats
{
    /// <summary>
    /// The cut of <see cref="DebugRemoveLimb"/>: the game's, without XP and not told to observers as surgery.
    /// </summary>
    static readonly LimbAmputation DebugCut = new() { Cause = LimbCause.Other, Experience = false };

    /// <summary>
    /// The value every stat gets with "Set stats to 1000": 10 x the normal maximum of 100.
    /// </summary>
    public const float Stat1000 = 1000;
    /// <summary>
    /// How often "Auto heal" heals: this many times a second (the tick is 1/30 s).
    /// </summary>
    public const int HealPerSecond = 5;
    /// <summary>
    /// How often the guard kills and heals: this many times a second.
    /// </summary>
    public const int GuardPerSecond = 4;
    /// <summary>
    /// The cut damage a "One-punch man mode" hit deals to the part it lands on: enough to kill through blood loss; a body that does not bleed is
    /// killed outright after the hit.
    /// </summary>
    public const float OnePunchDamage = 10000;

    /// <summary>
    /// How long one player character's work takes with "1s build" (a whole site) or "1s craft" (one item), in seconds.
    /// </summary>
    public const float FastWorkSeconds = 1;

    /// <summary>
    /// The "Set stats to 1000" upkeep (<see cref="PlayerSystem.SlowWorld"/>, every tick): raises the stats of each living player character of a
    /// faction with the cheat on that is not yet raised. A character that is dead, no longer a player character or met while its faction's cheat is off
    /// gets its own stats back, so nothing raised outlives the cheat, a death or a squad change; the save writes the kept values
    /// (<see cref="CharacterStats.WriteSave"/>).
    /// </summary>
    public static void StatsTick(World world, bool force = false)
    {
        var table = world.Characters;
        if (!force && !AnyFaction(world, static f => f.StatsTo1000)) return;

        for (int s = 0; s < table.HighWater; s++)
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { Stats: { } stats } cold) continue;
            bool wanted = cold.IsPlayer && cold.Medical is { Dead: false } && world.Players.OfCharacter(cold) is { StatsTo1000: true };
            if (wanted) stats.Boost(Stat1000);
            else stats.Unboost();
        }
    }

    /// <summary>
    /// The "Auto heal" upkeep (<see cref="PlayerSystem.SlowWorld"/>, every tick; heals on its cadence): heals each living player character of a
    /// faction with the cheat on (<see cref="MedicalState.Heal"/>: parts, blood, wounds and bleeding, knock-out; stumps and crushed limbs come back;
    /// hunger refilled).
    /// </summary>
    public static void HealTick(World world, PopulationData? data, CharacterAssembly? assembly, bool force = false)
    {
        if (!AnyFaction(world, static f => f.AutoHeal)) return;
        int cadence = (int)Math.Max(1, MathF.Round(1 / (world.TickSeconds * HealPerSecond)));
        if (!force && world.Tick % cadence != 0) return;
        var table = world.Characters;
        foreach (int s in table.Slots(ColdColumn.Player))
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { IsPlayer: true, Medical: { Dead: false } medical } cold) continue;
            if (world.Players.OfCharacter(cold) is { AutoHeal: true }) HealPlayer(world, data, assembly, table, s, cold, medical);
        }
    }

    /// <summary>
    /// Whether any human faction has the cheat <paramref name="on"/> says is on.
    /// </summary>
    static bool AnyFaction(World world, Func<PlayerFaction, bool> on)
    {
        foreach (var faction in world.Players.Factions)
        {
            if (on(faction)) return true;
        }

        return false;
    }

    /// <summary>
    /// The human faction of the seat that gave <paramref name="command"/>: what a cheat's switches, money, research and recruits belong to. The first
    /// faction for a seat not at the world (the gate admits none from a remote seat).
    /// </summary>
    static PlayerFaction FactionOf(World world, SimCommand command) => world.Players.SeatOf(command)?.Faction ?? world.Players.Factions[0];

    /// <summary>
    /// The heal of one living player character, shared by "Auto heal" and the guard: parts, limbs, blood, wounds, knock-out, hunger.
    /// </summary>
    static void HealPlayer(World world, PopulationData? data, CharacterAssembly? assembly, CharacterTable table, int slot, CharacterCold cold,
        MedicalState medical)
    {
        var id = table.IdOf(slot);
        if (data is not null && MedicalBody.Of(world, data, id) is ({ } body, var ctx))
        {
            if (body.RestoreLimbs()) assembly?.RefreshEquipment(cold);
            body.Heal(ctx);
        }

        medical.Hunger = MedicalState.MaxHunger;
    }

    /// <summary>
    /// The guard's upkeep (<see cref="PlayerSystem.SlowWorld"/>, every tick; acts on its cadence), for each human faction with its guard on.
    /// </summary>
    public static void GuardTick(World world, PopulationData? data, CharacterAssembly? assembly)
    {
        if (data is null || !AnyFaction(world, static f => f.Guard)) return;

        int cadence = (int)Math.Max(1, MathF.Round(1 / (world.TickSeconds * GuardPerSecond)));
        if (world.Tick % cadence != 0) return;

        foreach (var faction in world.Players.Factions)
        {
            if (faction.Guard) Guard(world, data, assembly, faction);
        }
    }

    /// <summary>
    /// One faction's guard: kills the hostile characters near its lead (<see cref="GuardLead"/>) through the same <see cref="DebugKillArea"/> test
    /// and kill as <c>kill --radius</c>, then heals the faction's living characters. A hostile animal that does not attack one of the faction's
    /// characters is spared without <c>--animals</c>.
    /// </summary>
    static void Guard(World world, PopulationData data, CharacterAssembly? assembly, PlayerFaction faction)
    {
        var table = world.Characters;
        int lead = GuardLead(world, faction);
        if (lead < 0) return;

        var centre = table.Next[lead].Position;
        float r2 = faction.GuardRadius * faction.GuardRadius;
        var combat = world.SystemOf<Combat.CombatSystem>();
        var aggro = world.SystemOf<Aggro.AggroSystem>();
        var memory = world.SystemOf<Dialogue.DialogueSystem>()?.Memory;
        var victims = new List<CharacterId>();
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { } cold) continue;
            if (cold.IsPlayer)
            {
                bool ours = world.Players.OfCharacter(cold) == faction;
                if (ours && cold.Medical is { Dead: false } medical) HealPlayer(world, data, assembly, table, s, cold, medical);
                continue;
            }

            bool animal = CharacterFacts.Animal(cold);
            if (!DebugKillArea.Hits(false, cold.Faction, faction.Index, animal, cold.Medical is { Dead: true }, faction.GuardAnimals)) continue;
            float dx = table.Next[s].Position.X - centre.X, dz = table.Next[s].Position.Z - centre.Z;
            if (dx * dx + dz * dz > r2) continue;
            bool fightsUs = combat?.FightsFaction(world, s, cold, faction) == true;
            if (!CharacterFacts.HostileToPlayer(world, faction.Index, memory, data.Relations, aggro?.SensesOf(s), s, cold, fightsUs)) continue;
            victims.Add(table.IdOf(s));
        }

        if (victims.Count > 0) Deaths.Kill(world, victims);
    }

    /// <summary>
    /// The slot of the guard's lead: the first living character of the faction a seat playing it has selected, else its first living character; -1
    /// when it has none.
    /// </summary>
    static int GuardLead(World world, PlayerFaction faction)
    {
        var table = world.Characters;
        foreach (var seat in world.Players.Seats)
        {
            if (seat.Faction != faction) continue;

            foreach (var picked in seat.Selection)
            {
                if (table.TryResolveNext(picked, out int s) && IsLivingMember(world, table.Cold(s), faction)) return s;
            }
        }

        for (int s = 0; s < table.HighWater; s++)
        {
            if (table.Next[s].Alive && IsLivingMember(world, table.Cold(s), faction)) return s;
        }

        return -1;
    }

    /// <summary>
    /// Whether <paramref name="cold"/> is a living character of <paramref name="faction"/>.
    /// </summary>
    static bool IsLivingMember(World world, CharacterCold? cold, PlayerFaction faction) =>
        cold is { IsPlayer: true, Medical: { Dead: false } } && world.Players.OfCharacter(cold) == faction;

    /// <summary>
    /// One cut of damage to a character (a body part chosen as a blow's, or the named one); what a hit does only on its events is done here.
    /// </summary>
    static bool Hurt(World world, PopulationData data, CharacterId id, float cut, string? partId)
    {
        var table = world.Characters;
        if (MedicalBody.Of(world, data, id) is not ({ } medical, var ctx) || DamagePart(medical, ctx, partId) is not (var part and >= 0)
            || !table.TryResolveNext(id, out int slot))
            return false;

        var events = new List<MedicalEvent>();
        medical.ApplyHit(part, new HitDamage(cut, 0, 0), ctx, events);
        foreach (var e in events)
        {
            if (e.Kind is MedicalEventKind.Died or MedicalEventKind.KnockedOut)
            {
                TaskStart.Stand(table, slot);
                table.Next[slot].Velocity = Vector3.Zero;
            }
            else if (e.Kind == MedicalEventKind.PartSevered)
                LimbCut.Apply(world, slot, table.Cold(slot)!, medical, e, new XpService(data.Bodies.Constants, data.BodyOptions), limbDrops: true);
            else if (e.Kind == MedicalEventKind.Decapitated) table.LimbsChanged.Enqueue((slot, -1, false));
        }

        return true;
    }

    /// <summary>
    /// Removes the named limb (or every limb when <see cref="DebugRemoveLimb.Part"/> is null) on each target character.
    /// </summary>
    static void RemoveLimb(World world, PopulationData data, DebugRemoveLimb command)
    {
        foreach (var id in command.Characters)
        {
            if (MedicalBody.Of(world, data, id) is not ({ } medical, _)) continue;

            foreach (var part in medical.Parts)
            {
                if (command.Part is null || part.Template.StringId == command.Part)
                    RemoveLimb(world, data, id, part.Template.LimbSlot);
            }
        }
    }

    /// <summary>
    /// Removes one limb: a prosthetic is taken off and dropped, an original or crushed limb is cut off, and a stump or non-limb is skipped.
    /// </summary>
    static void RemoveLimb(World world, PopulationData data, CharacterId id, int limbSlot)
    {
        if (!LimbSurgery.Detach(world, id, limbSlot, out var prosthetic))
        {
            LimbSurgery.Amputate(world, data, id, limbSlot, DebugCut);
            return;
        }

        if (prosthetic is not null && world.Characters.TryResolveNext(id, out int slot))
            world.GroundItems.Drop(prosthetic, world.Characters.Next[slot].Position, 0);
    }

    /// <summary>
    /// How long the explosion keeps a survivor out, in character seconds.
    /// </summary>
    const float ExplodeKnockOutSeconds = 30;

    /// <summary>
    /// Damage and throw share at the radius edge (1 at the centre, linear between), so the whole radius is affected, not a small core.
    /// </summary>
    internal const float ExplodeEdgeFalloff = 0.35f;

    /// <summary>
    /// Smallest throw speed (world units/s) given to anyone in range, capped at the blast's own force: about 2.7 m of flight for a human, so the
    /// outer ring visibly moves.
    /// </summary>
    const float ExplodeMinThrow = 30;

    /// <summary>
    /// Sets off <paramref name="blast"/> (<see cref="DebugExplode"/>); non-finite numbers do nothing.
    /// </summary>
    static void Explode(World world, PopulationData data, DebugExplode blast)
    {
        // non-finite input would poison positions and health: no-op
        if (!float.IsFinite(blast.Radius) || !float.IsFinite(blast.Force) || !float.IsFinite(blast.Damage) || !float.IsFinite(blast.At.X)
            || !float.IsFinite(blast.At.Y))
            return;

        var table = world.Characters;
        var combat = world.SystemOf<Combat.CombatSystem>();
        int own = FactionOf(world, blast).Index;   // the giving seat's faction is spared without --squad
        float radius = MathF.Max(blast.Radius, 0.01f);
        int hit = 0, knocked = 0, thrown = 0, killed = 0;
        var events = new List<MedicalEvent>();
        var targets = new List<(CharacterId Id, int Slot, float Falloff, Vector2 Away, bool Dead, float Share)>();
        float nearest = float.MaxValue, nearestY = 0;
        int squadNear = 0;
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { } cold || cold.Medical is null) continue;
            if (!blast.Squad && !DebugKillArea.Hits(cold.IsPlayer, cold.Faction, own, false, false, true))
            {
                if (Vector2.Distance(new Vector2(table.Next[s].Position.X, table.Next[s].Position.Z), blast.At) <= radius) squadNear++;
                continue;
            }

            var offset = new Vector2(table.Next[s].Position.X - blast.At.X, table.Next[s].Position.Z - blast.At.Y);
            float d = offset.Length();
            if (d < nearest) (nearest, nearestY) = (d, table.Next[s].Position.Y);
            if (d > radius) continue;
            targets.Add((table.IdOf(s), s, 1 - (1 - ExplodeEdgeFalloff) * d / radius, d > 1e-3f ? offset / d : new Vector2(1, 0), cold.Medical.Dead,
                d / radius));
        }

        var bands = new int[3];
        foreach (var (id, slot, falloff, away, wasDead, share) in targets)
        {
            if (table.Cold(slot) is not { Medical: { } medical } cold) continue;
            if (!wasDead)
            {
                hit++;
                bands[share < 1f / 3 ? 0 : share < 2f / 3 ? 1 : 2]++;
                Hurt(world, data, id, blast.Damage * falloff, null);
                if (!medical.Dead && !medical.Incapacitated)
                {
                    events.Clear();
                    medical.KnockOut(ExplodeKnockOutSeconds, events);
                    if (events.Count > 0) { TaskStart.Stand(table, slot); table.Next[slot].Velocity = Vector3.Zero; }
                }

                if (medical.Dead) killed++; else if (medical.Incapacitated) knocked++;
            }

            // Everyone down (just now, before, or dead) is thrown, ragdolled or not (CombatSystem.Blast).
            if (combat is not null && combat.Blast(cold, away, MathF.Max(blast.Force * falloff, MathF.Min(blast.Force, ExplodeMinThrow)))) thrown++;
        }

        string where = $"{blast.At.X:0},{blast.At.Y:0}{(blast.On.Length > 0 ? $" (on {blast.On})" : "")} r={radius:0.#}, "
            + $"{ExplodeLevels.Label(blast.Level)}";
        if (hit == 0 && thrown == 0)
        {
            world.Post(blast, squadNear > 0
                ? $"Explode at {where}: nobody to hit; only your own squad ({squadNear}) is in range (--squad includes it)"
                : $"Explode at {where}: nobody in range{(nearest < float.MaxValue ? $" (nearest living character {nearest:0} m away)" : "")}; "
                    + "--squad includes your own");
        }
        else
        {
            world.Post(blast, $"Explode at {where}: {hit} hit ({bands[0]} within r/3, {bands[1]} within 2r/3, {bands[2]} outer), {knocked} knocked out, "
                + $"{thrown} thrown, {killed} killed.");
        }

        MarkCentre(world, blast, nearest, nearestY);
    }

    /// <summary>
    /// A visible mark at the blast's centre: a ring of blood splashes (display only; needs the Blood setting on), on the nearest character's height.
    /// </summary>
    static void MarkCentre(World world, DebugExplode blast, float nearest, float nearestY)
    {
        if (world.BloodMarks is { } marks)
        {
            var centre = new Vector3(blast.At.X, nearest < float.MaxValue ? nearestY : 0, blast.At.Y);
            for (int k = 0; k < 8; k++)
            {
                float a = k * MathF.PI / 4;
                var splash = new Vector2(StrictMathF.Cos(a), StrictMathF.Sin(a)) * 3;
                marks.Enqueue(new BloodMark(BloodMarkKind.Splash, default, centre, splash, 1, 0x8A0303));
            }
        }
    }

    /// <summary>
    /// Carries out one debug command; one that needs the population data does nothing without it.
    /// </summary>
    public static void Apply(World world, PopulationData? data, CharacterAssembly? assembly, DebugCommand command)
    {
        var table = world.Characters;
        switch (command)
        {
            case DebugPlaceBuilding place when data is not null:
                TownEdits.Place(world, data, place.Town, place.Building, place.MovedFrom, place.Pieces);
                break;
            case DebugClearBuilding clear when data is not null:
                TownEdits.Clear(world, data, clear.Key, clear.TakeSlotItems);
                break;
            case DebugClearItems clear:
                ClearItems(world, clear);
                break;
            case DebugPutTown put when data is not null:
                TownEdits.PutTown(world, data, put.Town, put.Zones);
                break;
            case DebugRemoveTown remove when data is not null:
                TownEdits.RemoveTown(world, data, remove.Town);
                break;
            case DebugSetRoads roads when data is not null:
                data.SetRoads(new Towns.RoadNetwork(roads.Roads));
                break;
            case DebugPlaceItem lay when data is not null:
                if (data.Items.Create(lay.Record, lay.Quantity) is not { } laid)
                {
                    world.Post(lay, $"No item record {lay.Record}.");
                    break;
                }

                if (lay.Quality is { } layQuality)
                {
                    if (!SetQuality(world, lay, data, lay.Exact, layQuality, laid)) break;
                }
                else if (lay.Exact?.Apply(data.Db, laid, out string bad) == false)
                {
                    world.Post(lay, bad);
                    break;
                }

                world.GroundItems.Place(laid, lay.At, lay.Yaw, null, -1);
                break;
            case DebugPutItem put when data is not null:
                Put(world, data, put);
                break;
            case DebugChristmas christmas:
                christmas.Apply(world);
                break;
            case DebugMoney money:
                var payee = FactionOf(world, money);
                long before = payee.Money;
                payee.Money = Math.Max(0, before + money.Delta);
                long actual = payee.Money - before;
                if (actual != 0)
                {
                    world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick,
                        actual > 0 ? Trading.EconomyFlowKind.Inflow : Trading.EconomyFlowKind.Outflow,
                        Trading.EconomySource.AdminDebug,
                        Math.Abs(actual),
                        actual > 0 ? -1 : payee.Index,
                        actual > 0 ? payee.Index : -1));
                }
                break;
            case DebugTeleport teleport:
                Teleport(world, teleport);
                break;
            case DebugHeal heal when data is not null:
                Heal(world, data, assembly, heal);
                break;
            case DebugHealArea healArea when data is not null:
                HealArea(world, data, assembly, healArea);
                break;
            case DebugResuscitate resuscitate when data is not null:
                Resuscitate(world, data, assembly, resuscitate);
                break;
            case DebugSetHunger hunger:
                SetHunger(world, hunger);
                break;
            case DebugMaxSkills max:
                MaxSkills(world, max);
                break;
            case DebugAnimalAge age:
                AnimalAge(world, age);
                break;
            case DebugSetStats set:
                SetStats(world, set);
                break;
            case DebugSetModSkills modSkills:
                SetModSkills(world, modSkills);
                break;
            case DebugSetStatValues values:
                SetStatValues(world, values);
                break;
            case DebugRecruit recruit when data is not null:
                Recruit(world, data, recruit);
                break;
            case DebugDamage damage when data is not null:
                foreach (var id in damage.Characters) Hurt(world, data, id, damage.Cut, damage.Part);
                break;
            case DebugRemoveLimb remove when data is not null:
                RemoveLimb(world, data, remove);
                break;
            case DebugExplode blast when data is not null:
                Explode(world, data, blast);
                break;
            case DebugForceHits force when data is not null:
                data.BodyOptions.ForcedHitPart = force.Part;
                break;
            case DebugDamageMultiplier multiplier when data is not null:
                data.BodyOptions.GlobalDamageMultiplier = multiplier.Multiplier;
                break;
            case DebugSetRelation relation when data is not null:
                SetRelation(world, data, relation);
                break;
            case DebugClearBounties clear:
                world.Post(clear, $"Bounties cleared: {ClearBounties(world, clear)}.");
                break;
            case DebugKill kill when data is not null:
                Deaths.Kill(world, kill.Characters);
                break;
            case DebugKnockOut knock:
                KnockOut(world, knock);
                break;
            case DebugWake wake:
                Wake(world, wake);
                break;
            case DebugSay say:
                if (table.TryResolveNext(say.Speaker, out _)) world.Bark(say.Speaker, say.Text);
                break;
            case DebugDiscoverTowns discover when data is not null:
                DiscoverTowns(world, data, discover);
                break;
            case DebugSetWeather weather:
                SetWeather(world, data, weather);
                break;
            case DebugUnlockResearch unlock when data is not null:
                world.Post(unlock, $"Research unlocked: {FactionOf(world, unlock).Research.CompleteAll(data.Db)} finished.");
                break;
            case DebugResearch tech when data is not null:
                ApplyResearch(world, data, tech);
                break;
            case DebugStripItems strip:
                Strip(world, assembly, strip);
                break;
            case DebugGiveItem give when data is not null:
                Give(world, data, assembly, give);
                break;
            default:
                ApplyPlayerSwitch(world, data, assembly, command);
                break;
        }
    }

    /// <summary>
    /// Applies the debug menu's faction-wide switches (stats 1000, auto heal, instant move, one punch, no stumbling, gigachadmode, guard) to the
    /// giving seat's faction; other commands are left alone.
    /// </summary>
    private static void ApplyPlayerSwitch(World world, PopulationData? data, CharacterAssembly? assembly, DebugCommand command)
    {
        var faction = FactionOf(world, command);
        switch (command)
        {
            case DebugStats1000 stats:
                faction.StatsTo1000 = stats.On;
                StatsTick(world, force: true);   // on: boosted at once; off: every raised character gets its stats back
                break;
            case DebugAutoHeal autoHeal:
                faction.AutoHeal = autoHeal.On;
                HealTick(world, data, assembly, force: true);   // on: healed at once
                break;
            case DebugInstantMove instant:
                faction.InstantMove = instant.On;
                break;
            case DebugOnePunch onePunch:
                faction.OnePunch = onePunch.On;
                break;
            case DebugNoStumble noStumble:
                faction.NoStumble = noStumble.On;
                break;
            case DebugFastBuild fastBuild:
                faction.FastBuild = fastBuild.On;
                break;
            case DebugFastCraft fastCraft:
                faction.FastCraft = fastCraft.On;
                break;
            case DebugFreeBuild freeBuild:
                faction.FreeBuild = freeBuild.On;
                break;
            case DebugHideName hideName:
                if (world.Players.SeatOf(hideName) is { } hideSeat) hideSeat.HideName = hideName.On;
                break;
            case DebugControlNpcs controlNpcs:
                if (world.Players.SeatOf(controlNpcs) is { } controlSeat)
                {
                    controlSeat.ControlNpcs = controlNpcs.On;
                    if (!controlNpcs.On) PruneNpcSelection(world, controlSeat);
                }
                break;
            case DebugGigachadmode chad:
                (faction.StatsTo1000, faction.AutoHeal) = (chad.On, chad.On);
                StatsTick(world, force: true);   // on: boosted and healed at once; off: every raised character gets its stats back
                HealTick(world, data, assembly, force: true);
                break;
            case DebugGuard guard:
                (faction.Guard, faction.GuardRadius, faction.GuardAnimals) = (guard.On, guard.Radius, guard.Animals);
                break;
        }
    }

    /// <summary>
    /// Removes any non-player characters from <paramref name="seat"/>'s selection when admin NPC control is turned off.
    /// </summary>
    internal static void PruneNpcSelection(World world, PlayerSeat seat)
    {
        var table = world.Characters;
        seat.Selection.RemoveAll(id => !table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { IsPlayer: true });
    }

    /// <summary>
    /// Removes eligible corpses and severed limbs on the ground; must run in <see cref="TablePhase.Commit"/>.
    /// Returns the number of corpses and severed limbs removed.
    /// </summary>
    internal static (int Corpses, int Limbs) ClearCorpses(World world, DebugClearCorpses clear)
    {
        if (!float.IsFinite(clear.Radius) || (clear.At is { } check && (!float.IsFinite(check.X) || !float.IsFinite(check.Y))))
            return (0, 0);

        bool bounded = clear.At is { } centre && clear.Radius > 0;
        float r2 = clear.Radius * clear.Radius;
        var table = world.Characters;
        var corpses = new List<CharacterId>();
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { Medical.Dead: true } cold) continue;
            if (cold.IsPlayer && !clear.IncludePlayers) continue;
            if (!cold.CarriedBy.IsNone || cold.InSomething != Locks.HeldState.None) continue;
            if (bounded && !WithinRadius(table.Next[s].Position, clear.At!.Value, r2)) continue;

            corpses.Add(table.IdOf(s));
        }

        foreach (var id in corpses) Deaths.RemoveBody(world, id);

        int limbs = world.GroundItems.RemoveAll(g => g.Item.ItemFunction == Items.FeedSystem.LimbFunction
            && (!bounded || WithinRadius(g.Position, clear.At!.Value, r2)));

        world.Post(clear, $"Cleared {corpses.Count} corpse(s) and {limbs} severed limb(s).");
        return (corpses.Count, limbs);
    }

    /// <summary>
    /// Operator-step variant of <see cref="ClearCorpses"/> for RCON and web console calls between ticks.
    /// </summary>
    internal static (int Corpses, int Limbs) ClearCorpsesOperator(World world, DebugClearCorpses clear)
    {
        (int Corpses, int Limbs) result = default;
        world.RunOperatorStep(() =>
        {
            world.Characters.Phase = TablePhase.Commit;
            result = ClearCorpses(world, clear);
        });
        return result;
    }

    /// <summary>
    /// Removes dropped loose items on the ground (skipping building item-slot and camp/nest items). Returns how many items were removed.
    /// </summary>
    internal static int ClearItems(World world, DebugClearItems clear)
    {
        if (!float.IsFinite(clear.Radius) || (clear.At is { } check && (!float.IsFinite(check.X) || !float.IsFinite(check.Y))))
            return 0;

        bool bounded = clear.At is { } centre && clear.Radius > 0;
        float r2 = clear.Radius * clear.Radius;
        int items = world.GroundItems.RemoveAll(g => g.Slot is null && g.Camp is null
            && (!bounded || WithinRadius(g.Position, clear.At!.Value, r2)));

        world.Post(clear, $"Cleared {items} dropped item(s).");
        return items;
    }

    /// <summary>
    /// Operator-step variant of <see cref="ClearItems"/> for RCON and web console calls between ticks.
    /// </summary>
    internal static int ClearItemsOperator(World world, DebugClearItems clear)
    {
        int result = 0;
        world.RunOperatorStep(() => result = ClearItems(world, clear));
        return result;
    }

    /// <summary>
    /// Whether <paramref name="position"/> lies within squared horizontal distance <paramref name="radiusSquared"/> of <paramref name="centre"/>.
    /// </summary>
    static bool WithinRadius(Vector3 position, Vector2 centre, float radiusSquared)
    {
        float dx = position.X - centre.X, dz = position.Z - centre.Y;
        return dx * dx + dz * dz <= radiusSquared;
    }

    /// <summary>
    /// The debug menu's Discover all towns row: every placed town the giving seat's faction has not discovered becomes discovered and recently
    /// discovered (not explored, so walking in still meets its faction), as a map item's do (<see cref="Items.MapItems.Read"/>); nests are left out.
    /// </summary>
    static void DiscoverTowns(World world, PopulationData data, DebugDiscoverTowns discover)
    {
        var faction = FactionOf(world, discover);
        int found = 0;
        foreach (var site in data.Sites)
        {
            if (!Items.MapItems.OnMap(site) || Items.MapItems.Discovered(faction.Towns, site)) continue;

            faction.Know(site.Index, TownKnowledge.Discovered | TownKnowledge.Recent);
            found++;
        }

        world.Post(discover, $"{found} location(s) added to the map.");
    }

    /// <summary>
    /// The debug menu's Weather row: forces the world's weather to the picked WEATHER record, or returns to each region's schedule when
    /// <see cref="DebugSetWeather.WeatherId"/> is null; an unknown or non-WEATHER record id is ignored.
    /// </summary>
    static void SetWeather(World world, PopulationData? data, DebugSetWeather command)
    {
        if (command.WeatherId is null)
        {
            world.ForcedWeatherId = null;
            world.ForcedWeatherRevision++;
            world.Post(command, "Weather returned to the region schedule.");
            return;
        }

        if (data?.Db.Find(command.WeatherId) is not { Type: FcsRecordType.Weather } record) return;

        world.ForcedWeatherId = record.StringId;
        world.ForcedWeatherRevision++;
        world.Post(command, $"Weather set to {record.Name}.");
    }

    /// <summary>
    /// The debug menu's Recruit row: the character joins the giving seat's faction and active squad when <see cref="DialogueSystem.RecruitRefusal"/>
    /// allows it, and the result reaches that faction's message log.
    /// </summary>
    static void Recruit(World world, PopulationData data, DebugRecruit recruit)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(recruit.Character, out int slot) || world.Players.SeatOf(recruit) is not { } seat) return;

        if (DialogueSystem.RecruitRefusal(world, data, recruit.Character, seat) is { } refusal)
        {
            world.Post(recruit, refusal);
            return;
        }

        if (DialogueSystem.JoinPlayer(world, data, slot, seat))
            world.Post(recruit, $"{table.Cold(slot)!.Name} joined your squad.");
    }

    /// <summary>
    /// Puts the characters at the target, standing, 10 apart along x, on the ground there. A downed one's ragdoll is dropped, so it settles afresh there
    /// and gets up there, not where it fell.
    /// </summary>
    static void Teleport(World world, DebugTeleport teleport)
    {
        var table = world.Characters;
        var who = world.Ordered(teleport, teleport.Characters);
        int k = 0;
        foreach (var id in who)
        {
            if (!table.TryResolveNext(id, out int slot)) continue;
            float x = teleport.Target.X + 10 * k++, z = teleport.Target.Z;
            TaskStart.Stand(table, slot);
            world.SystemOf<Ragdolls.RagdollSystem>()?.Drop(id);
            table.Next[slot].Position = new Vector3(x, world.Walkability.GroundHeight(x, z, teleport.Target.Y), z);
            table.Next[slot].Velocity = Vector3.Zero;
        }
    }

    /// <summary>
    /// Heals one character (<paramref name="limbs"/>: its lost and crushed limbs come back first). Returns true when the character exists and is
    /// alive.
    /// </summary>
    static bool HealOne(World world, PopulationData data, CharacterAssembly? assembly, CharacterId id, bool limbs)
    {
        if (MedicalBody.Of(world, data, id) is not ({ Dead: false } medical, var ctx)) return false;

        // The look and kit follow the limbs (boots, two-handed holds), as after a prosthetic is fitted.
        if (limbs && medical.RestoreLimbs() && world.Characters.TryResolveNext(id, out int healed))
            assembly?.RefreshEquipment(world.Characters.Cold(healed)!);

        medical.Heal(ctx);
        return true;
    }

    /// <summary>
    /// Heals the characters (their limbs too when asked).
    /// </summary>
    static void Heal(World world, PopulationData data, CharacterAssembly? assembly, DebugHeal heal)
    {
        foreach (var id in heal.Characters) HealOne(world, data, assembly, id, heal.Limbs);
    }

    /// <summary>
    /// Heals every living character (players, NPCs and animals) within <paramref name="area"/>'s radius of its centre on the ground plane;
    /// non-finite numbers do nothing.
    /// </summary>
    static void HealArea(World world, PopulationData data, CharacterAssembly? assembly, DebugHealArea area)
    {
        if (!float.IsFinite(area.Radius) || !float.IsFinite(area.At.X) || !float.IsFinite(area.At.Y)) return;

        var table = world.Characters;
        float radius = Math.Clamp(area.Radius, 0.01f, 2000f);
        float radiusSq = radius * radius;
        int healed = 0;
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { Medical: { Dead: false } }) continue;

            var pos = table.Next[s].Position;
            float dx = pos.X - area.At.X, dz = pos.Z - area.At.Y;
            if (dx * dx + dz * dz > radiusSq) continue;

            if (HealOne(world, data, assembly, table.IdOf(s), area.Limbs)) healed++;
        }

        string where = $"{area.At.X:0},{area.At.Y:0}{(area.On.Length > 0 ? $" (on {area.On})" : "")} r={radius:0.#}";
        string suffix = area.Limbs ? ", limbs restored" : "";
        world.Post(area, healed == 0
            ? $"Heal area at {where}: nobody living in range."
            : $"Heal area at {where}: healed {healed}{(healed == 1 ? " character" : " characters")}{suffix}.");
    }

    /// <summary>
    /// Brings dead characters back to life, clearing corpse state, returning player characters from the dead squad, and reviving squad/unique state.
    /// </summary>
    static void Resuscitate(World world, PopulationData data, CharacterAssembly? assembly, DebugResuscitate command)
    {
        var table = world.Characters;
        foreach (var id in command.Characters)
        {
            if (MedicalBody.Of(world, data, id) is not ({ } medical, var ctx) || !table.TryResolveNext(id, out int slot))
                continue;
            if (table.Cold(slot) is not { } cold) continue;

            bool wasDecapitated = medical.Decapitated;
            if (!medical.Resuscitate(ctx)) continue;

            cold.DiedTick = -1;
            cold.DiedEarlierTicks = 0;
            cold.HasFlies = false;
            cold.Burst = null;

            if (wasDecapitated) assembly?.RefreshEquipment(cold);

            if (cold.CarriedBy.IsNone && cold.InSomething == Locks.HeldState.None)
            {
                TaskStart.Stand(table, slot);
                table.Next[slot].Velocity = Vector3.Zero;
            }

            SquadManagement.RestoreFromDeadSquad(world, data, id, slot, cold);
            RestoreLivingSquad(world, id, cold);

            if (!cold.FormerUnique && world.Uniques.RecordOf(id) is { } uniqueId)
                world.Uniques.Revive(uniqueId);
        }
    }

    /// <summary>
    /// Restores squad leader and platoon life flags when an NPC or non-buried character is resuscitated.
    /// </summary>
    static void RestoreLivingSquad(World world, CharacterId id, CharacterCold cold)
    {
        if (world.Squads.Find(cold.SquadId) is not { Dead: false } squad) return;

        if (squad.Leader.IsNone) squad.Leader = id;

        if (squad.PlatoonId >= 0 && world.Platoons.Find(squad.PlatoonId) is { } platoon)
        {
            platoon.Dead = false;
            platoon.Regenerate = false;
        }
    }

    /// <summary>
    /// Sets every stat of the characters to 100.
    /// </summary>
    static void MaxSkills(World world, DebugMaxSkills max)
    {
        var table = world.Characters;
        foreach (var id in max.Characters)
        {
            if (table.TryResolveNext(id, out int skilled) && table.Cold(skilled)?.Stats is { } stats)
                for (var s = StatsEnumerated.None + 1; s < StatsEnumerated.End; s++) stats[s] = 100;
        }
    }

    /// <summary>
    /// Reads or edits animal ages and posts the trader-style age row for each target. A stale id never falls back to another character.
    /// </summary>
    static void AnimalAge(World world, DebugAnimalAge command)
    {
        if (command.Age is { } value && (!float.IsFinite(value) || value < 0 || value > 1.5f))
        {
            world.Post(command, "animalage: age must be a fraction from 0 to 1.5 (adult = 1)");
            return;
        }

        var table = world.Characters;
        foreach (var id in command.Characters)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold)
            {
                world.Post(command, $"animalage: no character c:{id.Slot}.{id.Generation}");
                continue;
            }
            if (cold.Animal is null)
            {
                world.Post(command, $"animalage: {cold.Name}: skipped (not an animal)");
                continue;
            }
            if (cold.Stats is null || cold.Medical is null)
            {
                world.Post(command, $"animalage: {cold.Name}: skipped (animal body unavailable)");
                continue;
            }

            if (command.Age is { } age) BodySystem.SetAnimalAge(cold, age, refreshLook: true);
            string word = Loc.Tr(AnimalData.AgeWord(cold.Age));
            string number = ((int)(cold.Age * 100)).ToString(CultureInfo.InvariantCulture);
            world.Post(command, $"animalage: {cold.Name}: {word} ({number})");
        }
    }

    /// <summary>
    /// Sets the given stats of the characters to the value.
    /// </summary>
    static void SetStats(World world, DebugSetStats set)
    {
        var table = world.Characters;
        foreach (var id in set.Characters)
        {
            if (table.TryResolveNext(id, out int slot) && table.Cold(slot)?.Stats is { } stats)
                foreach (var stat in set.Stats) stats[stat] = set.Value;
        }
    }

    /// <summary>
    /// Sets the given code mods' skills of the characters to the value.
    /// </summary>
    static void SetModSkills(World world, DebugSetModSkills set)
    {
        var skills = ModSkills.All.Where(s => set.Skills.Contains(s.Id)).ToArray();
        if (skills.Length == 0) return;

        var table = world.Characters;
        foreach (var id in set.Characters)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot)?.Stats is not { } stats) continue;

            foreach (var skill in skills) skill.Set(stats, set.Value);
        }
    }

    /// <summary>
    /// Sets each of the given stats and code mods' skills of the characters to its own value.
    /// </summary>
    static void SetStatValues(World world, DebugSetStatValues set)
    {
        var skills = ModSkills.All.Where(s => set.ModSkills.ContainsKey(s.Id)).ToArray();
        var table = world.Characters;
        foreach (var id in set.Characters)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot)?.Stats is not { } stats) continue;

            foreach (var (stat, value) in set.Stats) SetStat(stats, stat, value);
            foreach (var skill in skills) skill.Set(stats, set.ModSkills[skill.Id]);
        }
    }

    /// <summary>
    /// Sets one stat (built-in or code mod skill) on <paramref name="stats"/> when <paramref name="value"/> is finite.
    /// </summary>
    internal static void SetStat(CharacterStats stats, StatsEnumerated stat, float value)
    {
        if (stat == StatsEnumerated.None || !float.IsFinite(value)) return;
        stats[stat] = value;
    }

    /// <summary>
    /// Sets hunger and clears undigested food so the next feeding check can act on the new value.
    /// </summary>
    static void SetHunger(World world, DebugSetHunger command)
    {
        if (command.Value is < 1 or > 300) return;

        var table = world.Characters;
        foreach (var id in command.Characters)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot)?.Medical is not { Dead: false } medical) continue;

            medical.Hunger = command.Value / 100f;
            medical.Fed = 0;
        }
    }

    /// <summary>
    /// Knocks the characters out for the given seconds; one that goes down stands still.
    /// </summary>
    static void KnockOut(World world, DebugKnockOut knock)
    {
        var table = world.Characters;
        var knocks = new List<MedicalEvent>();
        foreach (var id in knock.Characters)
        {
            if (!table.TryResolveNext(id, out int down) || table.Cold(down)?.Medical is not { } m) continue;
            knocks.Clear();
            m.KnockOut(knock.Seconds, knocks);
            if (knocks.Count > 0) { TaskStart.Stand(table, down); table.Next[down].Velocity = Vector3.Zero; }
        }
    }

    /// <summary>
    /// Wakes the characters up.
    /// </summary>
    static void Wake(World world, DebugWake wake)
    {
        var table = world.Characters;
        foreach (var id in wake.Characters)
        {
            if (table.TryResolveNext(id, out int up) && table.Cold(up)?.Medical is { } sleeper && sleeper.WakeUp())
                table.Next[up].Velocity = Vector3.Zero;
        }
    }

    /// <summary>
    /// Destroys the character's backpack, or everything it carries but its limbs and locked-on items; nothing is dropped.
    /// </summary>
    static void Strip(World world, CharacterAssembly? assembly, DebugStripItems strip)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(strip.Character, out int stripped) || table.Cold(stripped)?.Inventory is not { } carried) return;
        int gone = carried.Items.RemoveAll(i => strip.BackpackOnly
            ? i.Section == "backpack_attach"
            : !Items.InventoryCommands.IsLimbSection(i.Section) && !i.LockedOn);
        assembly?.RefreshEquipment(table.Cold(stripped)!);
        world.Post(strip, strip.BackpackOnly
            ? (gone > 0 ? "Backpack removed and destroyed with its contents (nothing dropped)." : "No backpack worn.")
            : $"Inventory cleared: {gone} items destroyed (nothing dropped).");
    }

    /// <summary>
    /// Puts a new item into a registered container.
    /// </summary>
    static void Put(World world, PopulationData data, DebugPutItem put)
    {
        if (world.Fixtures.Find(put.Container) is not { Contents: { } box })
        {
            world.Post(put, $"No container {put.Container}.");
            return;
        }

        if (data.Items.Create(put.Record, put.Quantity) is not { } stored)
        {
            world.Post(put, $"No item record {put.Record}.");
            return;
        }

        if (!box.Add(stored)) world.Post(put, $"{put.Quantity} x {stored.Name} did not fit into {put.Container}.");
    }

    /// <summary>
    /// Gives the character an item at the given quality, worn when asked and its slot allows; the rest goes to the grids, else the ground. A live
    /// animal's shut grid takes none, only its worn bag does (<see cref="Items.InventoryCommands.MainClosed"/>, as every auto-add).
    /// </summary>
    static void Give(World world, PopulationData data, CharacterAssembly? assembly, DebugGiveItem give)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(give.Character, out int owner) || table.Cold(owner)?.Inventory is not { } inventory) return;
        if (data.Items.Create(give.Record, give.Quantity) is not { } item)
        {
            world.Post(give, $"No item record {give.Record}.");
            return;
        }

        if (!SetQuality(world, give, data, give.Exact, give.Quality, item)) return;

        var wearer = table.Cold(owner);
        bool shut = Items.InventoryCommands.MainClosed(wearer);
        if (give.Equip && item.Type == FcsRecordType.Container && item.Contents is not null)
        {
            WearBackpack(world, give, assembly, inventory, item, wearer);
            return;
        }

        // With equip a prosthetic is fitted onto its stump (a limb still there stays: remove it first).
        bool fitted = give.Equip && Items.InventoryCommands.TryFitLimb(inventory, item.WithQuantity(1), wearer!, data.Items) == true;
        bool worn = fitted || Items.InventoryCommands.TryEquip(inventory, item.WithQuantity(1), wearer);
        if (!worn && give.Equip && item.Type is FcsRecordType.Armour or FcsRecordType.Item
            && Items.InventoryCommands.IsEquipmentSection(item.EquipmentSection)
            && item.EquipmentSection is not ("back" or "hip" or "backpack_attach")
            && inventory.Items.Find(i => i.Section == item.EquipmentSection) is { } displaced)
        {
            // The slot is taken: take the worn item off, wear the new one, give the old one a place in the grids; with no room nothing
            // changes and nothing is dropped.
            if (!inventory.HasRoomFor(displaced, shut))
            {
                world.Post(give, $"{item.Name} not worn: the worn {displaced.Name} has no room in the grids (strip the inventory first); "
                    + "nothing dropped.");
                return;
            }

            worn = SwapWorn(world, give, inventory, item, displaced, wearer, shut);
        }

        if (worn)
        {
            // One unit is worn when its slot is free (as the trade window's right click); the rest of a stack goes to the grids.
            assembly?.RefreshEquipment(table.Cold(owner)!);
            if (item.Quantity == 1) return;
            item = item.WithQuantity(item.Quantity - 1);
        }

        if (inventory.Add(item, shut)) return;
        if (give.Equip)
        {
            world.Post(give, $"{item.Quantity} x {item.Name} did not fit; not given (nothing dropped).");
            return;
        }

        world.GroundItems.Drop(item, table.Next[owner].Position, 0);
        world.Post(give, $"{item.Quantity} x {item.Name} did not fit; dropped on the ground.");
    }

    /// <summary>
    /// The given quality: an armour's quality and level, a weapon's grade (model and level), another graded item's level; a weapon or crossbow
    /// given an exact grade takes that instead. False (the reason posted) when the exact grade names a record that is not there.
    /// </summary>
    static bool SetQuality(World world, SimCommand command, PopulationData data, DebugWeaponGrade? exact, int quality, Items.ItemInstance item)
    {
        if (ApplyQuality(data, exact, quality, item, out string bad)) return true;

        world.Post(command, bad);
        return false;
    }

    /// <summary>
    /// <see cref="SetQuality"/> without a world: false with the reason in <paramref name="error"/> when the exact grade names a record that is not
    /// there.
    /// </summary>
    internal static bool ApplyQuality(PopulationData data, DebugWeaponGrade? exact, int quality, Items.ItemInstance item, out string error)
    {
        error = "";
        if (exact is not null && item.Type is FcsRecordType.Weapon or FcsRecordType.Crossbow) return exact.Apply(data.Db, item, out error);

        if (item.Type == FcsRecordType.Armour)
            (item.Quality, item.Level) = (Math.Clamp(quality, 0, 100), Math.Clamp(quality, 0, 100));
        else if (item.Type == FcsRecordType.Weapon && DebugGiveItem.Grade(data.Db, quality) is { } grade) DebugGiveItem.SetGrade(item, grade);
        else if (DebugGiveItem.QualityTypes.Contains(item.Type)) item.Level = Math.Clamp(quality, 0, 100);

        return true;
    }

    /// <summary>
    /// A backpack: worn in the attach slot when it is free (strip or `unequip backpack` first); never put into the grids or dropped.
    /// </summary>
    static void WearBackpack(World world, SimCommand command, CharacterAssembly? assembly, Items.Inventory inventory, Items.ItemInstance item,
        CharacterCold? wearer)
    {
        if (inventory.Backpack is not null)
        {
            world.Post(command, $"{item.Name} not worn: a backpack is already worn (remove it first); nothing dropped.");
            return;
        }

        (item.Section, item.X, item.Y) = ("backpack_attach", 0, 0);
        inventory.Items.Add(item.WithQuantity(1));
        assembly?.RefreshEquipment(wearer!);
    }

    /// <summary>
    /// Takes the worn item off its slot and wears the new one; the old one goes back when the new one does not fit, else to the grids (destroyed
    /// when it does not fit them; only the bag when the main grid is <paramref name="shut"/>). Returns whether the new one is worn.
    /// </summary>
    static bool SwapWorn(World world, SimCommand command, Items.Inventory inventory, Items.ItemInstance item, Items.ItemInstance displaced,
        CharacterCold? wearer, bool shut)
    {
        inventory.Items.Remove(displaced);
        bool worn = Items.InventoryCommands.TryEquip(inventory, item.WithQuantity(1), wearer);
        if (!worn) inventory.Items.Add(displaced);
        else if (!inventory.Add(displaced, shut))
            world.Post(command, $"{displaced.Name} came off and did not fit the inventory; destroyed (nothing dropped).");

        return worn;
    }

    /// <summary>
    /// Sets the relations of <see cref="DebugSetRelation"/> both ways: through <see cref="WarRegistry"/> and treaties for two human factions
    /// (whose relation is derived from treaties/wars rather than numeric rows), and through <see cref="PlayerRelations.Add"/> otherwise so the
    /// player's row goes to the other side's table and a crossed threshold posts its message.
    /// </summary>
    static void SetRelation(World world, PopulationData data, DebugSetRelation set)
    {
        var relations = data.Relations;
        if (!relations.Knows(set.A)) return;

        float value = Math.Clamp(set.Value, -100, 100);
        for (int b = 0; b < relations.Total; b++)
        {
            if (b == set.A || (set.B is { } only && b != only)) continue;

            if (relations.IsHuman(set.A) && relations.IsHuman(b))
            {
                SetHumanRelation(world, data, set.A, b, value);
                continue;
            }

            PlayerRelations.Add(world, relations, set.A, b, value - relations.Get(set.A, b), new(RelationCauseType.Debug));
            PlayerRelations.Add(world, relations, b, set.A, value - relations.Get(b, set.A), new(RelationCauseType.Debug));
        }
    }

    /// <summary>
    /// Maps a debug relation value between two human factions onto their war/treaty state: at or below hostile starts a war (-100), at or above
    /// ally makes peace and sets an alliance (+100), otherwise makes peace and sets neutral (0).
    /// </summary>
    static void SetHumanRelation(World world, PopulationData data, int a, int b, float value)
    {
        if (value <= FactionRelations.HostileThreshold)
        {
            world.Players.Wars.ForcePairwiseWar(world, data, a, b);
            return;
        }

        world.Players.Wars.MakePairwisePeace(world, data, a, b);
        var treaty = value >= FactionRelations.AllyThreshold ? FactionTreaty.Allied : FactionTreaty.Neutral;
        data.Relations.SetTreaty(a, b, treaty);
    }

    /// <summary>
    /// Clears the bounties of <see cref="DebugClearBounties"/>; returns how many entries went.
    /// </summary>
    static int ClearBounties(World world, DebugClearBounties clear)
    {
        int removed = 0;
        foreach (var (slot, c) in BountyTargets(world, clear.Characters, FactionOf(world, clear)))
        {
            if (c.Bounties is not { } ledger) continue;
            for (int k = ledger.Count - 1; k >= 0; k--)
            {
                var e = ledger.Entries[k];
                if (clear.Faction is { } only && e.Faction != only) continue;
                Crime.CrimeSystem.ClearBounty(world, slot, c, ledger, e, Crime.CrimeEndReason.Debug);
                world.SystemOf<Dialogue.DialogueSystem>()?.ForgiveBookingFaction(world, e.Faction, c.Id);
                removed++;
            }

            if (ledger.Count > 0) continue;
            c.Bounties = null;
            c.RecentlyWanted = 0;
        }

        return removed;
    }

    /// <summary>
    /// The characters <paramref name="ids"/> names, else every character of <paramref name="faction"/> (the giving seat's).
    /// </summary>
    static IEnumerable<(int Slot, CharacterCold Cold)> BountyTargets(World world, IReadOnlyList<CharacterId> ids, PlayerFaction faction)
    {
        var table = world.Characters;
        if (ids.Count > 0)
        {
            foreach (var id in ids)
                if (table.TryResolveNext(id, out int slot) && table.Cold(slot) is { } c) yield return (slot, c);
            yield break;
        }

        foreach (int s in table.Slots(ColdColumn.Player))
            if (table.Next[s].Alive && table.Cold(s) is { IsPlayer: true } c && world.Players.OfCharacter(c) == faction) yield return (s, c);
    }

    /// <summary>
    /// The part a debug cut lands on: the one named, else one chosen as a blow's is (-1: the character has no such part).
    /// </summary>
    static int DamagePart(MedicalState medical, in MedicalContext ctx, string? part)
    {
        if (part is null) return medical.ChoosePart(ctx);
        for (int i = 0; i < medical.Parts.Count; i++)
            if (medical.Parts[i].Template.StringId == part) return i;
        return -1;
    }

    /// <summary>
    /// Applies a <see cref="DebugResearch"/> command to the chosen player faction (or the giving seat's own faction when none is named).
    /// </summary>
    static void ApplyResearch(World world, PopulationData data, DebugResearch tech)
    {
        var target = ResolveResearchFaction(world, tech);
        if (target is null)
        {
            world.Post(tech, "Research: target player faction not found.");
            return;
        }

        string factionName = target.FactionName ?? data.Relations.FactionOf(target.Index)?.Name ?? $"Faction {target.Index}";
        switch (tech.Action)
        {
            case DebugResearchAction.UnlockAll:
                world.Post(tech, $"Research unlocked for {factionName}: {target.Research.CompleteAll(data.Db)} finished.");
                return;
            case DebugResearchAction.ResetAll:
                world.Post(tech, $"Research reset for {factionName}: {target.Research.ResetAll(data.Db)} forgotten.");
                return;
            case DebugResearchAction.Unlock:
            case DebugResearchAction.Forget:
                ApplySingleResearch(world, data, tech, target, factionName);
                return;
        }
    }

    /// <summary>
    /// Unlocks or forgets one repetition of <see cref="DebugResearch.ResearchId"/> for <paramref name="target"/>.
    /// </summary>
    static void ApplySingleResearch(World world, PopulationData data, DebugResearch tech, PlayerFaction target, string factionName)
    {
        if (string.IsNullOrEmpty(tech.ResearchId) || data.Db.Find(tech.ResearchId) is not { Type: FcsRecordType.Research } record)
        {
            world.Post(tech, "Research: unknown technology.");
            return;
        }

        string name = string.IsNullOrEmpty(record.Name) ? record.StringId : record.Name;
        if (tech.Action == DebugResearchAction.Unlock)
        {
            bool added = target.Research.Complete(data.Db, record.StringId);
            world.Post(tech, added ? $"Unlocked {name} for {factionName}." : $"{name} is already unlocked for {factionName}.");
            return;
        }

        int removed = target.Research.Forget(data.Db, record.StringId);
        world.Post(tech, removed > 0 ? $"Forgot {name} for {factionName}." : $"{name} was not unlocked for {factionName}.");
    }

    /// <summary>
    /// Resolves the target <see cref="PlayerFaction"/> for <paramref name="tech"/>: the requested human faction index when given (and not
    /// dissolved), else the giving seat's own faction.
    /// </summary>
    static PlayerFaction? ResolveResearchFaction(World world, DebugResearch tech)
    {
        if (tech.Faction is not { } index) return FactionOf(world, tech);

        foreach (var faction in world.Players.Factions)
        {
            if (!faction.Dissolved && faction.Index == index) return faction;
        }

        return null;
    }
}
