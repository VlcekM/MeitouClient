using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui;

/// <summary>
/// The context menu (the original's ContextMenuGUI, <c>Kenshi_ContextMenu</c>; docs/game/ui-input.md "Context menu verbs"): holding the command
/// (right) button on a target for <see cref="ContextHoldSeconds"/> opens a menu of the orders the selection can give it, titled with its name; a
/// quicker click gives the default order at once. The menu lives while that button is held: letting it go over a verb gives it, anywhere else closes
/// the menu (<see cref="ContextMenuRelease"/>). The verbs carry the original's labels and are listed in the original's order-number order
/// (<see cref="VerbOrders"/>); one method per target kind builds them: characters here, containers and doors below, sites in BuildMode, rocks in
/// FurnitureUse.
/// </summary>
sealed class ContextMenuWindow(PlayerInterface player)
{
    /// <summary>
    /// How long the command button is held on a target before the menu opens (<b>Observed</b>: 0.2 s, FUN_140800250).
    /// </summary>
    public const double ContextHoldSeconds = 0.2;

    /// <summary>
    /// The hold on a squad bar portrait that opens its member's menu (<c>MainBarGUI</c>'s frame update, <c>DAT_141696c80</c>).
    /// </summary>
    public const double PortraitHoldSeconds = 0.25;

    /// <summary>
    /// The text colour of the verb under the mouse (the original shows it orange-yellow; observed in screenshots of the original, not a data value).
    /// </summary>
    internal static readonly Vector4 VerbHover = new(0.86f, 0.62f, 0.2f, 1);

    /// <summary>
    /// The colour of an unavailable row's caption.
    /// </summary>
    internal static readonly Vector4 UnavailableInk = new(0.5f, 0.48f, 0.43f, 1);

    /// <summary>
    /// The caption of the admin-only pick-up verb for another player's character.
    /// </summary>
    internal const string AdminPickUpCaption = "Pick Up (Admin only)";

    /// <summary>
    /// Captions of the player pick-up request verbs, placed at the top of the menu away from faction buttons.
    /// </summary>
    const string OfferPickUpCaption = "Offer to Pick Up",
        CancelPickUpOfferCaption = "Cancel Pick Up Offer";

    /// <summary>
    /// Extra vertical gap (in option heights) inserted before the faction action section.
    /// </summary>
    const float FactionSeparatorFraction = 0.45f;

    /// <summary>
    /// Horizontal divider colour between regular verbs and faction actions in the Faithful UI.
    /// </summary>
    static readonly Vector4 FactionSeparatorColour = new(0.65f, 0.58f, 0.44f, 0.45f);

    /// <summary>
    /// The property key marking a context-menu verb row for the blue admin highlight (<see cref="Hud.MeitouContextMenu"/>).
    /// </summary>
    internal const string AdminHighlightProperty = "AdminHighlight";

    /// <summary>
    /// The admin-only verb's blue caption colour, background highlight and hover highlight (matching <see cref="Multiplayer.ChatInk.AdminTag"/>).
    /// </summary>
    internal static readonly Vector4 AdminVerbInk = new(0.54f, 0.80f, 1f, 1f),
        AdminVerbBackground = new(0.14f, 0.30f, 0.58f, 0.45f),
        AdminVerbHover = new(0.24f, 0.48f, 0.85f, 0.65f);

    /// <summary>
    /// The blue tint applied to the Faithful UI's button skin on an admin-only verb row.
    /// </summary>
    const string AdminVerbSkinTint = "0.55 0.78 1";

    /// <summary>
    /// A context menu: its title, where it opens and its verbs (caption and what it gives).
    /// </summary>
    internal sealed record ContextMenu(string Title, Vector2 At, IReadOnlyList<(string Caption, Action Give)> Verbs)
    {
        /// <summary>
        /// The second menu the original opens with this one, beside it on the left (<c>ContextMenuGUI::show</c> with its last argument set): a
        /// caged character's own rows beside its cage's (<see cref="CharacterMenu"/>); null for none.
        /// </summary>
        public ContextMenu? Beside { get; init; }
    }

    /// <summary>
    /// The argument prefix of a row of the second menu (<see cref="ContextMenu.Beside"/>); the first menu's rows are their bare index.
    /// </summary>
    const string BesideRow = "beside:";

    /// <summary>
    /// The open menu; null for none.
    /// </summary>
    internal ContextMenu? OpenMenu;

    /// <summary>
    /// The target the code mods' rows were last asked for (<see cref="PlayerInterface.ModTargetVerbs"/>), for the menu being built; the next
    /// <see cref="Menu"/> takes it, and a menu built for a press starts without one.
    /// </summary>
    internal UiMenuTarget? RowsTarget;

    /// <summary>
    /// A right press on a target that has verbs: its menu (built again when the hold ends), where, when, the hold that opens it and the order a quick
    /// click gives (null: none).
    /// </summary>
    (Func<Vector2, ContextMenu?> Menu, Vector2 At, long Since, double Hold, Action? Quick)? _contextPending;

    /// <summary>
    /// A menu is open.
    /// </summary>
    public bool ContextMenuOpen => OpenMenu is not null;

    /// <summary>
    /// The original's order number behind each verb caption (<c>FUN_14079b2d0</c>'s labels; where several orders share a label, the one the menu
    /// offers): the menu lists its verbs in ascending order number, as the original's set of orders. Meitou's own verbs (not in the table) follow, in
    /// the order they were added.
    /// </summary>
    static readonly Dictionary<string, int> VerbOrders = new()
    {
        ["Build"] = 2,
        ["Steal"] = 3,
        ["Attack Target"] = 5,
        ["Talk To"] = 12,
        ["Attack All"] = 16,
        ["First Aid"] = 25,
        ["Inventory"] = 26,
        ["Trade"] = 26,
        ["Loot"] = 26,
        ["Stand Up"] = 28,
        ["Follow"] = 31,
        ["Bodyguard"] = 45,
        ["Repairs"] = 60,
        ["Attack Unprovoked"] = 61,
        ["Put Down"] = 69,
        ["Open"] = 72,
        ["Close"] = 73,
        ["Pick Lock"] = 76,
        ["Lock"] = 77,
        ["Unlock"] = 78,
        ["Use"] = 87,
        ["Repair"] = 95,
        ["Dismantle"] = 96,
        ["Training"] = 97,
        ["Put in Bed"] = 99,
        ["Get in"] = 107,
        ["Put in"] = 108,
        ["Knock Out"] = 109,
        ["Set Free"] = 110,
        ["Break Out"] = 111,
        ["Auto-Haul"] = 124,
        ["Corpse Disposal"] = 136,
        ["Man Turret"] = 146,
        ["Capture"] = 166,
        ["Use Tools"] = 185,
        ["Use Strength"] = 186,
        ["Unlock Shackles"] = 201,
        ["Escape"] = 207,
        ["Throw out of home"] = 223,
        ["Pick Up"] = 225,
        ["Smash"] = 226,
        ["Stealth KO"] = 228,
        ["Stealth Kill"] = 229,
        ["Shoot At"] = 235,
        ["Kidnap"] = 246,
        ["Splint Injuries"] = 249,
        ["Escape (skill)"] = 251,
        ["Escape (strength)"] = 252,
        ["Sleep"] = 258,
        ["Throw out of town"] = 273,
    };

    /// <summary>
    /// The only orders an animals-only selection is offered (<c>FUN_1407f23b0</c>): attack, attack unprovoked, bodyguard, follow and the smash
    /// orders.
    /// </summary>
    static readonly HashSet<int> AnimalVerbOrders = [5, 61, 45, 31, 123, 226, 227];

    /// <summary>
    /// A caption with a chance column: the menu shows <paramref name="chance"/> (0..100) beside the verb as the original's <c>Value</c> box
    /// (<c>FUN_1407f65e0</c>).
    /// </summary>
    static string WithChance(string caption, float chance) => caption + "\t" + Math.Clamp(chance, 0, 100).ToString("0", CultureInfo.InvariantCulture);

    /// <summary>
    /// The Pick Lock row with its chance column (verb 76, <c>FUN_1407f65e0</c>, <b>Verified</b>): the lock's pick chance
    /// (<see cref="Meitou.Simulation.Locks.Lockpicking.Chance"/> of its <paramref name="level"/> and the lockpicking of the selected character
    /// nearest <paramref name="at"/>) in per cent; a building's lock (<paramref name="building"/>: not a caged character's) below the minimum pick
    /// chance shows 0 (<c>DAT_142133f28</c>, taken to be CONSTANTS <c>minimum lockpick chance</c>, <b>Observed</b>: the allowed test
    /// <c>FUN_1408ca120</c> compares with it).
    /// </summary>
    internal string PickLockCaption(Vector3 at, int level, bool building) =>
        ShownLockChance(at, level, building) is { } chance ? WithChance("Pick Lock", chance * 100) : "Pick Lock";

    /// <summary>
    /// The Unlock Shackles row with its chance column (verb 201, <c>FUN_1407f65e0</c>, docs/game/ui-input.md "Context menu verbs"): the pick chance
    /// of the worn shackles' lock for the selected character nearest the wearer, in per cent (0 at or below the minimum pick chance when
    /// <see cref="PlayerInterface.FixLockpickLabel"/> is on, else bare as in the original).
    /// </summary>
    string UnlockShacklesCaption(CharacterSnapshot wearer, int level) =>
        ShownLockChance(wearer.Position, level, building: false) is { } chance ? WithChance("Unlock Shackles", chance * 100) : "Unlock Shackles";

    /// <summary>
    /// The pick chance (0..1) the Pick Lock row shows: <see cref="LockChance"/>, 0 at or below the minimum pick chance
    /// (<see cref="Meitou.Simulation.Locks.Lockpicking.Allowed"/> uses strict <c>&gt;</c>) for a <paramref name="building"/>'s lock, and for
    /// occupied cages and shackles too when <see cref="PlayerInterface.FixLockpickLabel"/> is on; null with nobody selected.
    /// </summary>
    internal float? ShownLockChance(Vector3 at, int level, bool building)
    {
        if (LockChance(at, level) is not { } chance) return null;
        if ((building || player.FixLockpickLabel)
            && chance <= (player.SquadWindows.SquadLimits?.Invoke()?.Constants.MinimumLockpickChance ?? 0.05f))
            return 0;

        return chance;
    }

    /// <summary>
    /// The pick chance (0..1, no minimum) of a lock of <paramref name="level"/> at <paramref name="at"/> for the selected character nearest it; null
    /// with nobody selected.
    /// </summary>
    internal float? LockChance(Vector3 at, int level) =>
        NearestSelected(at, player.OrderTakers()) is { } lead ? Lockpicking.Chance(level, lead.LockpickSkill) : null;

    /// <summary>
    /// A trader's customer, or a talker's: the selected character nearest it that stands and is no animal; null when none does.
    /// </summary>
    CharacterSnapshot? Customer(CharacterSnapshot trader) =>
        NearestSelected(trader.Position, player.OrderTakers().Where(c => !c.Down && !c.Animal));

    /// <summary>
    /// Talk To (12) when the target has something to say to the talker: the selected character nearest it that stands and is no animal, as the
    /// quick click picks it. The original's menu (<c>FUN_1407fa650</c> → <c>FUN_1407f9e20</c>, <b>Verified</b>) orders every selected character;
    /// Meitou orders only that one by the owner's choice, and the others keep their queues.
    /// </summary>
    void AddTalkVerb(List<(string, Action)> verbs, CharacterSnapshot target)
    {
        var id = target.Id;
        if (!target.CanTalkAsCustomer || Customer(target) is not { } talker) return;

        verbs.Add(("Talk To", () => player.Say(new Simulation.Dialogue.TalkOrder(talker.Id, id) { Tick = player.Session.CommandTick })));
    }

    /// <summary>
    /// The one of <paramref name="candidates"/> nearest <paramref name="at"/>; null when there is none.
    /// </summary>
    static CharacterSnapshot? NearestSelected(Vector3 at, IEnumerable<CharacterSnapshot> candidates) =>
        candidates.MinBy(c => Vector3.DistanceSquared(c.Position, at));

    /// <summary>
    /// A verb caption and its chance (the number after a tab); null without one.
    /// </summary>
    static (string Caption, float? Chance) SplitChance(string caption)
    {
        int tab = caption.IndexOf('\t');
        if (tab < 0 || !float.TryParse(caption.AsSpan(tab + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float c))
            return (caption, null);

        return (caption[..tab], c);
    }

    /// <summary>
    /// The original's order number of a verb caption; null for one not listed.
    /// </summary>
    static int? OrderOf(string caption) => VerbOrders.TryGetValue(SplitChance(caption).Caption, out int order) ? order : null;

    /// <summary>
    /// Whether <paramref name="caption"/> is the label of one of the original's verbs. A code mod's job offer may not take one: its row would read
    /// as the game's.
    /// </summary>
    internal static bool IsGameVerb(string caption) => OrderOf(caption) is not null;

    /// <summary>
    /// Sort key for a context-menu row: pick-up request rows first (away from the faction section), original game verbs in ascending order number,
    /// other Meitou character verbs next, and faction actions last.
    /// </summary>
    static int MenuSortOrder((string Caption, Action Give) verb)
    {
        if (IsFaction(verb.Give)) return int.MaxValue;
        if (SplitChance(verb.Caption).Caption is OfferPickUpCaption or CancelPickUpOfferCaption) return 0;

        return OrderOf(verb.Caption) ?? int.MaxValue - 1;
    }

    /// <summary>
    /// The menu for <paramref name="verbs"/>, as the original fills it: an animals-only selection keeps only its orders, the rest sorted by
    /// <see cref="MenuSortOrder"/>. Then <paramref name="offered"/>, the rows of the code mods' job offers (<see cref="Building.BuildMode.OfferedJobs"/>):
    /// an offer names who it is for, so its row stays for an animals-only selection too. Null when no row is left.
    /// </summary>
    internal ContextMenu? Menu(string title, Vector2 at, List<(string Caption, Action Give)> verbs,
        IReadOnlyList<(string Caption, Action Give)>? offered = null)
    {
        var selected = player.Selected();
        IEnumerable<(string Caption, Action Give)> kept = verbs;
        if (selected.Count > 0 && selected.All(TradeWindows.IsAnimal))
            kept = kept.Where(v => OrderOf(v.Caption) is { } o && AnimalVerbOrders.Contains(o));

        var list = kept.Select((v, i) => (v, i)).OrderBy(x => MenuSortOrder(x.v)).ThenBy(x => x.i).Select(x => x.v).ToList();
        if (offered is not null) list.AddRange(offered);

        var target = RowsTarget;
        RowsTarget = null;
        if (player.HasModMenuRows) list = OverriddenRows(title, list, target);

        return list.Count == 0 ? null : new ContextMenu(title, at, list);
    }

    /// <summary>
    /// <paramref name="rows"/> as the code mods' row overrides change them (<see cref="UiRegistration.AddMenuRowOverrides"/>): captions replaced
    /// (the chance column kept), colours set, rows left out.
    /// </summary>
    List<(string Caption, Action Give)> OverriddenRows(string title, List<(string Caption, Action Give)> rows, UiMenuTarget? target)
    {
        var selected = player.SelectedIds();
        var kept = new List<(string Caption, Action Give)>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var (caption, chance) = SplitChance(rows[i].Caption);
            if (player.ModMenuRow(new UiMenuRowContext(title, caption, chance, i, target, selected)) is not { } over)
            {
                kept.Add(rows[i]);
                continue;
            }

            if (over.Visible == false) continue;

            string shown = over.Caption is { } replaced ? replaced + rows[i].Caption[caption.Length..] : rows[i].Caption;
            kept.Add(Inked((shown, rows[i].Give), over.TextColour));
        }

        return kept;
    }

    /// <summary>
    /// Holding the command button over locked shackles offers their three orders. Read the item's lock again when the menu opens,
    /// since the wearer may have been freed and the inventory may have changed during the hold.
    /// </summary>
    internal bool ShacklePress(Vector2 p, CharacterId id, string section)
    {
        return ContextPressOn(p, Build, null);

        ContextMenu? Build(Vector2 at)
        {
            var wearer = player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id);
            if (wearer?.ItemGrid is not { } grid || wearer.Body is { Dead: true }) return null;

            var item = grid.Items.FirstOrDefault(i => i.Section == section);
            if (item?.Lock is not { LockedOn: true } padlock) return null;

            var selection = player.SelectedIds();
            if (selection.Count == 0) return null;

            return Menu(item.Name, at, ShackleVerbs(wearer, padlock.Level, selection));
        }
    }

    /// <summary>
    /// Locked shackles (the original's verbs 201, 185, 186): pick the lock, saw them off with a tool, or break them by strength.
    /// The selected wearer works their own shackles, otherwise the selection does (another faction's is a crime).
    /// </summary>
    List<(string Caption, Action Give)> ShackleVerbs(CharacterSnapshot wearer, int level, IReadOnlyList<CharacterId> selection)
    {
        var id = wearer.Id;
        IReadOnlyList<CharacterId> workers = selection.Contains(id) ? [id] : selection;
        void Give(ShackleWork work) => player.Say(new ShackleOrder(workers, id, work) { Tick = player.Session.CommandTick });

        return
        [
            (UnlockShacklesCaption(wearer, level), () => Give(ShackleWork.Pick)),
            ("Use Tools", () => Give(ShackleWork.Cut)),
            ("Use Strength", () => Give(ShackleWork.Break)),
        ];
    }

    /// <summary>
    /// The menu of a character (<c>FUN_1407a6bc0</c>, <b>Verified</b> by decompile): a caged one is replaced by its cage, whose rows
    /// (<see cref="FurnitureUse.CageMenu"/>: Lock or Unlock, Pick Lock, Use Tools, Use Strength, Set Free, its site's) make the first menu, and with
    /// the cage's <c>occupant selection</c> the prisoner's own rows (<see cref="Verbs"/>, its shackles' Use Tools and Use Strength among them) the
    /// second, beside it; any other character has its own rows. Null when neither menu has a row.
    /// </summary>
    internal ContextMenu? CharacterMenu(CharacterSnapshot target, Vector2 at)
    {
        string name = player.ShownName(target, ShownPlace.Menu);
        if (CageOf(target) is not { } cage) return Menu(name, at, Verbs(target));

        // The cage's menu is built first: each Menu takes the code mods' rows target its own verbs set.
        var cageMenu = player.Furniture.CageMenu(cage, at);
        if (!cage.OccupantSelection || Menu(name, at, Verbs(target)) is not { } own) return cageMenu;

        return (cageMenu ?? new ContextMenu("", at, [])) with { Beside = own };
    }

    /// <summary>
    /// Whether <paramref name="target"/> has a menu (<see cref="CharacterMenu"/>), without building it: a row of its cage's or of its own.
    /// </summary>
    internal bool HasMenu(CharacterSnapshot target) => CageOf(target) is { } cage
        ? player.Furniture.CageVerbs(cage).Count > 0 || cage.OccupantSelection && Verbs(target).Count > 0
        : Verbs(target).Count > 0;

    /// <summary>
    /// The cage <paramref name="target"/> is held in; null when it is in none.
    /// </summary>
    CageSpot? CageOf(CharacterSnapshot target) =>
        target.Prison?.CageId is { } id ? player.Session.CurrentSnapshot.Cages.FirstOrDefault(c => c.Id == id) : null;

    /// <summary>
    /// The verbs the selection has for a character (<c>FUN_1407a6bc0</c>, docs/game/ui-input.md "Context menu verbs"), in the original's labels.
    /// Prisoners, carried bodies, the player's own, hostile and other characters each get their branch's verbs (another player's also the clan invite,
    /// <see cref="ClanSection.InviteVerbs"/>); then the medic verbs and the shackle verbs; then the rows the mods' interface extensions add
    /// (<see cref="PlayerInterface.ModMenuVerbs"/>, which read Shift themselves).
    /// </summary>
    internal List<(string Caption, Action Give)> Verbs(CharacterSnapshot target)
    {
        var verbs = new List<(string, Action)>();
        var selection = player.SelectedIds();
        if (selection.Count == 0) return verbs;

        if (player.FactionWindow.Diplomacy.PeaceVerb(target) is { } peace) verbs.Add(peace);

        var id = target.Id;
        bool down = target.Down;   // vfunc 0x30, FUN_1405c9e10, from the snapshot
        var carriers = player.OrderTakers().Where(c => c.Carrying == id).Select(c => c.Id).ToArray();

        // A body carried by someone not of the player's gets no verbs (FUN_1407a6bc0 empties the list; admins still get their pick-up verb). A
        // body carried by a player character gets its branch's verbs (Loot / Trade, no pick-up or throw-out), Put Down for any selected carrier,
        // and the medic and shackle verbs below. A bed and a cage take the carried body through their own menus (FurnitureUse).
        if (!target.CarriedBy.IsNone
            && !player.Session.CurrentSnapshot.Characters.Any(c => c.Id == target.CarriedBy && player.IsViewers(c)))
        {
            if (CanGetDropped(target))
            {
                verbs.Add(("Get dropped",
                    () => player.Say(new Simulation.Factions.ReleaseCarriedCommand(id) { Tick = player.Session.CommandTick })));
            }

            if (CanAdminPickUp(target)) verbs.Add(AdminPickUpVerb(target));
            return verbs;
        }

        bool npcLeading = selection.Count > 0
            && player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == selection[0]) is { IsPlayer: false } npcLead
            && npcLead.Faction != target.Faction;

        if (target.Prison is { } prison) PrisonerVerbs(verbs, target, prison, selection, down);
        else if (player.IsViewers(target) && !npcLeading) OwnCharacterVerbs(verbs, target, selection, down, carriers.Length < selection.Count);
        else
        {
            OtherCharacterVerbs(verbs, target, selection, down);
            // Meitou only: another player's character offers to invite its player to the viewer's faction, or to pick them up by consent.
            if (!player.IsViewers(target))
            {
                verbs.AddRange(player.FactionWindow.Clans.InviteVerbs(target));
                if (SparVerb(target) is { } spar) verbs.Add(spar);

                if (OfferPickUpVerb(target) is { } offer) verbs.Add(offer);
            }
        }

        if (carriers.Length > 0) verbs.Add(PutDownVerb(carriers));
        if (CanAdminPickUp(target)) verbs.Add(AdminPickUpVerb(target));

        // The medic verbs, unless it is dead or standing while the lead (the last selected) regards it as an enemy (FUN_1407a6bc0: the lead's slot
        // 125, vtable +0x3e8, with the disguise flag set).
        bool leadsEnemy = LeadRegardsEnemy(target);
        if (target.Body is { Dead: false } && (down || !leadsEnemy))
        {
            // Repairs (60, the robot kit's need) and First Aid (25, the organic need) are separate tests (FUN_1407a6bc0 calls FUN_1407c05a0 with kind
            // 1 then 0); one order serves both kits.
            if (target.Body is { NeedsRepairs: true })
                verbs.Add(("Repairs", () => player.Say(new Simulation.FirstAid.TreatOrder(selection, id) { Tick = player.Session.CommandTick, Robot = true })));
            if (target.Body is { NeedsOrganicAid: true })
                verbs.Add(("First Aid", () => player.Say(new Simulation.FirstAid.TreatOrder(selection, id) { Tick = player.Session.CommandTick })));
            if (target.Body is { NeedsSplint: true })
            {
                verbs.Add(("Splint Injuries",
                    () => player.Say(new Simulation.FirstAid.SplintOrder(selection, id) { Tick = player.Session.CommandTick })));
            }
        }

        if (target.ShacklesLocked && target.Body is not { Dead: true })
            verbs.AddRange(ShackleVerbs(target, target.ShackleLevel, selection));

        // Meitou stand-in for dragging shackles onto a down or caged character's armour slot: a selected character carrying some puts them on,
        // locked.
        if (target.CanBeShackled && player.OrderTakers().Any(c => c.CarriesShackles))
        {
            verbs.Add(("Put on Shackles", () =>
            {
                var carriers = player.OrderTakers().Where(c => c.CarriesShackles).Select(c => c.Id).ToArray();
                player.Say(new PutShacklesOrder(carriers, id) { Tick = player.Session.CommandTick });
            }));
        }

        // Meitou stand-in for dragging open shackles out of the player's own character's boots or armour slot: they go into its inventory, else onto
        // the ground, and the Slave overlay goes with them.
        if (target.ShacklesOpen && target.Body is not { Dead: true })
            verbs.Add(("Take off Shackles", () => player.Say(new TakeOffShacklesOrder(id) { Tick = player.Session.CommandTick })));

        // Shift turns an order into a job (SquadPanel); a medic verb no selected character has the kit for is unavailable.
        List<(string, Action)> rows = [.. verbs.Select(v => KitVerb(v.Item1, player.SquadWindows.JobOrOrder(v.Item1, id, v.Item2)))];
        rows.AddRange(player.ModMenuVerbs(target));
        return rows;
    }

    /// <summary>
    /// A medic verb (First Aid, Repairs, Splint Injuries) made unavailable (<see cref="Available"/>) when no selected character has its kit at hand
    /// (<see cref="CharacterSnapshot.HasMedkit"/>, <see cref="CharacterSnapshot.HasSplintKit"/>: what the order's start would refuse with "I don't
    /// have a medkit." or "I don't have a splint kit."); other verbs as they are.
    /// </summary>
    (string, Action) KitVerb(string caption, Action give) => caption switch
    {
        "First Aid" or "Repairs" => Available(caption, give, player.OrderTakers().Any(c => c.HasMedkit)),
        "Splint Injuries" => Available(caption, give, player.OrderTakers().Any(c => c.HasSplintKit)),
        _ => (caption, give),
    };

    /// <summary>
    /// A row the selection cannot carry out now, with the setting on (<see cref="PlayerInterface.GreyUnavailableVerbs"/>): drawn greyed; a plain
    /// click does nothing, a Shift click gives the row's own action (which turns an order into its job). Meitou only: the original draws and gives
    /// every row alike.
    /// </summary>
    sealed class UnavailableVerb(PlayerInterface player, Action give)
    {
        /// <summary>
        /// The wrapped verb action.
        /// </summary>
        public Action Give { get; } = give;

        /// <summary>
        /// The row chosen: its action with Shift held, else nothing.
        /// </summary>
        public void Choose()
        {
            if (player.SlowModifier) Give();
        }
    }

    /// <summary>
    /// Marks a context-menu row as a faction action (clan invitation or diplomacy) so the menu separates it at the bottom away from character
    /// actions such as pick-up requests.
    /// </summary>
    sealed class FactionVerb(Action give)
    {
        /// <summary>
        /// The wrapped verb action.
        /// </summary>
        public Action Give { get; } = give;

        /// <summary>
        /// The row chosen: its wrapped action.
        /// </summary>
        public void Choose() => Give();
    }

    /// <summary>
    /// Marks <paramref name="row"/> as a faction action placed in the menu's bottom group.
    /// </summary>
    internal static (string Caption, Action Give) Faction((string Caption, Action Give) row) =>
        (row.Caption, new FactionVerb(row.Give).Choose);

    /// <summary>
    /// A row as it is when <paramref name="available"/> or the setting is off, else its unavailable form (<see cref="UnavailableVerb"/>).
    /// </summary>
    internal (string Caption, Action Give) Available(string caption, Action give, bool available) =>
        available || !player.GreyUnavailableVerbs ? (caption, give) : (caption, new UnavailableVerb(player, give).Choose);

    /// <summary>
    /// Whether a row's action is an unavailable row's (<see cref="Available"/>), itself or under another verb wrapper.
    /// </summary>
    static bool IsUnavailable(Action give) => give.Target switch
    {
        UnavailableVerb => true,
        InkedVerb inked => IsUnavailable(inked.Give),
        FactionVerb faction => IsUnavailable(faction.Give),
        _ => false,
    };

    /// <summary>
    /// Whether a row's action belongs to the separated faction section (<see cref="Faction"/>).
    /// </summary>
    static bool IsFaction(Action give) => give.Target switch
    {
        FactionVerb => true,
        InkedVerb inked => IsFaction(inked.Give),
        UnavailableVerb unavail => IsFaction(unavail.Give),
        _ => false,
    };

    /// <summary>
    /// A row whose caption takes a colour of its own (a code mod's row's <see cref="UiMenuVerb.Colour"/>, a row override's, or an admin-only
    /// highlight): choosing it gives its action.
    /// </summary>
    sealed class InkedVerb(Vector4 ink, Action give, bool highlight = false)
    {
        /// <summary>
        /// The caption's colour.
        /// </summary>
        public Vector4 Ink { get; } = ink;

        /// <summary>
        /// The row's own action.
        /// </summary>
        public Action Give { get; } = give;

        /// <summary>
        /// Whether the row gets the blue admin-only highlight on its button surface too.
        /// </summary>
        public bool Highlight { get; } = highlight;

        /// <summary>
        /// The row chosen: its own action.
        /// </summary>
        public void Choose() => Give();
    }

    /// <summary>
    /// <paramref name="row"/> with its caption in <paramref name="colour"/> (RGB clamped to 0..1, alpha 1; null or not finite: as it is).
    /// </summary>
    internal static (string Caption, Action Give) Inked((string Caption, Action Give) row, Vector4? colour)
    {
        if (colour is not { } c || !float.IsFinite(c.X + c.Y + c.Z)) return row;

        var ink = new Vector4(Math.Clamp(c.X, 0, 1), Math.Clamp(c.Y, 0, 1), Math.Clamp(c.Z, 0, 1), 1);
        var prev = row.Give.Target as InkedVerb;
        var give = prev is not null ? prev.Give : row.Give;
        return (row.Caption, new InkedVerb(ink, give, prev?.Highlight ?? false).Choose);
    }

    /// <summary>
    /// Whether a row's action carries the blue admin-only highlight (<see cref="InkedVerb.Highlight"/>).
    /// </summary>
    static bool IsHighlighted(Action give) => give.Target switch
    {
        InkedVerb inked => inked.Highlight || IsHighlighted(inked.Give),
        FactionVerb faction => IsHighlighted(faction.Give),
        UnavailableVerb unavail => IsHighlighted(unavail.Give),
        _ => false,
    };

    /// <summary>
    /// Whether the viewer is a multiplayer server admin and <paramref name="target"/> is another player's character not already carried by the
    /// selection.
    /// </summary>
    internal bool CanAdminPickUp(CharacterSnapshot target) =>
        player.IsServerAdmin && target.IsPlayer && !player.IsViewers(target)
        && !player.OrderTakers().Any(c => c.Carrying == target.Id);

    /// <summary>
    /// The admin-only pick-up verb for another player's character, highlighted in blue: sends <see cref="PickUpOrder"/> with
    /// <see cref="PickUpOrder.Admin"/> set so it lifts in any state.
    /// </summary>
    internal (string Caption, Action Give) AdminPickUpVerb(CharacterSnapshot target)
    {
        var id = target.Id;
        Action give = () => player.Say(new PickUpOrder([], id) { Tick = player.Session.CommandTick, Admin = true });
        return (AdminPickUpCaption, new InkedVerb(AdminVerbInk, give, highlight: true).Choose);
    }

    /// <summary>
    /// Whether a downed character or prisoner needs a pick-up offer. Tactical allies and the cage owner can lift directly.
    /// </summary>
    internal bool NeedsPickUpOffer(CharacterSnapshot target) =>
        OfferTarget(target) && !DiplomacySection.IsTacticalAlly(player.Session.CurrentSnapshot, player.Viewer.Faction, target.Faction);

    /// <summary>
    /// A living, uncarried character of another non-hostile player. A cage must be unlocked and belong to someone else.
    /// </summary>
    bool OfferTarget(CharacterSnapshot target) =>
        target.IsPlayer && !player.IsViewers(target) && target.Body is not { Dead: true }
        && target.CarriedBy.IsNone && !player.PointerPanel.Hostile(target)
        && (target.Prison is null || target.Prison is { Locked: false } prison && prison.CageOwner != player.Viewer.Faction);

    /// <summary>
    /// Standing allies can receive offers too. Downed or imprisoned allies use direct Pick Up.
    /// </summary>
    bool CanOfferPickUp(CharacterSnapshot target) =>
        target.Carrying.IsNone && (target.Down || target.Prison is not null ? NeedsPickUpOffer(target) : OfferTarget(target));

    /// <summary>
    /// Offer a match with exactly one selected fighter, or withdraw that fighter's pending challenge.
    /// </summary>
    (string Caption, Action Give)? SparVerb(CharacterSnapshot target)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (!snapshot.Viewer.SparringEnabled || target.Animal || target.Down || target.Prison is not null || !OfferTarget(target)) return null;
        if (player.SelectedIds().Count != 1
            || player.Selected().FirstOrDefault() is not { Animal: false, Down: false, Prison: null } fighter
            || !fighter.CarriedBy.IsNone)
            return null;

        if (player.CarryOffers.OutgoingFor(snapshot, target.Id, sparring: true) is { } open && open.Carrier == fighter.Id)
            return (Loc.Mark("Withdraw offer"), () => player.CarryOffers.Decline(open));

        return (Loc.Mark("Offer to spar"), () => player.Say(new SparCommand(fighter.Id, target.Id) { Tick = player.Session.CommandTick }));
    }

    /// <summary>
    /// The Offer to Pick Up (or Cancel Pick Up Offer while one is open) context-menu verb for another player's character, or null when not offered.
    /// </summary>
    internal (string Caption, Action Give)? OfferPickUpVerb(CharacterSnapshot target)
    {
        if (!CanOfferPickUp(target)) return null;

        var snapshot = player.Session.CurrentSnapshot;
        if (player.CarryOffers.OutgoingFor(snapshot, target.Id) is { } open)
            return (CancelPickUpOfferCaption, () => player.CarryOffers.Decline(open));

        var id = target.Id;
        return (OfferPickUpCaption, () => player.CarryOffers.Offer(id));
    }

    /// <summary>
    /// Whether the viewer's own carried character may ask its carrier to drop it (<see cref="Simulation.Factions.ReleaseCarriedCommand"/>): carried
    /// by consent, by a tactical ally, or under mutual war by another peaceful human faction.
    /// </summary>
    bool CanGetDropped(CharacterSnapshot target) =>
        player.IsViewers(target) && DiplomacySection.CanGetDropped(player.Session.CurrentSnapshot, target, out _, out _);

    /// <summary>
    /// A row's caption colour: greyed when unavailable, its own (<see cref="Inked"/>), else <paramref name="ink"/>.
    /// </summary>
    static Vector4 RowInk(Action give, Vector4 ink) =>
        IsUnavailable(give) ? UnavailableInk : TryInk(give) ?? ink;

    /// <summary>
    /// Extracts a row's custom ink colour through any verb wrappers, or null when none is set.
    /// </summary>
    static Vector4? TryInk(Action give) => give.Target switch
    {
        InkedVerb inked => inked.Ink,
        FactionVerb faction => TryInk(faction.Give),
        UnavailableVerb unavail => TryInk(unavail.Give),
        _ => null,
    };

    /// <summary>
    /// Whether the lead (the last selected) regards <paramref name="target"/> as an enemy (<see cref="World.RegardsEnemy"/>). A replica has no world
    /// to ask, so it takes the interface's Hostile of a character not of the player's instead.
    /// </summary>
    bool LeadRegardsEnemy(CharacterSnapshot target)
    {
        if (player.Selected().LastOrDefault() is not { } lead) return false;
        if (player.Session is Host.WorldSession local) return local.World.RegardsEnemy(lead.Id, target.Id);

        return !player.IsViewers(target) && player.PointerPanel.Hostile(target);
    }

    /// <summary>
    /// A caged character's own rows (<c>FUN_1407a6bc0</c>'s imprisoned branch; the cage's lock, pick, force and site rows are its cage's menu beside
    /// these, <see cref="CharacterMenu"/>): Talk To (12) and Loot (26); in an open cage or the player's own Escape (207, the selected prisoner), else
    /// Set Free (110) out of the player's own cage (locked too) and Pick Up (225, a mate lifts it out; out of another faction's cage a crime, locks.md "Cages and
    /// beds"); Stealth KO (228) out of any cage but the player's.
    /// </summary>
    void PrisonerVerbs(List<(string, Action)> verbs, CharacterSnapshot target, PrisonView prison, IReadOnlyList<CharacterId> selection, bool down)
    {
        var id = target.Id;
        bool selected = selection.Contains(id);
        if (!down) AddTalkVerb(verbs, target);

        // 26 unless it is the player's and selected: Trade for the player's own, else Loot (a pickpocket while it is awake).
        if (target.CanOpenInventory && !(player.IsViewers(target) && selected)) verbs.Add(InventoryVerb(target));

        bool ownCage = prison.CageOwner == player.Viewer.Faction;

        // Set Free is the occupant's row only in the player's own cage (another faction's has it in the cage's menu); never for a dead or knocked-out
        // one (Set Free wants a conscious target, precondition 125). The own cage frees its prisoner while locked too (the release unlocks it).
        if (ownCage && !selected && !down && target.CarriedBy.IsNone)
            verbs.Add(("Set Free", () => player.Say(new SetFreeOrder([], id) { Tick = player.Session.CommandTick })));

        // Escape for the selected prisoner (every selected one, FUN_1407f9e20) once the cage is open, and in the player's own cage locked too (it
        // unlocks it first, CageEscape). Pick Up out of an unlocked cage or the player's own cage, locked too (lifting out unlocks it, locks.md
        // "Cages and beds", #2670). A prisoner whose cage is gone (a save from before it was let out with the cage) has no lock to hold it.
        bool cageGone = prison is { Locked: true, LockLevel: < 0 };
        if ((ownCage || cageGone || !prison.Locked) && selected && !down)
            verbs.Add(("Escape", () => player.Say(new GetOutOrder(player.SelectedIds()) { Tick = player.Session.CommandTick })));

        if ((ownCage || !prison.Locked) && !selected && target.CarriedBy.IsNone)
        {
            if (OfferPickUpVerb(target) is { } offer) verbs.Add(offer);
            else verbs.Add(PickUpVerb(target));
        }

        // 228 when neither the prisoner nor its cage is the player's (FUN_1407a6bc0's imprisoned row), so a Rebirth pole's slave too (#757).
        if (!ownCage) AddStealthKoVerb(verbs, target, selection);
    }

    /// <summary>
    /// Stealth KO (228) with its chance, when the selection can knock the target out from behind (<see cref="CharacterSnapshot.StealthKoChance"/>:
    /// a sneaking member, a target that is no animal and not the player's).
    /// </summary>
    void AddStealthKoVerb(List<(string, Action)> verbs, CharacterSnapshot target, IReadOnlyList<CharacterId> selection)
    {
        if (target.StealthKoChance is not { } chance) return;

        var id = target.Id;
        verbs.Add((WithChance("Stealth KO", chance), () => player.Say(new StealthKoOrder(selection, id) { Tick = player.Session.CommandTick })));
    }

    /// <summary>
    /// One of the player's own characters: another one than the selection is followed (31) or, unless down, guarded (45,
    /// <see cref="FollowOrder.Guard"/>), its inventory opened beside the selection's (26, labelled Trade for the player's own), and picked up (225),
    /// standing too when it carries no one (<c>FUN_1407a6bc0</c>, <b>Observed</b>). A selected one crawling by choice gets Stand Up (28, the
    /// selection's order), then Put Down (69) when a selected character carries someone, so the carrier's portrait drops the body. A member of a squad the player does not lead (<see cref="PlayerInterface.Independent"/>, Meitou only) keeps its own
    /// inventory and carries on standing: it is picked up only while down and gets no free Trade (26); a standing one keeping a shop a code mod
    /// gave its squad (<see cref="CharacterSnapshot.IsTrader"/>) gets the paid Trade first. Another clan's character (not
    /// <see cref="PlayerInterface.IsViewers"/>) is picked up only while down, as an NPC.
    /// </summary>
    void OwnCharacterVerbs(List<(string, Action)> verbs, CharacterSnapshot target, IReadOnlyList<CharacterId> selection, bool down,
        bool canFollow)
    {
        var id = target.Id;
        bool independent = player.Independent(id);

        if (selection.Contains(id))
        {
            if (target.StayingLow)
                verbs.Add(("Stand Up", () => player.Say(new StandUpCommand(selection) { Tick = player.Session.CommandTick })));

            var carriers = player.OrderTakers().Where(c => !c.Carrying.IsNone).Select(c => c.Id).ToArray();
            if (carriers.Length > 0 && target.CarriedBy.IsNone) verbs.Add(PutDownVerb(carriers));

            return;
        }

        // A member of an independent squad keeping a shop a code mod gave it (Meitou only): the paid Trade, sent by the selected standing character
        // nearest it, as an NPC trader's.
        if (independent && target.IsTrader && !down && Customer(target) is { } customer)
            verbs.Add(("Trade", () => player.Say(new Simulation.Trading.OpenTrade(customer.Id, id) { Tick = player.Session.CommandTick })));

        // Bodyguard (45): follows and defends the target; with Shift it is the Bodyguard job (SquadPanel). Not for a down one, carried or not
        // (docs/game/ui-input.md "Context menu verbs").
        if (!down)
            verbs.Add(("Bodyguard", () => player.Say(new FollowOrder(selection, id) { Guard = true, Tick = player.Session.CommandTick })));

        if (canFollow)
            verbs.Add(("Follow", () => player.Say(new FollowOrder(selection, id) { Tick = player.Session.CommandTick })));
        if (target.CarriedBy.IsNone && (down || (target.Carrying.IsNone && !independent && player.IsViewers(target))))
            verbs.Add(("Pick Up", () => player.Say(new PickUpOrder([], id) { Tick = player.Session.CommandTick })));
        if (target.CanOpenInventory && !independent) verbs.Add(InventoryVerb(target));
    }

    /// <summary>
    /// Put Down (69): the selected characters carrying the target set it down.
    /// </summary>
    (string, Action) PutDownVerb(CharacterId[] carriers) =>
        ("Put Down", () => player.Say(new PutDownOrder(carriers) { Tick = player.Session.CommandTick }));

    /// <summary>
    /// Loot (26), or Trade for the player's own character: opens the target's inventory beside the selection's. Offered when
    /// <see cref="CharacterSnapshot.CanOpenInventory"/> says the simulation will.
    /// </summary>
    (string, Action) InventoryVerb(CharacterSnapshot target)
    {
        var id = target.Id;

        void Open() => player.Say(new OpenLootOrder([], id) { Tick = player.Session.CommandTick });

        // With Shift the verb is an order on the target like any other: Trade on an own character (a character hand, not a building) falls through to
        // the TaskData lookup of order 26, so it adds the Foraging animals job like Loot does (FUN_1407fa650, Verified), not the window.
        return (player.IsViewers(target) ? "Trade" : "Loot", () => player.SquadWindows.OrderOrJob(Data.Gameplay.Ai.TaskType.LootTarget, id, Open));
    }

    /// <summary>
    /// Throw out of town (273) or home (223), exclusive (<c>FUN_140793d80</c>, docs/game/ui-input.md): in a town of the player's (the town the target
    /// stands in) 273 is offered when the target is inside the town walls and the lead does not regard it as friendly; elsewhere 223 when the
    /// character lies in one of the player's buildings (Meitou: <see cref="CharacterSnapshot.InPlayerBuilding"/>). Both are always jobs (the dispatch
    /// makes them one with or without Shift), carried out by the intruder errands.
    /// </summary>
    void ThrowOutVerb(List<(string, Action)> verbs, CharacterSnapshot target, IReadOnlyList<CharacterId> selection)
    {
        var id = target.Id;

        if (player.Session.CurrentSnapshot.VerbFactsOf(id) is { Town: TownOwnership.Player } facts)
        {
            if (facts.InsideWalls && !facts.LeadRegards)
            {
                verbs.Add(("Throw out of town", () =>
                {
                    var throwOut = Data.Gameplay.Ai.TaskType.PickupIntrudersTown;
                    player.Say(new Simulation.Production.AddOrderJob(selection, throwOut, id) { Tick = player.Session.CommandTick });
                }));
            }

            return;
        }

        if (!target.InPlayerBuilding) return;

        verbs.Add(("Throw out of home", () =>
        {
            var throwOut = Data.Gameplay.Ai.TaskType.PickupIntruders;
            player.Say(new Simulation.Production.AddOrderJob(selection, throwOut, id) { Tick = player.Session.CommandTick });
        }));
    }

    /// <summary>
    /// Another faction's character (docs/game/ui-input.md "Context menu verbs"). Standing: Talk To (12), Stealth KO (228, with its chance) while a
    /// selected character sneaks; against a hostile one Attack All (16) and Attack Target (5), against anyone else Attack Unprovoked (61), Bodyguard
    /// (45) and Follow (31); Meitou adds Trade with a trader (its quick order). With the lead on a turret every attack becomes Shoot At (235). Down
    /// or asleep: Loot (26, a pickpocket on a sleeper), the pick-up verb (<see cref="PickUpVerb"/>) and Throw out of home or town
    /// (<see cref="ThrowOutVerb"/>).
    /// </summary>
    void OtherCharacterVerbs(List<(string, Action)> verbs, CharacterSnapshot target, IReadOnlyList<CharacterId> selection, bool down)
    {
        if (down) DownVerbs(verbs, target, selection);
        else if (target.Asleep) AsleepVerbs(verbs, target, selection);
        else StandingVerbs(verbs, target, selection);
    }

    /// <summary>
    /// <see cref="OtherCharacterVerbs"/> on a down character: Loot, and unless someone carries the body the pick-up verb, Stealth KO and Throw out.
    /// </summary>
    void DownVerbs(List<(string, Action)> verbs, CharacterSnapshot target, IReadOnlyList<CharacterId> selection)
    {
        var id = target.Id;
        if (target.CanOpenInventory) verbs.Add(InventoryVerb(target));
        if (!target.CarriedBy.IsNone) return;   // no pick-up verb or Throw out of home for a carried body

        bool needsOffer = NeedsPickUpOffer(target);
        if (!needsOffer) verbs.Add(PickUpVerb(target));
        // 228 on a down character too (FUN_1407a6bc0:583-594).
        AddStealthKoVerb(verbs, target, selection);

        if (!needsOffer) ThrowOutVerb(verbs, target, selection);
    }

    /// <summary>
    /// Not standing (the original's state 1): Loot (a pickpocket), the pick-up verb and Stealth KO; not hostile, also Attack Unprovoked,
    /// Bodyguard and Talk To.
    /// </summary>
    void AsleepVerbs(List<(string, Action)> verbs, CharacterSnapshot target, IReadOnlyList<CharacterId> selection)
    {
        var id = target.Id;
        if (target.CanOpenInventory) verbs.Add(InventoryVerb(target));

        if (!target.IsPlayer || player.PointerPanel.Hostile(target))
        {
            verbs.Add(PickUpVerb(target));
            ThrowOutVerb(verbs, target, selection);
        }

        AddStealthKoVerb(verbs, target, selection);

        if (player.PointerPanel.Hostile(target)) return;

        verbs.Add(("Attack Unprovoked",
            () => player.Say(new AttackOrder(selection, id) { Tick = player.Session.CommandTick, Picked = true, Unprovoked = true })));
        verbs.Add(("Bodyguard", () => player.Say(new FollowOrder(selection, id) { Guard = true, Tick = player.Session.CommandTick })));
        AddTalkVerb(verbs, target);
    }

    /// <summary>
    /// A standing character: Talk To, Trade with a trader, then Shoot At from a turret, else Stealth KO and the attacks (hostile) or the
    /// peaceful verbs (<see cref="PeacefulVerbs"/>).
    /// </summary>
    void StandingVerbs(List<(string, Action)> verbs, CharacterSnapshot target, IReadOnlyList<CharacterId> selection)
    {
        var id = target.Id;
        bool onTurret = player.Selected().LastOrDefault() is { Turret: not null };
        bool hostile = player.PointerPanel.Hostile(target);
        AddTalkVerb(verbs, target);

        // The customer is the selected character nearest the trader that stands (as the quick order's lead), not the first selected.
        // A trader with Trade lines trades only while it has something to say to that customer (#3277).
        if (target.IsTrader && (target.TradesWithoutTalk || target.CanTalkAsCustomer) && !hostile && Customer(target) is { } customer)
            verbs.Add(("Trade", () => player.Say(new Simulation.Trading.OpenTrade(customer.Id, id) { Tick = player.Session.CommandTick })));

        // A standing character only a mod's inventory access filter opens (a slave or resident the player manages, a pickpocket target).
        if (target.ModOpensInventory) verbs.Add(InventoryVerb(target));

        if (onTurret)
        {
            // The lead mans a turret: the attacks give way to Shoot At (235), given to every selected character with its queue cleared
            // (FUN_1407f9e20); one on no turret holds it blocked.
            verbs.Add(("Shoot At", () => player.Say(new ShootAtOrder(player.SelectedIds(), id) { Tick = player.Session.CommandTick })));
            return;
        }

        AddStealthKoVerb(verbs, target, selection);

        if (hostile)
        {
            // Fighting back at someone attacking the squad is defence, not an assault on its faction (as the quick order).
            verbs.Add(("Attack All", () => AttackAll(selection, target)));
            verbs.Add(("Attack Target",
                () => player.Say(new AttackOrder(selection, id) { Tick = player.Session.CommandTick, Picked = true, Defensive = target.FightsPlayer })));
            return;
        }

        PeacefulVerbs(verbs, target, selection);
    }

    /// <summary>
    /// A standing character that is not hostile: Attack Unprovoked, Bodyguard, Follow, and Pick Up when it regards the lead (never on a diplomat
    /// or another clan's character).
    /// </summary>
    void PeacefulVerbs(List<(string, Action)> verbs, CharacterSnapshot target, IReadOnlyList<CharacterId> selection)
    {
        var id = target.Id;
        verbs.Add(("Attack Unprovoked",
            () => player.Say(new AttackOrder(selection, id) { Tick = player.Session.CommandTick, Picked = true, Unprovoked = true })));
        verbs.Add(("Bodyguard", () => player.Say(new FollowOrder(selection, id) { Guard = true, Tick = player.Session.CommandTick })));
        verbs.Add(("Follow", () => player.Say(new FollowOrder(selection, id) { Tick = player.Session.CommandTick })));
        // Never on another clan's character: it is lifted only once down (CarrySystem.AwakeFriend takes no player character).
        if (!target.IsDiplomat && !target.IsPlayer && player.Session.CurrentSnapshot.VerbFactsOf(id) is { RegardsLead: true })
        {
            // A plain 225 here: never Kidnap (FUN_1407a6bc0).
            verbs.Add(("Pick Up", () => player.Say(new PickUpOrder([], id) { Tick = player.Session.CommandTick })));
        }
    }

    /// <summary>
    /// How far from the clicked enemy Attack All looks for the others (an engine choice: the original's order 16 is "Attacking enemies", whose reach
    /// is <b>Unknown</b>).
    /// </summary>
    const float AttackAllRadius = 800;

    /// <summary>
    /// Attack All (16, "Attacking enemies"; <b>engine</b> reading): every standing hostile character within <see cref="AttackAllRadius"/> of the
    /// clicked one is a target, and each selected character attacks the nearest of them to itself.
    /// </summary>
    void AttackAll(IReadOnlyList<CharacterId> selection, CharacterSnapshot clicked)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var foes = snapshot.Characters
            .Where(c => c.Id == clicked.Id
                || player.PointerPanel.StandingHostile(c) && Vector3.Distance(c.Position, clicked.Position) <= AttackAllRadius)
            .ToList();
        if (foes.Count == 0) return;

        var groups = new Dictionary<CharacterId, List<CharacterId>>();

        foreach (var id in selection)
        {
            if (snapshot.Characters.FirstOrDefault(c => c.Id == id) is not { } mine) continue;
            if (foes.MinBy(f => Vector3.DistanceSquared(f.Position, mine.Position)) is not { } foe) continue;

            if (!groups.TryGetValue(foe.Id, out var list)) groups[foe.Id] = list = [];

            list.Add(id);
        }

        foreach (var (foeId, attackers) in groups)
        {
            bool defensive = foes.First(f => f.Id == foeId).FightsPlayer;
            player.Say(new AttackOrder(attackers, foeId) { Tick = player.Session.CommandTick, Defensive = defensive });
        }
    }

    /// <summary>
    /// The pick-up verb (<c>FUN_140796f80</c>, docs/game/ui-input.md "Context menu verbs"): Pick Up (225) unless every gate passes for Kidnap (246):
    /// the target is of another faction than the lead, stands in a town of a faction that is not the player's, is of a real faction, does not regard
    /// the lead as friendly (or is a trader squad's member or a Diplomat), has no bounty with its town's law and is no Bandit, and is not
    /// caged. Kidnap shows the chance column (<c>Character::getKidnappingChance</c>) and gives the kidnap order (a sleeper too; the roll on arrival,
    /// docs/game/carry-loot.md "Kidnapping").
    /// </summary>
    (string, Action) PickUpVerb(CharacterSnapshot target)
    {
        var id = target.Id;
        if (target.Prison is null && player.Selected().LastOrDefault() is { } lead && KidnapOffered(lead, target))
        {
            return (WithChance("Kidnap", target.KidnapChance ?? 100),
                () => player.Say(new PickUpOrder([], id) { Tick = player.Session.CommandTick, Kidnap = true }));
        }

        return ("Pick Up", () => player.Say(new PickUpOrder([], id) { Tick = player.Session.CommandTick }));
    }

    /// <summary>
    /// The pick-up verb's Kidnap branch (<c>FUN_140796f80</c>); without the world's facts (no population) it is not offered.
    /// </summary>
    bool KidnapOffered(CharacterSnapshot lead, CharacterSnapshot target)
    {
        if (target.Faction == lead.Faction || player.Session.CurrentSnapshot.VerbFactsOf(target.Id) is not { } facts)
            return false;
        if (facts.Town != TownOwnership.Other || facts.NotReal) return false;
        if (facts.RegardsLead && !facts.SquadTrader && !target.IsDiplomat) return false;

        return facts.Bounty < 1 && !facts.Bandit;
    }

    /// <summary>
    /// A container (the original's building branch for a storage with an inventory): unlocked, Inventory (the player's) or Loot (26); one not the
    /// player's (an unowned one too) locked, Pick Lock (76). The menu's orders skip the quick click's Alt test (<c>FUN_1407fa650</c>), so Loot on
    /// another faction's container takes from it at once (a shop container's stock is stolen from); a locked one also has Use Tools and Use
    /// Strength (285, 286). A town's research bench, a container by its books, also has Use (87). Not built: Auto-Haul (124) on an interior
    /// container.
    /// </summary>
    internal List<(string Caption, Action Give)> ContainerVerbs(ContainerSpot container)
    {
        var verbs = GameContainerVerbs(container);
        var target = new UiMenuTarget(UiMenuTargetKind.Container, container.Record, container.Position) { Id = container.Id, Record = container.Record };
        verbs.AddRange(player.ModTargetVerbs(target));
        return verbs;
    }

    /// <summary>
    /// A container's own verbs (<see cref="ContainerVerbs"/>, without the code mods' rows).
    /// </summary>
    List<(string Caption, Action Give)> GameContainerVerbs(ContainerSpot container)
    {
        var verbs = new List<(string, Action)>();
        if (player.SelectedIds().Count == 0) return verbs;

        bool own = container.Owner == player.Viewer.Faction;
        if (player.TownMachines.IsBench(container)) verbs.Add(("Use", () => player.TownMachines.UseBench(container)));

        if (!container.Locked) verbs.Add((own ? "Inventory" : "Loot", () => OpenContainer(container.Id, true)));
        else
        {
            if (!own) verbs.Add((PickLockCaption(container.Position, container.Level, true), () => OpenContainer(container.Id, true)));

            verbs.Add(("Use Tools",
                () => player.Say(new ForceLockOrder([], container.Id, LockForce.Tools) { Tick = player.Session.CommandTick })));
            verbs.Add(("Use Strength",
                () => player.Say(new ForceLockOrder([], container.Id, LockForce.Strength) { Tick = player.Session.CommandTick })));
        }

        return verbs;
    }

    /// <summary>
    /// The open order for a container (Alt: another faction's locked one is picked, a shop's taken from).
    /// </summary>
    internal void OpenContainer(string id, bool alt)
    {
        // A container whose window was closed opens again when it is asked for (the sim may not have dropped it yet, e.g. while paused).
        player.Production.ClosedMachine = null;
        player.Say(new Simulation.Items.OpenContainerOrder([], id, alt) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// A door (the original's door branch): unlocked, the player's own gets Lock (77), every one Open (72) or Close (73); locked, the player's Unlock
    /// (140), another faction's Pick Lock (76). Lock and Unlock are task orders on this one door
    /// (<see cref="Meitou.Simulation.Locks.DoorLockOrder"/>: the nearest selected character walks there and works 3.3 s); the panel's buttons toggle
    /// the building. A locked one also has Use Tools, Use Strength and Smash (285, 286, 226: <see cref="Meitou.Simulation.Locks.ForceLockOrder"/>).
    /// The player's broken door has Repair (95) alone; a damaged one Repair first, then the rest.
    /// </summary>
    internal List<(string Caption, Action Give)> DoorVerbs((DoorPick Door, bool Locked) pick)
    {
        var verbs = GameDoorVerbs(pick);
        var target = new UiMenuTarget(UiMenuTargetKind.Door, Loc.Tr("Door"), pick.Door.Position) { Id = pick.Door.Id };
        verbs.AddRange(player.ModTargetVerbs(target));
        return verbs;
    }

    /// <summary>
    /// A door's own verbs (<see cref="DoorVerbs"/>, without the code mods' rows).
    /// </summary>
    List<(string Caption, Action Give)> GameDoorVerbs((DoorPick Door, bool Locked) pick)
    {
        var verbs = new List<(string, Action)>();
        if (player.SelectedIds().Count == 0) return verbs;

        var door = pick.Door;
        bool own = door.Owner == player.Viewer.Faction;
        bool canRepair = own || DiplomacySection.CanRepair(player.Session.CurrentSnapshot, door.Owner);

        // A broken door is repaired (95, the building branch of FUN_1407fc6e0); with Shift the Engineer job (125) too.
        if (player.Furniture.DoorBroken(door))
        {
            if (canRepair)
                verbs.Add(("Repair", () => player.Furniture.RepairDoor(door)));

            return verbs;
        }

        // A damaged one (below its whole progress) is repaired too, before the door's own verbs, locked or not (FUN_1407a6bc0: 95 when damaged,
        // then the door's rows; #1571).
        if (canRepair && player.Furniture.DoorDamaged(door))
            verbs.Add(("Repair", () => player.Furniture.RepairDoor(door)));

        if (pick.Locked)
        {
            if (own)
                verbs.Add(("Unlock", () => player.Say(new DoorLockOrder([], door.Id, false) { Tick = player.Session.CommandTick })));
            else
            {
                int level = player.Session.CurrentSnapshot.Doors.GetValueOrDefault((door.Building, door.Door)).Level;
                verbs.Add((PickLockCaption(door.Position, level, true),
                    () => player.Say(new DoorOrder([], door.Id, true) { Tick = player.Session.CommandTick })));
            }

            verbs.Add(("Use Tools", () => player.Say(new ForceLockOrder([], door.Id, LockForce.Tools) { Tick = player.Session.CommandTick })));
            verbs.Add(("Use Strength", () => player.Say(new ForceLockOrder([], door.Id, LockForce.Strength) { Tick = player.Session.CommandTick })));
            verbs.Add(("Smash", () => player.Say(new ForceLockOrder([], door.Id, LockForce.Smash) { Tick = player.Session.CommandTick })));
            return verbs;
        }

        if (own)
            verbs.Add(("Lock", () => player.Say(new DoorLockOrder([], door.Id, true) { Tick = player.Session.CommandTick })));

        bool open = player.Session.CurrentSnapshot.Doors.GetValueOrDefault((door.Building, door.Door)).Motion is DoorMotion.Open or DoorMotion.Opening;
        verbs.Add((open ? "Close" : "Open", () => player.Say(new DoorOrder([], door.Id) { Tick = player.Session.CommandTick })));
        return verbs;
    }

    /// <summary>
    /// A right press on a character with verbs starts the hold timer (true); the quick order, if any, waits for the release.
    /// </summary>
    internal bool ContextPress(Vector2 p, Action? quick)
    {
        if (player.Picking.PickWhere(p, _ => true) is not { } id) return false;

        return ContextPressOn(p, PickedMenu, quick);

        ContextMenu? PickedMenu(Vector2 at) =>
            player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id) is { } target ? CharacterMenu(target, at) : null;
    }

    /// <summary>
    /// A right press on a target whose <paramref name="build"/> has verbs (true): the hold timer starts, the menu opens after <paramref name="hold"/>
    /// seconds (<see cref="ContextHoldSeconds"/> by default) and <paramref name="quick"/> waits for the release.
    /// </summary>
    internal bool ContextPressOn(Vector2 p, Func<Vector2, ContextMenu?> build, Action? quick, double hold = ContextHoldSeconds)
    {
        ContextMenu? Fresh(Vector2 at)
        {
            RowsTarget = null;
            return build(at);
        }

        if (Fresh(p) is null) return false;

        _contextPending = (Fresh, p, System.Diagnostics.Stopwatch.GetTimestamp(), hold, quick);
        return true;
    }

    /// <summary>
    /// Once a frame: a press held long enough opens the menu. When <paramref name="now"/> is true, opens any pending menu immediately.
    /// </summary>
    internal void UpdateContextMenu(bool now = false)
    {
        if (_contextPending is not { } pending
            || !now && System.Diagnostics.Stopwatch.GetElapsedTime(pending.Since).TotalSeconds < pending.Hold)
        {
            return;
        }

        _contextPending = null;
        OpenMenu = pending.Menu(pending.At);
    }

    /// <summary>
    /// The right button let go: a press released before the menu opened gives the quick order.
    /// </summary>
    internal void ContextRelease()
    {
        if (_contextPending is not { } pending) return;

        _contextPending = null;
        pending.Quick?.Invoke();
    }

    /// <summary>
    /// A mouse button let go while the menu is open (<c>FUN_1407a7f10</c>, <c>FUN_1407ac8c0</c>): a verb row under the cursor gives its order,
    /// whichever button it is (the row's release handler tests none), and the menu closes. The menu opens on the held command button and closes when
    /// that button is let go, so the right release always ends it; a left release over a row acts, elsewhere nothing (the menu stays while the
    /// command button is held). True when the event was the menu's.
    /// </summary>
    internal bool ContextMenuRelease(MouseButton button, Vector2 p)
    {
        if (OpenMenu is null) return false;

        var row = player.UiVisible ? MyGuiPresentation.HitTest(player.ArrangeUi(), p.X, p.Y) : null;

        if (row is { Action: "meitou:context" })
        {
            player.InterfaceSounds.SoundForAction("context", row.Argument);
            ContextAction(row.Argument);
            return true;
        }

        if (button != MouseButton.Right)
            return false;   // another button's release still ends what its press began (a drag, a window move)

        CloseContextMenu();
        return true;
    }

    /// <summary>
    /// A verb picked: the menu closes and verb <paramref name="argument"/> (its index) gives its order.
    /// </summary>
    internal void ContextAction(string argument)
    {
        var menu = OpenMenu;
        OpenMenu = null;

        // A row of the second menu names it by its prefix.
        if (argument.StartsWith(BesideRow, StringComparison.Ordinal))
        {
            menu = menu?.Beside;
            argument = argument[BesideRow.Length..];
        }

        if (menu is not null && int.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out int i) && i < menu.Verbs.Count)
            menu.Verbs[i].Give();
    }

    /// <summary>
    /// Closes the menu (true when one was open).
    /// </summary>
    internal bool CloseContextMenu()
    {
        bool open = OpenMenu is not null;
        OpenMenu = null;
        _contextPending = null;
        return open;
    }

    /// <summary>
    /// The menu as the original lays it out: a floating panel an eighth of the screen wide, the name on top, a button per verb, beside the cursor and
    /// kept on screen. When a verb has a chance, every button keeps the layout's width and the chance shows beside it as "N%", red at 0 to green at
    /// 100 (<c>ContextMenuGUI::show</c>); else the buttons fill the row. The second menu (<see cref="ContextMenu.Beside"/>) has its right edge where
    /// the first's left edge is (<c>FUN_1407a7fe0</c>: the position kept on screen, then its own width taken off, <b>Observed</b>); a menu with no row
    /// is not shown.
    /// </summary>
    internal void AddContextMenu(List<UiControl> controls)
    {
        if (OpenMenu is not { } menu) return;

        float w = MathF.Max(200, player.Width * 0.125f);
        float x = Math.Clamp(menu.At.X + 12, 0, Math.Max(0, player.Width - w));
        if (menu.Verbs.Count > 0) AddMenuPanel(controls, menu, x, w, "context-", "");
        if (menu.Beside is { Verbs.Count: > 0 } beside) AddMenuPanel(controls, beside, x - w, w, "context-beside-", BesideRow);
    }

    /// <summary>
    /// Index of the first faction verb in <paramref name="verbs"/>, or -1 when the menu has none.
    /// </summary>
    static int FirstFactionIndex(IReadOnlyList<(string Caption, Action Give)> verbs)
    {
        for (int i = 0; i < verbs.Count; i++)
            if (IsFaction(verbs[i].Give)) return i;

        return -1;
    }

    /// <summary>
    /// One menu's panel at <paramref name="x"/>, <paramref name="w"/> wide, its controls named with <paramref name="names"/> and its rows'
    /// arguments with <paramref name="rows"/>.
    /// </summary>
    void AddMenuPanel(List<UiControl> controls, ContextMenu menu, float x, float w, string names, string rows)
    {
        // Kenshi_ContextMenu: Root 0.125 x 0.0685 of the screen for the title and one option, the title 47.3 % of that height, an option the rest; in
        // an option the button at x 0.0208 w 0.7917 and the Value box at x 0.8125 w 0.1875, both y 0.0513 h 0.8974.
        float full = MathF.Max(64, player.Height * 0.0685185f);
        float titleH = full * 0.472973f, optionH = full - titleH;
        int factionSplit = FirstFactionIndex(menu.Verbs);
        float sepGap = factionSplit > 0 ? optionH * FactionSeparatorFraction : 0f;
        float h = titleH + optionH * menu.Verbs.Count + sepGap + 6;
        float y = Math.Clamp(menu.At.Y, 0, Math.Max(0, player.Height - h));
        var ink = new Vector4(0.86f, 0.82f, 0.71f, 1);
        bool chances = menu.Verbs.Any(v => SplitChance(v.Caption).Chance is not null);
        float buttonW = chances ? w * 0.791667f : w * (1 - 2 * 0.0208333f);
        controls.Add(new(names + "menu", "Widget", new(x, y, w, h), "", "", "Kenshi_FloatingPanelSkin", true, new Dictionary<string, string>(),
            new(0.1f, 0.09f, 0.08f, 0.94f), ink, Pickable: true));
        controls.Add(new(names + "title", "TextBox", new(x + 6, y + 2, w - 12, titleH), menu.Title, "", "", true,
            new Dictionary<string, string> { ["FontName"] = "Kenshi_StandardFont_Medium", ["TextAlign"] = "Center" }, default, ink));

        if (factionSplit > 0)
        {
            float sepY = y + titleH + factionSplit * optionH + sepGap * 0.5f;
            float inset = w * 0.06f;
            controls.Add(new(names + "sep", "Widget", new(x + inset, sepY - 0.5f, w - inset * 2f, 1f), "", "", "", true,
                new Dictionary<string, string>(), FactionSeparatorColour, Pickable: false));
        }

        for (int i = 0; i < menu.Verbs.Count; i++)
        {
            var (caption, chance) = SplitChance(menu.Verbs[i].Caption);
            float extraY = factionSplit > 0 && i >= factionSplit ? sepGap : 0f;
            float rowY = y + titleH + i * optionH + extraY + optionH * 0.0512821f, rowH = optionH * 0.897436f;
            var rowInk = RowInk(menu.Verbs[i].Give, ink);
            bool admin = IsHighlighted(menu.Verbs[i].Give);
            string row = i.ToString(CultureInfo.InvariantCulture);
            var props = new Dictionary<string, string> { ["FontName"] = "Kenshi_PaintedTextFont_Medium", ["TextAlign"] = "Center" };
            if (admin)
            {
                props["Colour"] = AdminVerbSkinTint;
                props[AdminHighlightProperty] = "true";
            }

            controls.Add(new($"{names}verb-{row}", "Button", new(x + w * 0.0208333f, rowY, buttonW, rowH), Loc.Tr(caption),
                "meitou:context", "Kenshi_Button1Skin", true, props,
                admin ? AdminVerbBackground : default, rowInk, HoverColour: admin ? AdminVerbHover : VerbHover, Pickable: true, Argument: rows + row));
            if (chance is not { } c) continue;

            float p = Math.Clamp(c * 0.01f, 0, 1);
            controls.Add(new($"{names}chance-{row}", "TextBox", new(x + w * 0.8125f, rowY, w * 0.1875f, rowH),
                c.ToString("0", CultureInfo.InvariantCulture) + "%", "", "", true,
                new Dictionary<string, string> { ["FontName"] = "Kenshi_StandardFont_Medium", ["TextAlign"] = "Center" }, default,
                new Vector4(1 - p, p, 0, 1)));
        }
    }

    /// <summary>
    /// The <c>--scene menu</c> harness (ScreenshotScenes): opens at once, with no hold, the context menu of the <paramref name="kind"/> ("character",
    /// "door", "container", "cage") nearest to <paramref name="near"/> that is on screen; its title and verbs are printed. False when there is none
    /// or it has no verbs.
    /// </summary>
    internal bool OpenSceneMenu(string kind, Vector3 near)
    {
        CloseContextMenu();
        if (kind == "character") return OpenSceneCharacterMenu(near);

        var snap = player.Session.CurrentSnapshot;
        (string Title, Vector3 At, List<(string Caption, Action Give)> Verbs)? found = kind switch
        {
            "door" => snap.DoorPicks
                .OrderBy(d => Vector3.DistanceSquared(d.Position, near))
                .Select(d => (Loc.Tr("Door"), d.Position, DoorVerbs((d, snap.Doors.GetValueOrDefault((d.Building, d.Door)).Locked))))
                .FirstOrDefault(),
            "container" => snap.Containers
                .OrderBy(c => Vector3.DistanceSquared(c.Position, near))
                .Select(c => (c.Record, c.Position, ContainerVerbs(c)))
                .FirstOrDefault(),
            "cage" => snap.Cages
                .OrderBy(c => Vector3.DistanceSquared(c.Position, near))
                .Select(c => (Loc.Tr("Cage"), c.Position, player.Furniture.CageVerbs(c)))
                .FirstOrDefault(),
            _ => null,
        };
        if (found is not { } f || f.Verbs is null || player.Project(f.At) is not { } px) return false;

        OpenMenu = Menu(f.Title, px, f.Verbs);
        Console.WriteLine($"scene     menu {kind} '{f.Title}' at {f.At.X:0}, {f.At.Z:0}: {string.Join(" | ", f.Verbs.Select(v => v.Caption))}");
        return OpenMenu is not null;
    }

    /// <summary>
    /// The harness's character menu (<see cref="OpenSceneMenu"/>): that of the character nearest <paramref name="near"/> not of the player's, with
    /// the second menu beside it (<see cref="CharacterMenu"/>); each menu's title and rows are printed.
    /// </summary>
    bool OpenSceneCharacterMenu(Vector3 near)
    {
        var target = player.Session.CurrentSnapshot.Characters.Where(c => !c.IsPlayer).MinBy(c => Vector3.DistanceSquared(c.Position, near));
        if (target is null || player.Project(target.Position) is not { } px) return false;

        OpenMenu = CharacterMenu(target, px);
        for (var menu = OpenMenu; menu is not null; menu = menu.Beside)
        {
            string rows = string.Join(" | ", menu.Verbs.Select(v => v.Caption));
            Console.WriteLine($"scene     menu character '{menu.Title}' at {target.Position.X:0}, {target.Position.Z:0}: {rows}");
        }

        return OpenMenu is not null;
    }
}
