using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Editing;

/// <summary>
/// Why the character editor is open (docs/characters.md "Character editor"): making the start's characters, or a plastic surgeon's work. The
/// editor's use: the new game's characters, a plastic surgeon, or a recruit (DA_JOIN_SQUAD_WITH_EDIT; free, race and gender kept as at a surgeon).
/// </summary>
public enum EditKind : byte
{
    /// <summary>
    /// The new game's characters.
    /// </summary>
    Creation,
    /// <summary>
    /// A plastic surgeon's work, paid.
    /// </summary>
    Surgery,
    /// <summary>
    /// A recruit's edit (DA_JOIN_SQUAD_WITH_EDIT): free, race and gender kept.
    /// </summary>
    Recruit
}

/// <summary>
/// The character editor's result for one character: its new look (a CHARACTER_APPEARANCE, normally a <see cref="CharacterDraft"/> of its current one)
/// and name. Validated when applied (<see cref="CharacterEditing.Apply"/>): a player character (any with <see cref="AnyCharacter"/>); at creation
/// only for the local start, a cooperative server's creating seat, or the seat's first clan character, in surgery only with the race and gender
/// unchanged and, unless it is <see cref="Paid"/>, beside the <see cref="Surgeon"/>. A null look renames only: an animal's page in the editor
/// offers its name and nothing else (docs/characters.md "Character editor"). Allowed in every kind: a bought animal is named through the in-play
/// (Recruit) editor; only a creation rename needs the creation to be open.
/// </summary>
public sealed record EditCharacter(CharacterId Character, FcsRecord? Appearance, string Name, EditKind Kind) : SimCommand
{
    /// <summary>
    /// The plastic surgeon doing the work (surgery only).
    /// </summary>
    public CharacterId Surgeon { get; init; } = CharacterId.None;

    /// <summary>
    /// The surgery was paid already (a surgeon's dialogue line takes the money, DA_TAKE_MONEY, before it opens the editor).
    /// </summary>
    public bool Paid { get; init; }

    /// <summary>
    /// The debug menu's Edit characters window's edit (Meitou only): any character, not only the player's; allows changing race and gender.
    /// </summary>
    public bool AnyCharacter { get; init; }
}

/// <summary>
/// Ends the new game's character creation: the start's characters cannot be remade any more.
/// </summary>
public sealed record FinishCreation : SimCommand
{
    /// <summary>
    /// Index in the server's offer for this seat. Zero keeps the original start.
    /// </summary>
    public int SpawnTown { get; init; }
}

/// <summary>
/// The in-play editor (a surgeon, a recruit's edit, bought animals: the original's mode 1) opened on these characters: their hair grows back.
/// </summary>
public sealed record InPlayEditorOpened(IReadOnlyList<CharacterId> Characters) : SimCommand;

/// <summary>
/// Applies <see cref="EditCharacter"/> (the player system's inputs).
/// </summary>
public static class CharacterEditing
{
    /// <summary>
    /// The longest name the editor takes (the layout's <c>NameText</c> <c>MaxTextLength</c>).
    /// </summary>
    public const int MaxNameLength = 30;

    /// <summary>
    /// How near (world units) the surgeon must stand: the talk range of a dialogue (engine choice, <b>Unknown</b> in the original).
    /// </summary>
    public const float SurgeonReach = 60;

    /// <summary>
    /// What <paramref name="id"/>'s surgery costs: its record's dialogue, or its squad template's leader dialogue when it leads the squad; null: not
    /// a surgeon.
    /// </summary>
    internal static int? SurgeryCost(World world, SurgeonDialogues surgeons, CharacterId id, CharacterCold cold)
    {
        var squad = cold.SquadId >= 0 ? world.Squads.Find(cold.SquadId) : null;
        return surgeons.CostOf(cold.RecordId, squad?.TemplateId, squad is not null && squad.Leader == id);
    }

    /// <summary>
    /// Applies an edit: a rename, or the look and the name once <see cref="Admit"/> allows it.
    /// </summary>
    public static void Apply(World world, PopulationData data, EditCharacter edit)
    {
        if (world.Players.SeatOf(edit) is not { } seat) return;

        var table = world.Characters;
        if (!table.TryResolveNext(edit.Character, out int slot)
            || table.Cold(slot) is not { Appearance: { } look } cold
            || !(cold.IsPlayer || edit.AnyCharacter))
        {
            world.Post(seat.Faction, "That character cannot be edited.");
            return;
        }

        if (edit.Kind == EditKind.Creation && !CanCreate(seat, cold, edit.Character))
        {
            world.Post(seat.Faction, "Characters can only be made at the start of a new game.");
            return;
        }

        // A name only: an animal's page (FUN_1405e9410 renames whichever character the editor shows, animals too).
        if (edit.Appearance is not { } appearance)
        {
            FinishEdit(world, data, seat, cold, slot, edit);
            return;
        }

        if (look.Animal is not null)
        {
            world.Post(seat.Faction, "That character cannot be edited.");
            return;
        }

        var proposedRace = ProposedRace(data, appearance);
        if (proposedRace is not { Type: FcsRecordType.Race })
        {
            world.Post(seat.Faction, "The edited look has no race.");
            return;
        }

        if (!Admit(world, seat.Faction, data, edit, appearance, slot, look, proposedRace)) return;

        Remake(world, data, edit.Character, slot, cold, appearance, proposedRace, edit.AnyCharacter);
        FinishEdit(world, data, seat, cold, slot, edit);
    }

    /// <summary>
    /// Local creation covers the whole start. A remote seat covers either the initial cooperative start while it holds
    /// <see cref="PlayerSeat.OwnsFactionCreation"/>, or its own spawned squad(s) in <see cref="PlayerSeat.CreationMembers"/>, falling back to
    /// <see cref="PlayerSeat.Starter"/> when no member list is held.
    /// </summary>
    static bool CanCreate(PlayerSeat seat, CharacterCold cold, CharacterId id)
    {
        if (seat.Id == 0) return seat.Faction.InCreation;
        if (cold.Faction != seat.Faction.Index || cold.Medical?.Dead == true) return false;
        if (seat.CreationMembers is { Length: > 0 } members) return members.Contains(id);
        if (seat.OwnsFactionCreation && seat.Faction.InCreation) return !seat.Starter.IsNone;
        return seat.Starter == id;
    }

    /// <summary>
    /// One accepted creation edit also confirms a legacy single-character starter. Local and multi-character starts with
    /// <see cref="PlayerSeat.CreationMembers"/> confirm their whole squad together via <see cref="FinishCreation"/>.
    /// </summary>
    static void FinishEdit(World world, PopulationData data, PlayerSeat seat, CharacterCold cold, int slot, EditCharacter edit)
    {
        string before = cold.Name;
        Rename(cold, edit.Name);
        if (edit.Kind != EditKind.Creation || seat.Id == 0) return;

        if (seat.OwnsFactionCreation && seat.Faction.InCreation) return;
        if (seat.CreationMembers is { Length: > 0 })
        {
            Clans.FollowRename(world, cold, before);
            return;
        }

        seat.Starter = CharacterId.None;
        Clans.FollowRename(world, cold, before);
        ValidateEquipment(world, new CharacterAssembly(data), slot);
    }

    /// <summary>
    /// The race record the edited look names (its first <c>race</c> reference); null when it names none.
    /// </summary>
    static GameRecord? ProposedRace(PopulationData data, FcsRecord appearance) =>
        appearance.References.TryGetValue("race", out var refs) && refs.Count > 0 ? data.Db.Find(refs[0].TargetStringId) : null;

    /// <summary>
    /// Whether the edit of <paramref name="faction"/> may be made: at creation only while the editor is open and to a playable race; the debug
    /// menu's Edit characters window may change gender and switch to any playable race; a recruit and a surgeon keep race and gender. An unpaid
    /// surgeon must stand by and is paid here. Surgery the dialogue took the money for is not refused for where the surgeon is now: the original's
    /// CONFIRM looks at neither the surgeon nor the money (<c>FUN_1405e9f40</c>).
    /// </summary>
    static bool Admit(World world, PlayerFaction faction, PopulationData data, EditCharacter edit, FcsRecord appearance, int slot,
        CharacterAppearance look, GameRecord proposedRace)
    {
        var table = world.Characters;
        bool sameRace = proposedRace.StringId == look.Race.StringId;
        bool sameSex = (appearance.Bools.TryGetValue("sex female", out var f) && f) == look.Female;
        if (edit.Kind == EditKind.Creation) return AdmitRaceChange(world, faction, data, proposedRace, sameRace, faction.CreationRaces);

        if (edit.Kind == EditKind.Recruit)
        {
            if (edit.AnyCharacter) return AdmitRaceChange(world, faction, data, proposedRace, sameRace, []);

            if (!sameRace || !sameSex)
            {
                world.Post(faction, "A recruit's race and gender cannot be changed.");
                return false;
            }

            return true;
        }

        if (!sameRace || !sameSex)
        {
            world.Post(faction, "A surgeon cannot change race or gender.");
            return false;
        }

        // Paid for before the editor opened: a world that runs on meanwhile (a server's) may have parted the two or killed the surgeon.
        if (edit.Paid) return true;

        if (!table.TryResolveNext(edit.Surgeon, out int surgeon) || !table.IsAlive(edit.Surgeon)
            || System.Numerics.Vector3.Distance(table.Next[surgeon].Position, table.Next[slot].Position) > SurgeonReach)
        {
            world.Post(faction, "The surgeon is not here any more.");
            return false;
        }

        if (SurgeryCost(world, data.Surgeons, edit.Surgeon, table.Cold(surgeon)!) is not { } cost)
        {
            world.Post(faction, "That is not a surgeon.");
            return false;
        }

        // The dialogue's gate is DC_PLAYERMONEY > cost (strict), then DA_TAKE_MONEY takes it.
        if (cost > 0 && faction.Money <= cost)
        {
            world.Post(faction, Loc.Tr("Surgery costs c.{1,num}: not enough money.", cost));
            return false;
        }

        faction.Money -= cost;
        if (cost > 0)
            world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Outflow,
                Trading.EconomySource.Surgery, cost, faction.Index, -1));
        return true;
    }

    /// <summary>
    /// Admits a race change when <paramref name="sameRace"/> is true or <paramref name="proposedRace"/> is a playable race allowed by
    /// <paramref name="only"/> (empty: all playable races).
    /// </summary>
    static bool AdmitRaceChange(World world, PlayerFaction faction, PopulationData data, GameRecord proposedRace, bool sameRace,
        IReadOnlyCollection<string> only)
    {
        if (sameRace) return true;

        bool playable = PlayableRaces.Of(data.Db, only).Any(g => g.Races.Any(r => r.StringId == proposedRace.StringId));
        if (!playable)
        {
            world.Post(faction, Loc.Tr("{1} is not a playable race.", proposedRace.ShownName()));
            return false;
        }

        return true;
    }

    /// <summary>
    /// The character takes the edited look: a new race's body first (creation resets medical parts; the cheat editor preserves blood, hunger,
    /// knockout, stumps and prosthetics, then drops any equipped items the new race cannot use on the ground and refreshes fighter and look).
    /// </summary>
    static void Remake(World world, PopulationData data, CharacterId id, int slot, CharacterCold cold, FcsRecord appearance,
        GameRecord proposedRace, bool cheatEdit)
    {
        bool raceChanged = cold.Appearance is { } before && proposedRace.StringId != before.Race.StringId;
        if (!ApplyAppearance(world, data, id, slot, cold, appearance, proposedRace, keepMedical: cheatEdit))
        {
            world.PostAbout(cold, "The edited look could not be made.");
            return;
        }

        if (!cheatEdit || !raceChanged) return;

        DropUnavailableEquipment(world, slot, cold);
        new CharacterAssembly(data).RefreshEquipment(cold);
    }

    /// <summary>
    /// Unequips and drops on the ground in front of <paramref name="cold"/> every equipped item (prosthetics first, then worn gear and weapons)
    /// that its new race cannot use: any item in a closed section (<see cref="Items.InventoryCommands.SectionClosedFor"/>) or refused by
    /// <see cref="Items.InventoryCommands.WearableBy"/>.
    /// </summary>
    static void DropUnavailableEquipment(World world, int slot, CharacterCold cold)
    {
        if (cold.Inventory is not { } inventory) return;

        // Check prosthetics before equipment so legs turning back into stumps are reflected when checking boots.
        var toDrop = new List<Items.ItemInstance>();
        foreach (var item in inventory.Items)
        {
            if (Items.InventoryCommands.IsLimbSection(item.Section) && !Items.InventoryCommands.WearableBy(item, cold, item.Section))
                toDrop.Add(item);
        }

        foreach (var limb in toDrop)
        {
            int limbSlot = Items.InventoryCommands.LimbSlotOf(limb.Section);
            if (cold.Medical?.LimbPart(limbSlot) is { Limb: LimbState.Replaced } part && part.ReplacementItem == limb)
            {
                cold.Medical.RemoveReplacement(limbSlot);
                world.Characters.LimbsChanged.Enqueue((slot, limbSlot, false));
            }

            inventory.Items.Remove(limb);
            HeldItems.DropAhead(world, slot, limb);
        }

        toDrop.Clear();
        foreach (var item in inventory.Items)
        {
            if (!Items.InventoryCommands.IsEquipmentSection(item.Section)) continue;
            if (Items.InventoryCommands.SectionClosedFor(cold, item.Section, item)
                || !Items.InventoryCommands.WearableBy(item, cold, item.Section))
            {
                toDrop.Add(item);
            }
        }

        foreach (var item in toDrop)
        {
            inventory.Items.Remove(item);
            HeldItems.DropAhead(world, slot, item);
        }
    }

    /// <summary>
    /// Sanitizes <paramref name="appearance"/> against <paramref name="proposedRace"/>, builds the new look first (leaving the character untouched
    /// if the look cannot be built or the character is an animal), and switches the character's race when it differs (keeping trained stats,
    /// matching original <c>setRace</c>; keeping existing medical state when <paramref name="keepMedical"/> is true).
    /// </summary>
    internal static bool ApplyAppearance(World world, PopulationData data, CharacterId id, int slot, CharacterCold cold,
        FcsRecord appearance, GameRecord proposedRace, bool keepMedical)
    {
        if (cold.Appearance is not { Animal: null } look || cold.Animal is not null) return false;

        var record = data.Appearances?.Sanitize(appearance, proposedRace) ?? CharacterDraft.Copy(appearance);
        bool raceChanged = proposedRace.StringId != look.Race.StringId;

        // Build the new look before mutating race/medical/walk speed so a failed build leaves the character untouched.
        if (!CharacterAssembly.ApplyLook(data, cold, record)) return false;

        if (raceChanged)
            SwitchRace(world, data, id, slot, cold, proposedRace, keepMedical);

        return true;
    }

    /// <summary>
    /// Replaces <paramref name="cold"/>'s race and medical parts with those of <paramref name="proposedRace"/>, keeping trained stats (#2969) and
    /// carrying stumps and fitted prosthetics onto the new parts; keeps the existing <see cref="MedicalState"/> (blood, hunger, knockout) when
    /// <paramref name="keepMedical"/> is true.
    /// </summary>
    static void SwitchRace(World world, PopulationData data, CharacterId id, int slot, CharacterCold cold, GameRecord proposedRace, bool keepMedical)
    {
        var (raceData, rolled, _) = data.Bodies.Create(proposedRace, data.Db.Find(cold.RecordId), world.Seed, Rng.Key(id));
        cold.Race = raceData;
        cold.Stats ??= rolled;
        if (keepMedical && cold.Medical is { } existingMedical)
        {
            existingMedical.SetRaceParts(raceData);
        }
        else
        {
            var medical = MedicalState.Create(raceData, cold.Stats.Strength);
            if (!raceData.IsRobot && cold.Medical is { } previous) medical.Hunger = previous.Hunger;
            if (cold.Medical is { } prev) MedicalState.CarryLimbs(prev.PartSpan, medical);
            cold.Medical = medical;
        }

        cold.FootprintRadius = raceData.PathfindFootprintRadius;
        // The top speed follows through the periodic updates, as after the original's setRace (TopSpeedDelay).
        world.Characters.Next[slot].WalkSpeed = raceData.WalkSpeed;
    }

    /// <summary>
    /// The typed name, trimmed and cut to <see cref="MaxNameLength"/>; an empty one leaves the name.
    /// </summary>
    internal static void Rename(CharacterCold cold, string typed)
    {
        string name = typed.Trim();
        if (name.Length > MaxNameLength) name = name[..MaxNameLength];
        if (name.Length > 0)
        {
            cold.Name = name;
        }
    }

    /// <summary>
    /// The in-play editor opened (<see cref="InPlayEditorOpened"/>; the original's editor constructor in mode 1, <c>FUN_1405f4dd0</c>, reached
    /// from a surgeon's DA_CHARACTER_EDITOR, DA 3 recruiting and animal buying): every listed human's shaven head grows back at once, before any
    /// edit and also when the editor is then closed unconfirmed. Only the hair: the slave state stays.
    /// </summary>
    internal static void GrowHair(World world, CharacterAssembly? assembly, InPlayEditorOpened opened)
    {
        foreach (var id in opened.Characters)
        {
            if (!world.Characters.TryResolveNext(id, out int slot)) continue;
            if (world.Characters.Cold(slot) is not { IsPlayer: true, Shaved: true } cold || SquadRegistry.IsAnimal(cold)) continue;

            cold.Shaved = false;   // CharacterHuman::shaveHead(false)
            assembly?.MatchShave(cold);
        }
    }

    /// <summary>
    /// The end of the new game's creation (<see cref="FinishCreation"/>; the editor's close in mode 0, <c>FUN_1405f5d10</c>): every human of the
    /// start's squads has its inventory sections validated for the race it has now (<see cref="Items.InventoryCommands.ValidateSections"/>,
    /// <c>validateInventorySections</c>), so one switched in the editor to a race with <c>no hats</c>, <c>no shirts</c> or <c>no shoes</c> loses what
    /// it wore there, and its worn look and gear are refreshed.
    /// </summary>
    internal static void EndCreation(World world, CharacterAssembly? assembly) =>
        EndCreation(world, assembly, SquadManagement.PlayerSquads(world).SelectMany(s => s.Members));

    /// <summary>
    /// Removes equipment the chosen race cannot wear and refreshes the look for each character in <paramref name="members"/>.
    /// </summary>
    internal static void EndCreation(World world, CharacterAssembly? assembly, IEnumerable<CharacterId> members)
    {
        foreach (var id in members)
        {
            if (world.Characters.TryResolveNext(id, out int slot)) ValidateEquipment(world, assembly, slot);
        }
    }

    /// <summary>
    /// Remove equipment the chosen race cannot wear and refresh the character's look.
    /// </summary>
    static void ValidateEquipment(World world, CharacterAssembly? assembly, int slot)
    {
        if (world.Characters.Cold(slot) is not { Inventory: { } inventory } cold || SquadRegistry.IsAnimal(cold)) return;

        int before = inventory.Items.Count;
        Items.InventoryCommands.ValidateSections(world, slot, cold);
        if (inventory.Items.Count != before) assembly?.RefreshEquipment(cold);
    }
}
