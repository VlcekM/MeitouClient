using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay.Combat;
using Meitou.Data.Textures;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.DevTools;
using Meitou.Game.DevTools.Agents;
using Meitou.Game.Editor;
using Meitou.Game.Effects;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Title;
using Meitou.Game.Tutorials;
using Meitou.Game.Ui;
using Meitou.Simulation;

namespace Meitou.Game;

/// <summary>
/// The player's hands and the minimal HUD (docs/game/ui-input.md): click or box select, right click move orders (shift queues; holding the
/// button steers: the order follows the cursor),
/// the squad keys, the clock and speed buttons. Everything the player does becomes a <see cref="SimCommand"/> at the world's
/// current tick; this class never touches the simulation's state, it reads the published snapshot.
/// Positions are framebuffer pixels, top-left origin. The host sets <see cref="ViewProjection"/>, <see cref="Eye"/>, <see cref="Width"/>
/// and <see cref="Height"/> each frame (events arrive on the same thread, between frames).
/// </summary>
sealed partial class PlayerInterface(ClientSession session, Func<float, float, float> ground, Func<CharacterSnapshot, Vector3> where)
{
    #region Features

    /// <summary>
    /// The session whose snapshots the interface reads and whose world takes its commands; replaced when a server is joined or left in this process
    /// (<see cref="UseSession"/>).
    /// </summary>
    internal ClientSession Session { get; private set; } = session;

    /// <summary>
    /// Reads and commands <paramref name="next"/> from now on, giving it the formation settings the old session had.
    /// </summary>
    internal void UseSession(ClientSession next)
    {
        Session = next;
        next.FormationDrag = FormationDrag;
        next.SquadFormations = SquadFormations;
    }

    /// <summary>
    /// The session as a world's, for the developer windows that act on the world itself; throws on a replica, which has no world and offers none of them.
    /// </summary>
    internal WorldSession LocalSession =>
        Session as WorldSession ?? throw new InvalidOperationException("this session has no world: it is a replica's");

    /// <summary>
    /// The viewer's own identity and standing as the shown snapshot has it: its faction, money, whether a game has started, the debug switches.
    /// </summary>
    internal Simulation.Player.SeatView Viewer => Session.CurrentSnapshot.Viewer;

    /// <summary>
    /// Whether <paramref name="c"/> is one of the viewer's own characters, as <see cref="Simulation.Player.PlayerFaction.Includes"/> rules it: a player
    /// character of the viewer's faction, or of a faction no player plays while the viewer plays the first (the host's). Another clan's characters are
    /// player characters too, but not the viewer's. Allocates nothing: every character's HUD and feed asks it every frame.
    /// </summary>
    internal bool IsViewers(Simulation.CharacterSnapshot c)
    {
        if (!c.IsPlayer) return false;

        var snapshot = Session.CurrentSnapshot;
        int viewer = snapshot.Viewer.Faction;
        if (c.Faction == viewer) return true;

        return PlaysFirst(snapshot.Players, viewer) && !IsPlayed(snapshot.Players, c.Faction);
    }

    /// <summary>
    /// Whether <paramref name="faction"/> plays the first seat (the host's): no seat 0 of <paramref name="players"/> is of another faction.
    /// </summary>
    static bool PlaysFirst(IReadOnlyList<Simulation.Factions.SeatListing> players, int faction)
    {
        for (int i = 0; i < players.Count; i++)
        {
            if (players[i].Seat == 0 && players[i].Faction != faction) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether a seat of <paramref name="players"/> plays <paramref name="faction"/>.
    /// </summary>
    static bool IsPlayed(IReadOnlyList<Simulation.Factions.SeatListing> players, int faction)
    {
        for (int i = 0; i < players.Count; i++)
        {
            if (players[i].Faction == faction) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the viewer may select <paramref name="c"/>: one of their own characters (<see cref="IsViewers"/>) in a squad they may control
    /// (<see cref="LeftToOthers"/>), or any non-player character while the admin "Control NPCs" cheat is on.
    /// </summary>
    internal bool MaySelect(Simulation.CharacterSnapshot c) =>
        IsViewers(c) ? !LeftToOthers(c) : Viewer.ControlNpcs && Session.MayCheat && !c.IsPlayer;

    /// <summary>
    /// Whether <paramref name="c"/> is in a squad the viewer's faction left to other players only (<see cref="Simulation.SquadView.Controllers"/>)
    /// or the viewer stepped back from as its owner (<see cref="Simulation.SquadView.OwnerSteppedBack"/>).
    /// The server refuses the viewer such a character's selection and orders, so a click on it shows it as another faction's.
    /// </summary>
    bool LeftToOthers(Simulation.CharacterSnapshot c)
    {
        var snapshot = Session.CurrentSnapshot;
        foreach (var squad in snapshot.PlayerSquads)
        {
            if (squad.Id == c.SquadId) return !ClanSection.ViewerControls(snapshot, squad);
        }

        return false;
    }

    /// <summary>
    /// Whether a right click teleports instead of walking: the faction's debug "Move instantly" is on and this session may cheat (in coop a seat that is
    /// not an admin's shares the switch with one that is, and walks).
    /// </summary>
    internal bool InstantMove => Viewer.InstantMove && Session.MayCheat;
    /// <summary>
    /// How the viewer's faction stands to <paramref name="faction"/> (a place in the faction list) in the shown snapshot: the relation, ally,
    /// hostile. Nothing (0, neither) for a faction its row lacks, as <c>FactionRelations.Get</c> answers one the table does not know.
    /// </summary>
    internal Simulation.Factions.FactionStanding StandingTo(int faction) =>
        Session.CurrentSnapshot.Standings is { } row && (uint)faction < (uint)row.Count ? row[faction] : default;
    /// <summary>
    /// The ground height at a point.
    /// </summary>
    internal readonly Func<float, float, float> Ground = ground;
    /// <summary>
    /// Where a character is drawn (between ticks).
    /// </summary>
    internal readonly Func<CharacterSnapshot, Vector3> Where = where;

    /// <summary>
    /// The message panel (the original's MessageRoller, docs/game/ui-screens.md "Messages").
    /// </summary>
    internal MessageRoller MessageRoller => field ??= new(this);
    /// <summary>
    /// The Overview's DIALOGUE log (docs/game/ui-screens.md "Dialogue log").
    /// </summary>
    internal DialogueLog DialogueLog => field ??= new(this);
    /// <summary>
    /// The HUD's text panels as the original fills them (docs/game/ui-screens.md section 4).
    /// </summary>
    internal HudPanels HudPanels => field ??= new(this);
    /// <summary>
    /// The HUD's orders panel (docs/game/ui-screens.md section 4).
    /// </summary>
    internal OrdersPanel OrdersPanel => field ??= new(this);
    /// <summary>
    /// The movement marker (docs/game/ui-input.md "Movement marker").
    /// </summary>
    internal MoveMarker MoveMarker => field ??= new(this);
    /// <summary>
    /// The inventory windows' geometry.
    /// </summary>
    internal InventoryLayout InventoryLayout => field ??= new(this);
    /// <summary>
    /// The scrollbars of scrolled windows and HUD lists (Kenshi_ScrollBarV).
    /// </summary>
    internal ScrollBars ScrollBars => field ??= new(this);
    /// <summary>
    /// The item cells of the inventory, trader and machine grids.
    /// </summary>
    internal ItemCells ItemCells => field ??= new(this);
    /// <summary>
    /// Routes the faithful screens to the features that own them.
    /// </summary>
    internal ScreenRouter ScreenRouter => field ??= new(this);
    /// <summary>
    /// The context menu (the original's ContextMenuGUI, Kenshi_ContextMenu).
    /// </summary>
    internal ContextMenuWindow ContextMenuWindow => field ??= new(this);
    /// <summary>
    /// The front-end windows (docs/game/ui-screens.md).
    /// </summary>
    internal FrontendScreens Frontend => field ??= new(this);
    /// <summary>
    /// The world's picking: what the pointer is over.
    /// </summary>
    internal WorldPicking Picking => field ??= new(this);
    /// <summary>
    /// The mouse pointer and the hover outline.
    /// </summary>
    internal PointerView PointerPanel => field ??= new(this);
    /// <summary>
    /// The character editor (CharacterEditWindow, layout Kenshi_CharacterEditor).
    /// </summary>
    internal CharacterEditorPanel CharacterEditor => field ??= new(this);
    /// <summary>
    /// Production in the UI (docs/simulation.md "Production", docs/game/ui-screens.md "Selected building").
    /// </summary>
    internal ProductionWindows Production => field ??= new(this);
    /// <summary>
    /// Build mode (docs/game/buildings-production.md "Placement" and "Build menu", docs/simulation.md "Buildings").
    /// </summary>
    internal BuildMode Build => field ??= new(this);
    /// <summary>
    /// Clicking a building (docs/game/ui-input.md "Building picking and selection", docs/game/ui-screens.md "Selected building").
    /// </summary>
    internal BuildingSelection BuildingSelection => field ??= new(this);
    /// <summary>
    /// What a click does with the furniture and fixtures of a building.
    /// </summary>
    internal FurnitureUse Furniture => field ??= new(this);
    /// <summary>
    /// What a right click does with a town building that is a machine (a farm, a mine).
    /// </summary>
    internal TownMachineUse TownMachines => field ??= new(this);
    /// <summary>
    /// The code mods' objects under the pointer (docs/modding.md "World objects").
    /// </summary>
    internal ModObjectPicks ModPicks => field ??= new(this);
    /// <summary>
    /// The code mods' world objects, panels and windows (null: no mod registered any).
    /// </summary>
    internal Modding.ModObjects? ModObjects { get; set; }
    /// <summary>
    /// The code mods' windows (docs/modding.md "Mod windows").
    /// </summary>
    internal ModWindows ModWindows => field ??= new(this);
    /// <summary>
    /// The item slots of the code mods' windows (docs/modding.md "Item slots").
    /// </summary>
    internal ModWindowSlots ModWindowSlots => field ??= new(this);
    /// <summary>
    /// Squad management (docs/game/ui-screens.md "Squads tab", the original's SquadManagementScreen).
    /// </summary>
    internal SquadPanel SquadWindows => field ??= new(this);
    /// <summary>
    /// The HUD squad tabs' danger pulse (docs/game/ui-screens.md "Squad bar").
    /// </summary>
    internal SquadTabAlerts SquadTabAlerts => field ??= new(this);
    /// <summary>
    /// The Overview's faction tab (FactionsScreen, docs/game/ui-screens.md "Faction tab").
    /// </summary>
    internal FactionWindow FactionWindow => field ??= new(this);
    /// <summary>
    /// The squad bar's portraits (both UI modes).
    /// </summary>
    internal PortraitBar PortraitBar => field ??= new(this);

    /// <summary>
    /// The portraits of CHARACTER records that code mods show.
    /// </summary>
    internal RecordPortraits RecordPortraits => field ??= new(this);
    /// <summary>
    /// The inventory windows (docs/game/ui-screens.md section 6).
    /// </summary>
    internal InventoryWindows InventoryWindows => field ??= new(this);
    /// <summary>
    /// The tooltip runtime (docs/game/ui-screens.md "Tooltips").
    /// </summary>
    internal TooltipRuntime TooltipRuntime => field ??= new(this);
    /// <summary>
    /// The game view's hotkeys (docs/game/ui-input.md sections 4 and 6).
    /// </summary>
    internal GameHotkeys GameHotkeys => field ??= new(this);
    /// <summary>
    /// Conversations (docs/game/dialogue.md "UI", docs/simulation.md "Dialogue"), the same in both UI modes.
    /// </summary>
    internal DialogueWindow DialogueWindow => field ??= new(this);
    /// <summary>
    /// The character's stats window (docs/game/ui-screens.md).
    /// </summary>
    internal StatsWindow StatsWindow => field ??= new(this);
    /// <summary>
    /// The interface's sounds (docs/audio.md "Interface").
    /// </summary>
    internal InterfaceSounds InterfaceSounds => field ??= new(this);
    /// <summary>
    /// The biome banner (docs/game/ui-screens.md "Biome banner", MainBarGUI::vfunc_10).
    /// </summary>
    internal BiomeBanner BiomeBanner => field ??= new(this);

    /// <summary>
    /// The top-center banner tracking whether the camera pivot is inside the server's PvP zone.
    /// </summary>
    internal PvpZoneBanner PvpZoneBanner => field ??= new(this);

    /// <summary>
    /// The multiplayer banner of the player shops in the town the viewer's characters entered.
    /// </summary>
    internal TownShopsNotice TownShops => field ??= new(this);
    /// <summary>
    /// Player-to-player pick-up offer formatting, commands and Faithful HUD banner.
    /// </summary>
    internal CarryOfferBanner CarryOffers => field ??= new(this);

    /// <summary>
    /// Local Christmas preferences shared by the two HUD styles.
    /// </summary>
    internal ChristmasNotice? ChristmasNotice { get; set; }
    /// <summary>
    /// The shop sign picker of a shop counter's panel.
    /// </summary>
    internal Building.ShopSignPicker ShopSignPicker => field ??= new(this);
    /// <summary>
    /// The low video memory warning at the screen's top left edge.
    /// </summary>
    internal MemoryWarning MemoryWarning => field ??= new(this);
    /// <summary>
    /// The HUD's town panel (TownPanel of Kenshi_MainPanel, docs/game/ui-screens.md "Town panel").
    /// </summary>
    internal TownPanel TownPanel => field ??= new(this);
    /// <summary>
    /// Loose items under the pointer (docs/simulation.md "Ground items").
    /// </summary>
    internal GroundItemPicks GroundItemPicks => field ??= new(this);
    /// <summary>
    /// The New game window's advanced options (docs/game/character-stats.md).
    /// </summary>
    internal AdvancedOptions AdvancedOptions => field ??= new(this);
    /// <summary>
    /// The interface's side of the agent control channel (docs/procedures/agent-play-api.md).
    /// </summary>
    internal AgentOrders AgentOrders => field ??= new(this);
    /// <summary>
    /// The pick &amp; collision inspector (Meitou only).
    /// </summary>
    internal PickInspector Inspector => field ??= new(this);
    /// <summary>
    /// The debug menu's Edit characters window (docs/game/ui-input.md "Edit characters window", Meitou only).
    /// </summary>
    internal DebugCharactersWindow CharactersWindow => field ??= new(this);
    /// <summary>
    /// The debug menu's Items window (docs/game/ui-input.md "Items window", Meitou only).
    /// </summary>
    internal DebugItemsWindow ItemsWindow => field ??= new(this);
    /// <summary>
    /// The debug menu's Spawn window (docs/game/ui-input.md "Spawn window", Meitou only).
    /// </summary>
    internal DebugSpawnWindow SpawnWindow => field ??= new(this);
    /// <summary>
    /// The debug menu's Research window for unlocking or forgetting technologies per player faction.
    /// </summary>
    internal DebugResearchWindow ResearchWindow => field ??= new(this);
    /// <summary>
    /// The debug menu's Faction relations window (docs/game/ui-input.md "Faction relations window", Meitou only).
    /// </summary>
    internal DebugRelationsEditor RelationsEditor => field ??= new(this);
    /// <summary>
    /// The game database loaded by the client scene (available on both host and replica clients), for browsing tradeable items and records.
    /// </summary>
    internal Func<Data.GameDatabase?>? GameDb { get; set; }

    /// <summary>
    /// The shared Hub restoration dialog and its in-town shortcut.
    /// </summary>
    internal Multiplayer.HubWindow HubWindow => field ??= new(this);

    /// <summary>
    /// The live Hub arena and tournament controls.
    /// </summary>
    internal Multiplayer.ArenaWindow ArenaWindow => field ??= new(this);

    /// <summary>
    /// The chat titles modal dialog (<c>/titles</c> / <c>/title</c>).
    /// </summary>
    internal Multiplayer.TitlesWindow TitlesWindow => field ??= new(this);

    /// <summary>
    /// The Feedback and Admin help shortcuts in both UI styles and the feedback form.
    /// </summary>
    internal FeedbackPanel FeedbackPanel => field ??= new(this);

    /// <summary>
    /// Shared support entry point for both HUDs.
    /// </summary>
    internal HelpWindow Help => field ??= new(this);

    /// <summary>
    /// The title's Multiplayer window (Host game, Join game).
    /// </summary>
    internal Multiplayer.MultiplayerDialog MultiplayerDialog => field ??= new(this);

    /// <summary>
    /// Opens the modal Replays browser dialog (wired by the host).
    /// </summary>
    internal Action? OpenReplays { get; set; }

    /// <summary>
    /// The host's menu in play, for the connection that proved the host token.
    /// </summary>
    internal Multiplayer.HostMenuWindow HostMenu => field ??= new(this);

    /// <summary>
    /// The other clans' characters on the host's and the admins' world map.
    /// </summary>
    internal Multiplayer.HostPlayerMap HostPlayerMap => field ??= new(this);

    /// <summary>
    /// The players window, for the host and the admins of a server.
    /// </summary>
    internal Multiplayer.PlayersWindow Players => field ??= new(this);

    /// <summary>
    /// The text chat on a server (docs/replication.md "Chat").
    /// </summary>
    internal Multiplayer.ChatBox Chat => field ??= new(this);

    /// <summary>
    /// Proximity voice chat on a server (docs/replication.md "Proximity voice chat").
    /// </summary>
    internal Multiplayer.VoiceChat Voice => field ??= new(this);

    /// <summary>
    /// The server's greeting, shown in a message box after joining.
    /// </summary>
    internal Multiplayer.MotdPrompt Motd => field ??= new(this);

    /// <summary>
    /// The current connection's private support window.
    /// </summary>
    internal Multiplayer.TicketWindow Tickets => field ??= new(this);

    /// <summary>
    /// A moderator's warning, shown until the player confirms it.
    /// </summary>
    internal Multiplayer.WarningPrompt Warning => field ??= new(this);

    /// <summary>
    /// The server's join rules, shown on first connect until checked and confirmed.
    /// </summary>
    internal Multiplayer.ServerRulesPrompt RulesPrompt => field ??= new(this);

    /// <summary>
    /// The offer of a new clan to a player whose faction has nobody left.
    /// </summary>
    internal Multiplayer.RestartPrompt RestartOffer => field ??= new(this);

    /// <summary>
    /// The chat's panel in the Faithful UI.
    /// </summary>
    internal Multiplayer.FaithfulChatPanel ChatPanel => field ??= new(this);
    /// <summary>
    /// The proximity voice chat status panel in the Faithful UI.
    /// </summary>
    internal Multiplayer.FaithfulVoiceHud VoicePanel => field ??= new(this);
    /// <summary>
    /// The standalone multiplayer trade window and Faithful HUD trade deal notification widget (docs/simulation.md "Multiplayer trade").
    /// </summary>
    internal Ui.ExchangeWindow Exchange => field ??= new(this);
    /// <summary>
    /// The claimable temporary inventory for admin-dismantled building ingredients and its top banner.
    /// </summary>
    internal Ui.DismantleStashWindow DismantleStash => field ??= new(this);
    /// <summary>
    /// The level editor (docs/game/level-editor.md).
    /// </summary>
    internal LevelEditorPanel LevelEditorPanel => field ??= new(this);
    /// <summary>
    /// The tutorial panel and window (TutorialGUI, docs/game/ui-screens.md "Tutorials").
    /// </summary>
    internal TutorialPanel TutorialWindow => field ??= new(this);
    /// <summary>
    /// The Meitou title's main menu, after the Meitou UI kit (docs/meitou-ui.md, "Layout and states").
    /// </summary>
    internal TitleMenu TitleMenu => field ??= new(this);
    /// <summary>
    /// Speech bubbles over the characters that speak (docs/game/dialogue.md "Ambient conversations", the bubble).
    /// </summary>
    internal SpeechBubbles SpeechBubbles => field ??= new(this);
    /// <summary>
    /// Damage and healing numbers over the characters (docs/game/ui-screens.md "Damage floaters").
    /// </summary>
    internal DamageFloaters DamageFloaters => field ??= new(this);
    /// <summary>
    /// The Prospect button and the Prospecting Results window (docs/game/ui-screens.md "Prospecting").
    /// </summary>
    internal ProspectingPanel Prospecting => field ??= new(this);
    /// <summary>
    /// The stealth indicators of a sneaking player character (docs/game/perception.md "Spotting a sneaker").
    /// </summary>
    internal StealthView StealthView => field ??= new(this);
    /// <summary>
    /// The world map (Overview's MAP tab), after the original's MapScreen (docs/game/ui-screens.md "Map").
    /// </summary>
    internal WorldMap WorldMap => field ??= new(this);
    /// <summary>
    /// In-game Alt + click-drag tactical ping menu, screen-space VFX, and ping SFX (<see cref="Ui.TacticalPingOverlay"/>).
    /// </summary>
    internal TacticalPingOverlay TacticalPings => field ??= new(this);
    /// <summary>
    /// Trading (docs/simulation.md "Trade", docs/game/ui-screens.md section 6), shown while the world publishes a trade (TradeView), the same in both
    /// UI modes.
    /// </summary>
    internal TradeWindows TradeWindows => field ??= new(this);
    /// <summary>
    /// The split stack dialog of Meitou's stack splitting (Shift + Alt on a stack, <see cref="InventoryWindows.SplitStacks"/>).
    /// </summary>
    internal StackSplitDialog StackSplitDialog => field ??= new(this);

    /// <summary>
    /// Meitou's rename dialog for a building the player built.
    /// </summary>
    internal Building.RenameBuildingDialog RenameBuildingDialog => field ??= new(this);

    #endregion

    #region View

    /// <summary>
    /// The original's standard text at 1080 p: <c>Kenshi_StandardFont_Medium</c>, 20 pt at 50 dpi (docs/game/ui-screens.md).
    /// </summary>
    internal const float StandardTextPixels = 20 * 50 / 72f;
    /// <summary>
    /// The camera's view-projection, set by the host each frame.
    /// </summary>
    public Matrix4x4 ViewProjection = Matrix4x4.Identity;
    /// <summary>
    /// The camera's eye, set by the host each frame.
    /// </summary>
    public Vector3 Eye;
    /// <summary>
    /// The framebuffer's size in pixels, set each frame.
    /// </summary>
    public int Width = 1, Height = 1;

    /// <summary>
    /// Pointer capture for the seasonal speed slider.
    /// </summary>
    readonly SleighPanel _sleighPanel = new();

    /// <summary>
    /// Side panel shared by pinned and ordinary inventory windows.
    /// </summary>
    internal readonly ChristmasWardrobe Wardrobe = new();

    /// <summary>
    /// The picking ray through a pixel: the near-plane point and the unit direction.
    /// </summary>
    public (Vector3 Origin, Vector3 Direction)? Ray(Vector2 pixel)
    {
        if (!Matrix4x4.Invert(ViewProjection, out var inverse)) return null;
        Vector3 At(float z)
        {
            var p = Vector4.Transform(new Vector4(pixel.X / Width * 2 - 1, 1 - pixel.Y / Height * 2, z, 1), inverse);
            return new Vector3(p.X, p.Y, p.Z) / p.W;
        }
        var near = At(DepthConvention.NearZ);
        var far = At(DepthConvention.FarZ);
        return (near, Vector3.Normalize(far - near));
    }

    /// <summary>
    /// A pixel for a world point, or null behind the camera.
    /// </summary>
    public Vector2? Project(Vector3 p)
    {
        var clip = Vector4.Transform(new Vector4(p, 1), ViewProjection);
        if (clip.W <= 0.1f) return null;
        return new Vector2((clip.X / clip.W * 0.5f + 0.5f) * Width, (0.5f - clip.Y / clip.W * 0.5f) * Height);
    }

    /// <summary>
    /// Whether a building seen from outside, or a shown floor or wall of one in the interior view, stands on the ray before
    /// <paramref name="distance"/>: what lies inside, behind or below it is not pointed at. <paramref name="drawn"/>: the target is drawn wherever it
    /// stands (a character), so one in the open on a closed building's roof is not hidden (<see cref="WorldPicking.ClosedBuildingHit"/>).
    /// </summary>
    internal bool Hidden((Vector3 Origin, Vector3 Direction) ray, float distance, bool drawn = false) => Hidden(ray, distance, drawn, false);

    /// <summary>
    /// <see cref="Hidden((Vector3, Vector3), float, bool)"/>, where with <paramref name="ownInside"/> the target is the player's own, so a closed
    /// building that holds it does not hide it (<see cref="WorldPicking.ClosedBuildingHit"/>).
    /// </summary>
    bool Hidden((Vector3 Origin, Vector3 Direction) ray, float distance, bool drawn, bool ownInside) =>
        Picking.ClosedBuildingHit?.Invoke(ray.Origin, ray.Direction, distance, drawn, ownInside) is not null
            || Picking.ShownInteriorHit?.Invoke(ray.Origin, ray.Direction, distance) is not null;

    /// <summary>
    /// Whether a building or terrain blocks the ray to a character or object at <paramref name="distance"/>. Set <paramref name="limitToTarget"/>
    /// for a single sight line that need not collect hits beyond the target for other picks.
    /// </summary>
    internal bool Obscured((Vector3 Origin, Vector3 Direction) ray, float distance, bool drawn = false, bool limitToTarget = false) =>
        Hidden(ray, distance, drawn) || Picking.Blocked(ray, distance, limitToTarget);

    /// <summary>
    /// <see cref="Obscured"/> for the player's own site: a closed building it stands in does not hide it, as the original takes what stands inside a
    /// whole-shown interior of the player's (furniture in a house nobody is in, #3042).
    /// </summary>
    internal bool ObscuredOwn((Vector3 Origin, Vector3 Direction) ray, float distance) =>
        Hidden(ray, distance, false, true) || Picking.Blocked(ray, distance);

    /// <summary>
    /// The HUD's height at the bottom of the screen, pixels.
    /// </summary>
    public float HudBottom => 48;

    /// <summary>
    /// Whether a point is over the interface.
    /// </summary>
    internal bool OverHud(Vector2 p) => SleighPanel.Contains(this, p) || ContainsUi(p);

    /// <summary>
    /// The standard text's em pixels at the window's height: the Faithful mode's as the original sizes its font at that scale
    /// (<see cref="UiPainter.StandardTextPixels"/>, smaller than linear above 1080 lines), Meitou's the 1080-line size scaled.
    /// </summary>
    internal float StandardPixels => UiMode == UiMode.Faithful && UiPainter is { } painter
        ? painter.StandardTextPixels(Height)
        : StandardTextPixels * UiScale;

    /// <summary>
    /// The interface's scale: the window's height over the 1080 lines the layouts' pixel sizes and fonts are made for, times
    /// <see cref="InterfaceScale"/>, or <see cref="HudScale"/> while the classic HUD is arranged (<see cref="ArrangingHud"/>).
    /// </summary>
    internal float UiScale => ArrangingHud ? HudUiScale : Height / 1080f * InterfaceScale;

    /// <summary>
    /// The interface scale the classic interface's HUD takes: the setting's up to 100%. Its panels lie side by side over the whole width of the screen
    /// (Kenshi_MainPanel.layout), so they have no room to grow, and larger text would only be cut by them.
    /// </summary>
    internal float HudScale => UiMode == UiMode.Faithful ? MathF.Min(1, InterfaceScale) : InterfaceScale;

    /// <summary>
    /// <see cref="UiScale"/> at <see cref="HudScale"/>.
    /// </summary>
    internal float HudUiScale => Height / 1080f * HudScale;

    /// <summary>
    /// While set, <see cref="UiScale"/> and the measures of text are <see cref="HudScale"/>'s: whatever is arranged then lies in the classic
    /// interface's HUD panels and is painted at that scale (<see cref="UiControl.InterfaceScale"/>).
    /// </summary>
    bool ArrangingHud
    {
        get;
        set
        {
            field = value;
            if (UiPainter is not null) UiPainter.InterfaceScale = value ? HudScale : InterfaceScale;
        }
    }

    /// <summary>
    /// An inventory cell's dimensions from the loaded skin, scaled with the interface.
    /// </summary>
    internal Vector2 InventoryCellSize => InventoryGeometry.CellSize(UiResources, UiScale);

    /// <summary>
    /// An inventory cell's width in pixels.
    /// </summary>
    internal float InventoryCell => InventoryCellSize.X;

    /// <summary>
    /// An inventory cell's height in pixels.
    /// </summary>
    internal float InventoryCellHeight => InventoryCellSize.Y;

    #endregion

    #region Settings

    /// <summary>
    /// The value behind <see cref="FontSize"/>.
    /// </summary>
    float _fontSize = KenshiFontSize.DefaultSetting;

    /// <summary>
    /// The value behind <see cref="InterfaceScale"/>.
    /// </summary>
    float _interfaceScale = 1;

    /// <summary>
    /// The "Show damage floaters" option. Off hides the damage numbers only: the original's texts (a pick roll, a stealth knock-out, "Ate", a machine
    /// label) read no option (<b>Verified</b>: of the label creator's callers only the hit's <c>FUN_1406508d0</c> reads it). Meitou keeps a door's
    /// damage number with the option too.
    /// </summary>
    public FloaterMode Floaters { get; set; } = FloaterMode.Simple;

    /// <summary>
    /// The "Unavailable menu rows" option (<see cref="UserConfig.GreyUnavailableVerbs"/>): a context-menu row the selection cannot carry out now is
    /// greyed and takes only a Shift click (<see cref="Ui.ContextMenuWindow.Available"/>); off, every row is drawn and given as in the original.
    /// </summary>
    public bool GreyUnavailableVerbs { get; set; } = true;

    /// <summary>
    /// The "No animations" option (<see cref="UserConfig.NoAnimations"/>): the Meitou UI's transitions, eased values and pulses land at once
    /// (<see cref="Ui.Kit.KitMotion.Instant"/>, the settings window's <see cref="Settings.MenuMotion"/>, the title menu's hovers).
    /// </summary>
    public bool NoAnimations { get; set; }

    /// <summary>
    /// The lockpick pointer's chance label shows 0 below the minimum pick chance, as the Pick Lock row does (<see cref="UserConfig.FixLockpickLabel"/>);
    /// off, it shows the bare chance as in the original.
    /// </summary>
    public bool FixLockpickLabel { get; set; } = true;

    /// <summary>
    /// The health word shows the blood-loss "Dying" only while the character bleeds (<see cref="UserConfig.FixDyingLabel"/>); off, also once the
    /// bleeding has stopped and the blood recovers, as in the original (<see cref="Ui.HudPanels.HealthWord(CharacterSnapshot, bool)"/>).
    /// </summary>
    public bool FixDyingLabel { get; set; } = true;

    /// <summary>
    /// Formation drag (<see cref="UserConfig.FormationDrag"/>, docs/game/formations.md): a right drag on open ground lays the selection out along
    /// it (<see cref="Formations"/>), and the world keeps each squad's spacing while it follows (<see cref="Simulation.World.FormationDrag"/>).
    /// </summary>
    public bool FormationDrag
    {
        get;
        set
        {
            field = value;
            Session.FormationDrag = value;
            if (!value) Formations.Cancel();
        }
    }

    /// <summary>
    /// Advanced squad formations (<see cref="UserConfig.SquadFormations"/>): each squad's shape and leader-ahead choice on the Squads tab, used by
    /// the drag and the world (<see cref="Simulation.World.SquadFormations"/>).
    /// </summary>
    public bool SquadFormations
    {
        get;
        set
        {
            field = value;
            Session.SquadFormations = value;
        }
    }

    /// <summary>
    /// The formation drag (<see cref="FormationDrag"/>).
    /// </summary>
    internal Formations.FormationInput Formations => field ??= new(this);

    /// <summary>
    /// Caps how far an already-placed building or furniture piece can be moved in build mode to half its size
    /// (<see cref="UserConfig.LimitBuildMoveDistance"/>).
    /// </summary>
    public bool LimitBuildMoveDistance { get; set; } = true;

    /// <summary>
    /// Whether the game plays on a server (one it joined or hosts): the world is the server's, so the settings that set the world are the
    /// server's too (<see cref="Settings.HostRuledRows"/>).
    /// </summary>
    internal bool PlaysOnServer => HostMenu.Connection is not null;

    /// <summary>
    /// The world settings of the server the game plays on; null in a run without servers.
    /// </summary>
    internal Multiplayer.ServerWorldSettings? ServerSettings { get; set; }

    /// <summary>
    /// Whether the server this client plays on limits building moves whatever <see cref="LimitBuildMoveDistance"/> says
    /// (<see cref="Simulation.Session.WorldRules.LimitBuildingMoves"/>).
    /// </summary>
    internal bool ServerLimitsBuildMoves => Session.CurrentSnapshot.Rules.LimitBuildingMoves;

    /// <summary>
    /// Whether the build gizmo holds a building's move to half its size: the local setting or the server's rule.
    /// </summary>
    internal bool BuildMovesLimited => LimitBuildMoveDistance || ServerLimitsBuildMoves;

    /// <summary>
    /// A selected building's own window opens above the information panel extended, and follows its ^ button, instead of over its state lines
    /// (<see cref="UserConfig.FixBuildingWindowClear"/>); off, it sits above the collapsed panel as in the original.
    /// </summary>
    public bool FixBuildingWindowClear { get; set; } = true;

    /// <summary>
    /// Every floater (a harvest's "Failed", a pick's result, a price, a label...) shows only within a hit's 4000 units of the camera
    /// (<see cref="UserConfig.FixFloaterRange"/>); off, only a hit's is held to it, as in the original.
    /// </summary>
    public bool FixFloaterRange { get; set; } = true;

    /// <summary>
    /// Selecting another building replaces an order's storage or container window and the looter's inventory with the selected building's window
    /// (<see cref="UserConfig.FixReplaceTargetWindow"/>); off, the selected building's own window opens beside them as in the original.
    /// </summary>
    public bool FixReplaceTargetWindow { get; set; } = true;

    /// <summary>
    /// The button during play (<see cref="UserConfig.FeedbackButton"/>); off, it still shows on the title and with the game menu open.
    /// </summary>
    public bool FeedbackButtonInPlay { get; set; } = true;
    /// <summary>
    /// Whether the main menu checks tracked feedback issues on GitHub for new activity (<see cref="UserConfig.FeedbackCheckActivity"/>).
    /// </summary>
    public bool FeedbackCheckActivity { get; set; } = true;

    /// <summary>
    /// The original's <c>Show names</c> option (<c>FUN_1406e2fd0</c>): off, the name tag keeps only its icons.
    /// </summary>
    public bool ShowNames { get; set; } = true;

    /// <summary>
    /// The mods line at the bottom of an item tooltip and a building description (<see cref="UserConfig.ShowModInformation"/>).
    /// </summary>
    public bool ShowModInformation { get; set; } = true;

    /// <summary>
    /// Hovering an unequipped item shows the matching worn item; holding Shift also shows it while off
    /// (<see cref="UserConfig.ItemComparison"/>).
    /// </summary>
    public bool ItemComparison { get; set; }

    /// <summary>
    /// With <see cref="ItemComparison"/>, the hovered tooltip also shows the signed difference on shared number rows
    /// (<see cref="UserConfig.ItemComparisonDeltas"/>).
    /// </summary>
    public bool ItemComparisonDeltas { get; set; } = true;

    /// <summary>
    /// Draws the world road network overlay over the terrain in normal view (<see cref="UserConfig.ShowWorldRoads"/>).
    /// </summary>
    public bool ShowWorldRoads { get; set; }

    /// <summary>
    /// Draws player town limits as a white ground circle with a fading vertical wall in build mode and when hovering the town panel
    /// (<see cref="UserConfig.ShowTownLimits"/>).
    /// </summary>
    public bool ShowTownLimits { get; set; } = true;

    /// <summary>
    /// How far horizontally from the viewer's living characters another clan's overhead name tags show in multiplayer
    /// (<see cref="UserConfig.PlayerTagRange"/>; 0 hides them).
    /// </summary>
    public float PlayerTagRange { get; set; } = UserConfig.DefaultPlayerTagRange;

    /// <summary>
    /// Hide other clans' name tags behind terrain and buildings (<see cref="UserConfig.HideObscuredPlayerTags"/>).
    /// </summary>
    public bool HideObscuredPlayerTags { get; set; } = true;

    /// <summary>
    /// On-screen player character threshold above which overlapping multiplayer overhead name tags collapse to small faction dots
    /// (<see cref="UserConfig.PlayerTagDots"/>).
    /// </summary>
    public int PlayerTagDots { get; set; } = UserConfig.DefaultPlayerTagDots;

    /// <summary>
    /// The <c>font size2</c> option: points added to every GUI font's default height (applied to the painter once it exists).
    /// </summary>
    public float FontSize
    {
        get => _fontSize;
        set
        {
            _fontSize = value;
            if (UiPainter is not null) UiPainter.FontSizeSetting = value;
        }
    }

    /// <summary>
    /// The Interface scale setting: the UI's size over the window height's own (1 = 100%; applied to the painter once it exists).
    /// </summary>
    public float InterfaceScale
    {
        get => _interfaceScale;
        set
        {
            _interfaceScale = value;
            if (UiPainter is not null) UiPainter.InterfaceScale = value;
        }
    }

    /// <summary>
    /// The unit of the run speed in the information panel (Interface settings; the game shows mph).
    /// </summary>
    public SpeedUnit SpeedUnit { get; set; }

    /// <summary>
    /// The renderer of the movement marker and the stealth arrows (null: none).
    /// </summary>
    public MarkerRenderer? Markers { get; set; }

    /// <summary>
    /// The `Movement marker` option: off, no move order puts the marker down (the original tests it where it shows the marker, <c>FUN_1407f2660</c>,
    /// <c>FUN_140800250</c>).
    /// </summary>
    public bool MovementMarker { get; set; } = true;

    /// <summary>
    /// The `Rotation marker` option: off, the marker on the pivot never shows (tested in the camera update <c>FUN_1406b0f90</c>).
    /// </summary>
    public bool RotationMarker { get; set; } = true;

    /// <summary>
    /// The `Box select inspects` option (<see cref="UserConfig.BoxSelectInspects"/>, Meitou only): a box with none of the player's characters in it
    /// shows another faction's character in it in the HUD panels, as a click on it does.
    /// </summary>
    public bool BoxSelectInspects { get; set; } = true;

    /// <summary>
    /// The `Attack move` option (<see cref="UserConfig.AttackMove"/>, Meitou only): a right click on the ground with the Attack move key held is an
    /// attack move (<see cref="Simulation.MoveOrder.Attack"/>).
    /// </summary>
    public bool AttackMove { get; set; } = true;

    #endregion

    #region Messages

    /// <summary>
    /// Queues a message for the message panel ("Discovered {1}", "Saved", or an error text in red); each shows for 4 s in turn.
    /// <paramref name="logText"/>: a longer text for the message log (the overview's messages) when the panel's line is a summary of it.
    /// </summary>
    public void Notice(string text, bool error = false, string? logText = null) => MessageRoller.QueueNotice(text, error, logText);

    /// <summary>
    /// Shows a message on the message panel immediately, replacing whatever notice is currently fading or holding.
    /// </summary>
    internal void ReplaceNotice(string text, bool error = false, string? logText = null) => MessageRoller.ReplaceNotice(text, error, logText);

    /// <summary>
    /// A message box with only an Ok button; <paramref name="ok"/> runs after it closes. <paramref name="large"/>: a warning drawn bigger
    /// (<see cref="FrontendScreens.Confirmation.Large"/>).
    /// </summary>
    internal void MessageBox(string title, string text, Action? ok = null, bool large = false, string button = "Ok") =>
        PlainMessageBox(title, Loc.Tr(text), ok, large, button);

    /// <summary>
    /// <see cref="MessageBox"/> with <paramref name="text"/> shown as given, untranslated (a server's greeting).
    /// </summary>
    internal void PlainMessageBox(string title, string text, Action? ok = null, bool large = false, string button = "Ok")
    {
        Frontend.PendingConfirmation = new(TitleMenu.UpperTr(title), text, ok ?? (() => { }),
            TitleMenu.UpperTr(button)) { OkOnly = true, Large = large };
        FaithfulScreens.Open("message");
    }

    /// <summary>
    /// Closes the message box when it is still <paramref name="box"/>: one the game put up and no longer needs (another box stays).
    /// </summary>
    internal void CloseMessageBox(Title.FrontendScreens.Confirmation? box)
    {
        if (box is null || !ReferenceEquals(Frontend.PendingConfirmation, box)) return;

        Frontend.PendingConfirmation = null;
        ScrollBars.ForgetView("message");
        FaithfulScreens.Close("message");
        UpdateMenuPause();
    }

    /// <summary>
    /// The Faithful title screen is open.
    /// </summary>
    public bool TitleOpen => FaithfulScreens.IsOpen("title");

    /// <summary>
    /// Whether leaving the game in play ends a server this game started for its host, its game saved first (the Exit and Main menu confirmations).
    /// </summary>
    internal bool HostsServer => MultiplayerDialog.Joins?.HostsServer == true;

    /// <summary>
    /// Whether any of the player's characters would stay in the server's world if the player left now (<see cref="IServerJoin.CharactersStayOnLeave"/>);
    /// asked when a leave or exit dialog opens.
    /// </summary>
    internal bool CharactersStayOnLeave => MultiplayerDialog.Joins?.CharactersStayOnLeave == true;

    /// <summary>
    /// A confirmation box: <paramref name="action"/> on <paramref name="yes"/>, an optional middle button, and <paramref name="cancel"/>;
    /// <paramref name="large"/>: drawn bigger (<see cref="FrontendScreens.Confirmation.Large"/>); <paramref name="confirmUnlockAt"/>: optional
    /// <see cref="System.Diagnostics.Stopwatch"/> timestamp before which <paramref name="yes"/> stays disabled with a countdown.
    /// </summary>
    internal void Confirm(string title, string text, Action action, string yes = "YES",
        (string Caption, Action Act)? middle = null, string cancel = "CANCEL", bool large = false, long confirmUnlockAt = 0)
    {
        Frontend.PendingConfirmation = new(TitleMenu.UpperTr(title), Loc.Tr(text), action, TitleMenu.UpperTr(yes),
            middle is { } m ? (TitleMenu.UpperTr(m.Caption), m.Act) : null, TitleMenu.UpperTr(cancel))
        {
            Large = large,
            ConfirmUnlockAt = confirmUnlockAt,
        };
        FaithfulScreens.Open("message");
    }

    /// <summary>
    /// A message box with a text input (<see cref="Title.MessageTextInput"/>): <paramref name="confirm"/> runs with the typed text on
    /// <paramref name="ok"/>; an optional <paramref name="middle"/> button runs its own action; <paramref name="cancel"/> or Esc closes it without
    /// calling <paramref name="confirm"/>.
    /// </summary>
    internal void PromptText(string title, string hint, string placeholder, string initial, int maxLength, Action<string> confirm,
        string ok, string cancel, (string Caption, Action Act)? middle = null, Title.MessagePalette? palette = null, bool masked = false)
    {
        var input = new Title.MessageTextInput(hint, placeholder, initial, maxLength, palette, masked);
        Frontend.PendingConfirmation = new(title, "", () => confirm(input.Text), ok, middle, cancel) { TextInput = input };
        FaithfulScreens.Open("message");
        FaithfulScreens.SetText("message", Title.MessageTextInput.Box, initial);
        UpdateMenuPause();
    }

    /// <summary>
    /// Overload of <see cref="PromptText"/> whose middle button also receives the typed text.
    /// </summary>
    internal void PromptText(string title, string hint, string placeholder, string initial, int maxLength, Action<string> confirm,
        string ok, string cancel, (string Caption, Action<string> Act) middle, Title.MessagePalette? palette = null, bool masked = false)
    {
        var input = new Title.MessageTextInput(hint, placeholder, initial, maxLength, palette, masked);
        Frontend.PendingConfirmation = new(title, "", () => confirm(input.Text), ok, (middle.Caption, () => middle.Act(input.Text)), cancel)
        {
            TextInput = input,
        };
        FaithfulScreens.Open("message");
        FaithfulScreens.SetText("message", Title.MessageTextInput.Box, initial);
        UpdateMenuPause();
    }

    /// <summary>
    /// A single scrollable message box listing clickable links (<see cref="Title.MessageLinkList"/>); clicking a link opens it in the browser
    /// without closing the box, and <paramref name="ok"/> closes it.
    /// </summary>
    internal void ShowLinks(string title, string intro, IReadOnlyList<Title.MessageLink> links, string ok = "OK") =>
        PlainMessageLinks(title, Loc.Tr(intro), links, ok);

    /// <summary>
    /// <see cref="ShowLinks"/> with <paramref name="intro"/> shown as given, untranslated (a server's greeting with links).
    /// </summary>
    internal void PlainMessageLinks(string title, string intro, IReadOnlyList<Title.MessageLink> links, string ok = "OK")
    {
        Frontend.PendingConfirmation = new(TitleMenu.UpperTr(title), "", () => { }, TitleMenu.UpperTr(ok))
        {
            OkOnly = true,
            Links = new Title.MessageLinkList(intro, links),
        };
        FaithfulScreens.Open("message");
        UpdateMenuPause();
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Finds a game file by name (set by the host); null before.
    /// </summary>
    internal Func<string, string?>? UiResolve;
    /// <summary>
    /// Kenshi_UI.png, decoded on first use (<see cref="UiAtlas"/>).
    /// </summary>
    RgbaImage? _uiAtlas;

    /// <summary>
    /// Last resolved path tried by <see cref="UiAtlas"/>, so an unreadable atlas is not decoded again each frame.
    /// </summary>
    string? _uiAtlasPath;

    /// <summary>
    /// The stats panel's labels (MARTIAL ARTS, STRENGTH, ...): the ink of the painted-text template, grey in the base game and a UI mod's colour
    /// when it recolours that template (docs/game/ui-screens.md).
    /// </summary>
    internal string StatLabelColour => MyGuiColours.TemplateInk(UiResources, "Kenshi_TextboxPaintedText");

    /// <summary>
    /// The game's Kenshi_UI.png, decoded once and shared by the title menu, tooltips and settings; null when missing or unreadable.
    /// </summary>
    internal RgbaImage? UiAtlas()
    {
        if (_uiAtlas is not null || UiResolve?.Invoke(MeitouAtlas.FileName) is not { } path) return _uiAtlas;
        if (string.Equals(_uiAtlasPath, path, StringComparison.Ordinal)) return null;

        _uiAtlasPath = path;

        try
        {
            return _uiAtlas = TextureLoader.LoadFile(path, allMips: false).Levels[0];
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or OutOfMemoryException)
        {
            Console.Error.WriteLine($"ui        Kenshi_UI.png did not load ({e.Message})");
            return null;
        }
    }

    /// <summary>
    /// Gives the interface a texture drawn at run time (the portrait atlas) under <paramref name="name"/>.
    /// </summary>
    public void SetUiTexture(string name, GpuTexture texture, SampledTexture sampled)
    {
        UiTextures?.SetTexture(name, texture, sampled);
        if (name == PortraitBar.PortraitTexture) HudComposer?.SetPortraitAtlas(texture, sampled);
    }

    /// <summary>
    /// Unregisters an externally owned UI texture so UI passes stop sampling it before its owner disposes it.
    /// </summary>
    public void ClearUiTexture(string name) => UiTextures?.ClearTexture(name);

    /// <summary>
    /// The HUD and the drag box, over the finished picture.
    /// </summary>
    public void Draw(DebugOverlay o, int width, int height, DebugOverlay.OverlayPass? pass = null)
    {
        PollFrame(width, height);
        DamageFloaters.DrawFloaters(o);

        // The box.
        if (Dragging && _dragFrom is { } from)
        {
            var edge = new Vector4(0.6f, 1f, 0.6f, 1);
            o.Rect(MathF.Min(from.X, Mouse.X), MathF.Min(from.Y, Mouse.Y), MathF.Max(from.X, Mouse.X), MathF.Max(from.Y, Mouse.Y),
                new Vector4(0.4f, 1f, 0.5f, 0.12f));
            o.Line(from.X, from.Y, Mouse.X, from.Y, 1, edge);
            o.Line(Mouse.X, from.Y, Mouse.X, Mouse.Y, 1, edge);
            o.Line(Mouse.X, Mouse.Y, from.X, Mouse.Y, 1, edge);
            o.Line(from.X, Mouse.Y, from.X, from.Y, 1, edge);
        }

        if (LevelEditorPanel.LevelEditor) LevelEditorPanel.Draw(o, Mouse);
        DrawGameUi(o, width, height, pass);
        _sleighPanel.Draw(this, o);
        Wardrobe.DrawFaithful(this, o);
        o.Flush(width, height, null, pass);
    }

    /// <summary>
    /// The interface's frame before anything is drawn: its size, then what it follows each frame (sounds, the stat hover, the biome banner, the
    /// notices, the translation service's failures, the chat, prospecting, the tutorials and the stealth arrows). A <c>--no-gpu</c> run calls it
    /// alone, then arranges the controls.
    /// </summary>
    public void PollFrame(int width, int height)
    {
        InterfaceSounds.PollUiSounds();
        StatsWindow.PollStatHover();
        Width = width;
        Height = height;
        BiomeBanner.PollBiome();
        PvpZoneBanner.Poll();
        TownShops.Poll();
        HubWindow.Poll();
        TitlesWindow.Poll();
        foreach (string failure in MachineTranslationSetup.TakeFailureNotices()) Notice(failure, error: true);
        MessageRoller.PollNotice();
        Chat.Poll();
        Frontend.Poll();
        Tickets.Poll();
        Warning.Poll();
        RulesPrompt.Poll();
        Motd.Poll();
        RestartOffer.Poll();
        CharacterEditor.PollStarter();
        Prospecting.PollProspect();
        TutorialWindow.PollTutorials();
        StealthView.UpdateStealthArrows();
        Host.Replica.ModParityPrompt.Poll(this);
        Host.FeedbackActivity.Poll(this);
    }

    /// <summary>
    /// A MyGUI "r g b" colour as a <c>#rrggbb</c> tag.
    /// </summary>
    internal static string Tag(string rgb)
    {
        var c = MyGuiColours.Parse(rgb, Vector4.One);
        return $"#{(int)MathF.Round(c.X * 255):x2}{(int)MathF.Round(c.Y * 255):x2}{(int)MathF.Round(c.Z * 255):x2}";
    }

    // The palette of data/gui/colours/kenshi_colours.xml (Verified): Main, Secondary (the text default), Title, Bad, Good, Alert; a mod's file
    // replaces it (MyGuiColours.LoadPalette).
    /// <summary>
    /// The palette's Main.
    /// </summary>
    internal static string MainColour => MyGuiColours.Named("Main", "afa68b");
    /// <summary>
    /// The palette's Title.
    /// </summary>
    internal static string TitleColour => MyGuiColours.Named("Title", "492620");
    /// <summary>
    /// The palette's Bad.
    /// </summary>
    internal static string BadColour => MyGuiColours.Named("Bad", "59231a");
    /// <summary>
    /// The palette's Good.
    /// </summary>
    internal static string GoodColour => MyGuiColours.Named("Good", "a8b774");
    /// <summary>
    /// The palette's Greyed.
    /// </summary>
    internal static string GreyColour => MyGuiColours.Named("Greyed", "444444");
    /// <summary>
    /// The palette's BadBright: the editor's race stats below 1 (<c>FUN_1405ee0c0</c>, <c>#bf4834</c>).
    /// </summary>
    internal static string BadBrightColour => MyGuiColours.Named("BadBright", "bf4834");
    /// <summary>
    /// The palette's Alert.
    /// </summary>
    internal static string AlertColour => MyGuiColours.Named("Alert", "000000");

    /// <summary>
    /// A line of a text panel: label and value, each with its colour (null: the text default). With <paramref name="Action"/> the value is a
    /// <c>Kenshi_Button2</c> button (the DataPanel's button lines): over the right <paramref name="ButtonWidth"/> of the row (the original's width
    /// argument), or across the whole row when there is no label. <paramref name="TooltipRows"/> is a key / value tooltip (the original's
    /// <c>lektor&lt;StringPair&gt;</c> lists, each text with an optional leading colour tag) in place of <paramref name="Tooltip"/>.
    /// </summary>
    internal readonly record struct HudLine(string Label, string Value, string? LabelColour = null, string? ValueColour = null,
        string? Tooltip = null, string? Action = null, float ButtonWidth = 0.5f, IReadOnlyList<(string Key, string Value)>? TooltipRows = null)
    {
        /// <summary>
        /// Strike through the value alone, leaving its label readable.
        /// </summary>
        public bool StrikeValue { get; init; }

        /// <summary>
        /// With a value, the line is a progress line (<see cref="ProgressLine"/>) filled by it: the value centred over the bar, no label.
        /// </summary>
        public float? Fill { get; init; }

        /// <summary>
        /// Fraction of an offer's lifetime left for the Meitou UI's countdown strip.
        /// </summary>
        public float OfferRemaining { get; init; }

        /// <summary>
        /// The argument a button line's action gets (null: none).
        /// </summary>
        public string? Argument { get; init; }

        /// <summary>
        /// With a value, the button line is a switch: a <c>Kenshi_TickButton2</c> (the DatapanelGUI adder <c>FUN_1406ff190</c>) captioned
        /// <see cref="Value"/>, its light lit and caption bright while true (MyGUI's selected state).
        /// </summary>
        public bool? Switched { get; init; }

        /// <summary>
        /// The item the line names: its full item tooltip, the one its inventory cell shows, in place of <see cref="Tooltip"/>
        /// (<see cref="AddLines"/>).
        /// </summary>
        public InventoryItemView? Item { get; init; }

        /// <summary>
        /// Optional dropdown choices for Meitou UI (<see cref="Ui.Hud.BuildingInspector"/>): when set, renders a dropdown with a little arrow
        /// instead of a plain toggle button; selecting index <c>i</c> runs <see cref="Action"/> with argument <c>i</c>. Faithful UI continues to
        /// draw a cycling button.
        /// </summary>
        public string[]? DropdownOptions { get; init; }

        /// <summary>
        /// Currently selected index in <see cref="DropdownOptions"/> (-1 when not a dropdown).
        /// </summary>
        public int DropdownSelected { get; init; } = -1;

        /// <summary>
        /// The line's tooltip user strings (the HUD's Fixed tooltip), null for none; a text tooltip wins over rows.
        /// </summary>
        public Dictionary<string, string>? TipProperties => Tooltip is { Length: > 0 } tip ? UiTooltips.TextProperties(Loc.Tr(tip), "fixed")
            : TooltipRows is { Count: > 0 } rows ? UiTooltips.RowProperties(rows, "fixed") : null;
    }

    /// <summary>
    /// A medical panel row: its name, the green, yellow and red layers' fractions, the number, the arrows, the robot layer and the row's tooltip (the
    /// <c>LifeBarNTooltip</c> widget).
    /// </summary>
    internal readonly record struct MedicalRow(string Name, float Green, float Yellow, float Red, string Value, string Arrows,
        bool Robot, string? Tooltip = null)
    {
        /// <summary>
        /// The splint layer's fraction (the green plus the splint, at most 1); shown only where it is beyond the green.
        /// </summary>
        public float White { get; init; }
        /// <summary>
        /// The Crushed layer at full width: a stump or a crushed limb (the row setter <c>FUN_140721a70</c>'s limb states 1 and 3).
        /// </summary>
        public bool Crushed { get; init; }
        /// <summary>
        /// The Hunger row: its yellow layer is the hunger below the penalty line, not a bandage (the Meitou inspector's Colour bars draw it amber).
        /// </summary>
        public bool Hunger { get; init; }
        /// <summary>
        /// A body part's row: the stun behind its red layer shows as the stunned skin, across the whole bar when the stun reaches the part's maximum
        /// (the red at or below 0), as the original's full-width <c>LifeBarNGrey</c> under the red.
        /// </summary>
        public bool BodyPart { get; init; }
        /// <summary>
        /// A key / value tooltip in place of <see cref="Tooltip"/> (the Hunger row's).
        /// </summary>
        public IReadOnlyList<(string Key, string Value)>? TooltipRows { get; init; }
        /// <summary>
        /// A mod's bar: its index in the bars the panel last showed (<see cref="Building.BuildingModButtons.Bar"/>), for its click and its - and +
        /// buttons; null for the game's own rows.
        /// </summary>
        public int? ModBar { get; init; }
    }

    /// <summary>
    /// The tooltip user strings of a line naming <paramref name="item"/>: its full item tooltip, kept under <paramref name="key"/>.
    /// </summary>
    Dictionary<string, string> ItemTipProperties(string key, InventoryItemView item)
    {
        TooltipRuntime.ItemTips[key] = Ui.TooltipRuntime.ItemTip.Of(item);
        return new() { [Ui.TooltipRuntime.ItemTipKey] = key };
    }

    /// <summary>
    /// Adds a text panel's lines over the arranged widget <paramref name="panel"/>: one row per line from <paramref name="top"/> down, the label
    /// from 3 % of the width, the value right-aligned to 96 %; the value takes <paramref name="valueFont"/> at <paramref name="valuePixels"/> when
    /// given. With <paramref name="view"/> (a scrolled panel's, <see cref="Ui.StatsTextScroll"/>) the rows lie across it and are cut to it. With
    /// <paramref name="rows"/> the lines are the DatapanelGUI's: each row's top is its (<see cref="Ui.DatapanelRows.Top"/>) below
    /// <paramref name="top"/>, and on a panel-wide canvas (<see cref="Ui.DatapanelRows.PanelWideCanvas"/>) the parts stand across as its.
    /// </summary>
    internal void AddLines(List<UiControl> controls, string panel, IReadOnlyList<HudLine> lines, float rowHeight, float? fontPixels = null,
        string font = "Kenshi_StandardFont_Medium", string? valueFont = null, float? valuePixels = null, float top = 0, UiRect? view = null,
        Ui.DatapanelRows? rows = null)
    {
        if (FindControl(controls, panel) is not { } host) return;

        var area = view ?? host.Bounds;
        var clip = view is { } cut ? host.Clip?.Intersect(cut) ?? cut : host.Clip;
        var labelProperties = Face(font, fontPixels);
        var valueProperties = valueFont is null ? labelProperties : Face(valueFont, valuePixels);
        var tops = rows is { } panelRows ? LineTops(panelRows, lines) : null;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var tipProperties = line.Item is { } item ? ItemTipProperties($"{panel}-item-{i}", item) : line.TipProperties;
            // A DatapanelGUI's lines stand on whole pixels, down and across (FUN_1406f9ab0).
            float rowTop = tops?[i] ?? i * rowHeight;
            var row = new UiRect(area.X, area.Y + top + rowTop, area.Width, rowHeight);
            bool across = rows is { PanelWideCanvas: true };
            var text = TextBox(row, across, rows is not null);
            if (line.Fill is { } fill)
            {
                AddProgressLine(controls, $"{panel}-progress-{i}", across ? ProgressBox(row) : text, line, fill, valueProperties, clip);
                continue;
            }

            var button = line.Action is null ? text : LineButtonBox(row, text, line, across, rows);
            if (line.Action is { } action)
            {
                AddLineButton(controls, $"{panel}-button-{i}", button, line, action, valueProperties, tipProperties, clip);
                if (line.Label.Length == 0) continue;
            }

            var (labelBox, valueBox) = LineColumns(text, line, labelProperties["FontName"], valueProperties["FontName"]);

            // A label beside a button keeps to its left: added after the button, a full-row label with a tooltip would take its clicks.
            var labelArea = line.Action is not null ? text with { Width = Math.Max(0, button.X - text.X) } : labelBox;
            AddLineText(controls, $"{panel}-label-{i}", labelArea, line.Label, line.LabelColour, "Left Top", labelProperties, tipProperties, clip);
            AddLineText(controls, $"{panel}-value-{i}", valueBox, line.Action is null ? line.Value : "", line.ValueColour, "Right Top",
                valueProperties, tipProperties, clip, line.StrikeValue);
        }

        static Dictionary<string, string> Face(string name, float? pixels)
        {
            var properties = new Dictionary<string, string>(2) { ["FontName"] = name };
            if (pixels is { } p)
                properties["FontPixels"] = Math.Max(8, (int)MathF.Round(p)).ToString(CultureInfo.InvariantCulture);
            return properties;
        }
    }

    /// <summary>
    /// Each of <paramref name="lines"/>' tops in a DatapanelGUI's <paramref name="rows"/>, then the list's end
    /// (<see cref="Ui.DatapanelRows.Tops"/>; a line with an action is a button line).
    /// </summary>
    internal static float[] LineTops(Ui.DatapanelRows rows, IReadOnlyList<HudLine> lines) =>
        rows.Tops(lines.Count, i => lines[i].Action is not null);

    /// <summary>
    /// The first control named <paramref name="name"/>, or null.
    /// </summary>
    static UiControl? FindControl(List<UiControl> controls, string name)
    {
        foreach (var c in controls)
        {
            if (c.Name == name) return c;
        }

        return null;
    }

    /// <summary>
    /// A text line's label and value box in the panel-wide <paramref name="row"/>: the original's (<see cref="Ui.DatapanelRows.Text"/>) when
    /// <paramref name="across"/>, else Meitou's from 3 % of the width, 93 % wide (its left on a whole pixel in a DatapanelGUI's rows).
    /// </summary>
    static UiRect TextBox(UiRect row, bool across, bool datapanel)
    {
        if (across)
        {
            var (left, width) = Ui.DatapanelRows.Text(row.Width);
            return row with { X = row.X + left, Width = width };
        }

        float start = datapanel ? MathF.Truncate(row.Width * 0.03f) : row.Width * 0.03f;
        return row with { X = row.X + start, Width = row.Width * 0.93f };
    }

    /// <summary>
    /// A progress line's box in the panel-wide <paramref name="row"/> of a panel-wide canvas (<see cref="Ui.DatapanelRows.Progress"/>).
    /// </summary>
    static UiRect ProgressBox(UiRect row)
    {
        var (left, width) = Ui.DatapanelRows.Progress(row.Width);
        return row with { X = row.X + left, Width = width };
    }

    /// <summary>
    /// Where a button line's button stands in the panel-wide <paramref name="row"/>: across, as the original's button lines when
    /// <paramref name="across"/> (<see cref="Ui.DatapanelRows.Button"/>, the widest without a label), else across the line's
    /// <paramref name="text"/> box without a label and over its right <see cref="HudLine.ButtonWidth"/> with one; down, from the row's top
    /// <see cref="Ui.DatapanelRows.ButtonHeight"/> high in a DatapanelGUI's <paramref name="rows"/>, else inset a pixel in the row.
    /// </summary>
    static UiRect LineButtonBox(UiRect row, UiRect text, HudLine line, bool across, Ui.DatapanelRows? rows)
    {
        var box = rows is { } panelRows ? row with { Height = panelRows.ButtonHeight } : row with { Y = row.Y + 1, Height = row.Height - 2 };
        float share = line.Label.Length == 0 ? 1 : line.ButtonWidth;
        if (across)
        {
            var (left, width) = Ui.DatapanelRows.Button(row.Width, share);
            return box with { X = row.X + left, Width = width };
        }

        float wide = Math.Clamp(share, 0.1f, 1);
        return box with { X = text.X + text.Width * (1 - wide), Width = text.Width * wide };
    }

    /// <summary>
    /// A button line's button over <paramref name="button"/> (<see cref="LineButtonBox"/>): it holds the value; the row's label (if any) stays
    /// text on its left.
    /// </summary>
    void AddLineButton(List<UiControl> controls, string name, UiRect button, HudLine line, string action, Dictionary<string, string> face,
        Dictionary<string, string>? tipProperties, UiRect? clip)
    {
        if (line.Switched is { } on)
        {
            AddLineSwitch(controls, name, button, line, action, on, face, tipProperties, clip);
            return;
        }

        // Let Kenshi_Button1Skin supply its own light/hover text colours unless the line explicitly asks for one.
        var buttonProperties = LineProperties(face, "Center", line.ValueColour, tipProperties);

        // Kenshi_Button2 is a template (kenshi_templates.xml) whose root widget has the Kenshi_Button1Skin skin.
        controls.Add(new(name, "Button", button, Loc.Tr(line.Value), action, "Kenshi_Button1Skin", true, buttonProperties, Vector4.Zero,
            Argument: line.Argument ?? "", Clip: clip));
    }

    /// <summary>
    /// A switch line's button (<see cref="HudLine.Switched"/>): Kenshi_TickButton2 is a template whose root widget has the Kenshi_TickButton1Skin
    /// skin; its light and caption colour are the skin's own (normal: dark, caption #66615b; normal_checked: lit, caption #b0ad98).
    /// </summary>
    void AddLineSwitch(List<UiControl> controls, string name, UiRect button, HudLine line, string action, bool on,
        Dictionary<string, string> face, Dictionary<string, string>? tipProperties, UiRect? clip)
    {
        var properties = LineProperties(face, "Center", null, tipProperties);
        properties["Checked"] = on ? "true" : "false";
        properties["StateSelected"] = on ? "true" : "false";
        controls.Add(new(name, "Button", button, Loc.Tr(line.Value), action, "Kenshi_TickButton1Skin", true, properties, Vector4.Zero,
            Argument: line.Argument ?? "", Clip: clip));
    }

    /// <summary>
    /// One text column of a line (nothing for empty or whitespace-only text, so a placeholder label like <see cref="Ui.ClanSection.BoxLabel"/>
    /// never puts a pickable tooltip box over an underlying edit box); a line with a tooltip is a mouse target (the HUD's own tooltip, anchored on
    /// its panel).
    /// </summary>
    void AddLineText(List<UiControl> controls, string name, UiRect box, string text, string? colour, string align, Dictionary<string, string> face,
        Dictionary<string, string>? tipProperties, UiRect? clip, bool strike = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        var ink = colour ?? MyGuiColours.TemplateInk(UiResources, "Kenshi_TextboxStandardText");
        var textProperties = LineProperties(face, align, ink, tipProperties);
        if (strike) textProperties["StrikeThrough"] = "true";

        controls.Add(new(name, "TextBox", box, Loc.Tr(text), "", "Kenshi_TextboxStandardText", true, textProperties, Vector4.Zero,
            Pickable: tipProperties is not null, Clip: clip));
    }

    /// <summary>
    /// A line part's properties: <paramref name="face"/>, its alignment and colour (null: the skin's), then the line's tooltip, in one map sized for
    /// them all.
    /// </summary>
    static Dictionary<string, string> LineProperties(Dictionary<string, string> face, string align, string? colour,
        Dictionary<string, string>? tipProperties)
    {
        var properties = new Dictionary<string, string>(face.Count + 4 + (tipProperties?.Count ?? 0));
        foreach (var (key, value) in face) properties[key] = value;
        properties["TextAlign"] = align;
        if (colour is not null) properties["TextColour"] = colour;
        if (tipProperties is not null) foreach (var (key, value) in tipProperties) properties[key] = value;

        return properties;
    }

    /// <summary>
    /// A text line's label and value boxes in <paramref name="row"/> (<see cref="TextColumns"/>); a line without a label gives both the row.
    /// </summary>
    (UiRect Label, UiRect Value) LineColumns(UiRect row, HudLine line, string labelFont, string valueFont)
    {
        if (line.Label.Length == 0) return (row, row);
        if (line.Action is not null) return (row, ValueColumn(row));

        return TextColumns(row, row.X, line.Label, line.Value, labelFont, valueFont);
    }

    /// <summary>
    /// The label and value boxes of <paramref name="label"/>, starting at <paramref name="labelStart"/> (after an icon), and
    /// <paramref name="value"/> in <paramref name="row"/>. The value sits right of the label's column (35 % of the row), so a long one (a French
    /// weather notice) is cut short instead of running over the label. When the label is wider than that column, as "Total Weight:" in the
    /// inventory's narrow data panel at a small interface scale (#1038), the value starts after the label as measured; when both do not fit, the
    /// value stays whole and the label is cut. Both texts are measured at <paramref name="textScale"/> (a control's <c>TextScale</c>; null: the
    /// HUD's) and no smaller than <paramref name="minimumPixels"/> (null: the frame's minimum text size).
    /// </summary>
    internal (UiRect Label, UiRect Value) TextColumns(UiRect row, float labelStart, string label, string value, string labelFont, string valueFont,
        float? textScale = null, float? minimumPixels = null)
    {
        var labelBox = row with { X = labelStart, Width = row.X + row.Width - labelStart };
        var column = ValueColumn(row);
        if (value.Length == 0 || !CanMeasureUiText) return (labelBox, column);

        float minimum = minimumPixels ?? (TitleOpen ? 0 : StandardPixels);
        float labelEnd = labelStart + MeasureUiText(labelFont, Loc.Tr(label), 0, minimum, textScale)!.Value.Width;
        float valueWidth = MeasureUiText(valueFont, Loc.Tr(value), 0, minimum, textScale)!.Value.Width;
        float gap = 4 * UiScale;
        float right = row.X + row.Width;
        float start = Math.Max(column.X, labelEnd + gap);
        start = Math.Max(row.X, Math.Min(start, right - valueWidth));
        if (start == column.X) return (labelBox, column);

        var cut = labelBox with { Width = Math.Max(0, start - gap - labelStart) };
        return (labelEnd + gap + valueWidth > right ? cut : labelBox, row with { X = start, Width = right - start });
    }

    /// <summary>
    /// A line's value column: from 35 % of <paramref name="row"/> to its end.
    /// </summary>
    static UiRect ValueColumn(UiRect row) => row with { X = row.X + row.Width * 0.35f, Width = row.Width * 0.65f };

    /// <summary>
    /// A progress line over <paramref name="row"/>: the bar filled by <paramref name="fill"/>, then the line's value centred over it.
    /// </summary>
    void AddProgressLine(List<UiControl> controls, string name, UiRect row, HudLine line, float fill, Dictionary<string, string> face, UiRect? clip)
    {
        ProgressLine.Add(controls, UiResources, Width, Height, row, fill, name + "-", clip);

        var textProperties = new Dictionary<string, string>(face) { ["TextAlign"] = "HCenter Top",
            ["TextColour"] = line.ValueColour ?? MyGuiColours.TemplateInk(UiResources, "Kenshi_TextboxStandardText") };
        controls.Add(new(name + "-value", "TextBox", row, Loc.Tr(line.Value), "", "Kenshi_TextboxStandardText", true, textProperties, Vector4.Zero,
            Pickable: false, Clip: clip));
    }

    #endregion

    #region Pointer and orders

    /// <summary>
    /// How far from the camera a box select still takes characters.
    /// </summary>
    public const float BoxSelectRange = 7500;
    /// <summary>
    /// A person's height (the renderer's sphere takes 20) for the box select's aim point and the pick capsule of a character the renderer does not
    /// draw.
    /// </summary>
    public const float CharacterHeight = 18;
    /// <summary>
    /// Pixels the pointer moves with the left button down before it is a box select.
    /// </summary>
    internal const float DragThreshold = 5;
    /// <summary>
    /// Where the left button went down in the world; null when it is not down there.
    /// </summary>
    Vector2? _dragFrom;
    /// <summary>
    /// The pointer's position, pixels.
    /// </summary>
    internal Vector2 Mouse;
    /// <summary>
    /// The left button's drag is a box select (past <see cref="DragThreshold"/>).
    /// </summary>
    internal bool Dragging;
    // The held right button's move order: where it goes now and the tick it was given.
    /// <summary>
    /// Whether the right button is held after a move order, which then follows the pointer (<see cref="Steer"/>).
    /// </summary>
    internal bool Steering;
    /// <summary>
    /// Where the held move order goes now.
    /// </summary>
    Vector3 _steerTarget;
    /// <summary>
    /// The tick the held move order was last given.
    /// </summary>
    long _steerTick;
    /// <summary>
    /// The squad member whose portrait the right button went down on; its release focuses it.
    /// </summary>
    CharacterId? _memberPress;
    // The last number key and when it was pressed: the same key again within DoubleTapSeconds centres on the character (docs/game/ui-input.md, events
    // 100..120).
    /// <summary>
    /// The last number key.
    /// </summary>
    internal InputAction? LastHotkey;
    /// <summary>
    /// When <see cref="LastHotkey"/> was pressed (a <see cref="System.Diagnostics.Stopwatch"/> timestamp).
    /// </summary>
    internal long LastHotkeyAt;
    /// <summary>
    /// The hotkey events this frame; the first one of a frame is the press.
    /// </summary>
    internal int HotkeyEventsThisFrame;
    /// <summary>
    /// The double tap's window, seconds.
    /// </summary>
    internal const double DoubleTapSeconds = 0.5;
    /// <summary>
    /// Ctrl and the Highlight key (Alt by default) as the host last saw them: they turn the pointer over a downed character into the carry and loot
    /// pointers, and Highlight lets an order steal or pick a lock.
    /// </summary>
    public bool CtrlHeld, AltHeld;
    /// <summary>
    /// Whether the Highlight key's view shows: held, or switched on with Highlight toggles (<see cref="UserConfig.HighlightToggles"/>).
    /// </summary>
    public HighlightLatch Highlight { get; } = new();
    /// <summary>
    /// Counts the input the interface took (keys, clicks, text, the wheel): any of it can change what the base shows.
    /// </summary>
    internal int UiInput;

    /// <summary>
    /// Shift as the host last saw it: the slow modifier of the ghost's up and down move.
    /// </summary>
    public bool SlowModifier { get; set; }

    /// <summary>
    /// Physical Ctrl/Shift/Alt modifiers held on the host keyboard, updated synchronously on key-down/up for chord matching.
    /// </summary>
    public Host.Input.KeyModifiers HeldModifiers { get; set; }

    /// <summary>
    /// The character the strategy camera follows (a double tap of its number key, F, or a double click on its squad button); panning the camera lets
    /// go.
    /// </summary>
    public CharacterId? Follow { get; set; }

    /// <summary>
    /// The host's camera flight to a double-clicked squad member (Advanced settings "Character flights"); false: centre on it at once.
    /// </summary>
    public Func<CharacterId, bool>? FlyTo { get; set; }

    /// <summary>
    /// The host's camera flight to a world position (e.g. a house listed on the Market tab); false: place the camera there at once.
    /// </summary>
    public Func<Vector3, bool>? FlyToPosition { get; set; }

    /// <summary>
    /// A third press (a single one while the flight to that member is under way): the host ends the flight on it at once.
    /// </summary>
    public Action<CharacterId>? SkipFlight { get; set; }

    /// <summary>
    /// Sends a command to the world (and plays its sound).
    /// </summary>
    internal void Say(SimCommand command)
    {
        InterfaceSounds.SoundForCommand(command);
        Session.Enqueue(command);
    }

    /// <summary>
    /// Selects characters (<paramref name="additive"/>: added to the selection) through a <see cref="SelectCommand"/>; selecting a character ends
    /// the building's selection.
    /// </summary>
    /// <param name="toggle">A single character with shift: one already selected leaves the selection (<see cref="SelectCommand.Toggle"/>).</param>
    public void Select(IReadOnlyList<CharacterId> ids, bool additive, bool toggle = false)
    {
        if (ids.Count > 0) BuildingSelection.SetBuilding(null);   // selecting a character ends the building's selection
        Say(new SelectCommand(ids, additive, toggle && additive) { Tick = Session.CommandTick });
    }

    /// <summary>
    /// Orders the selected characters to walk to <paramref name="target"/>; <paramref name="queued"/> adds it after their orders, and
    /// <paramref name="attack"/> makes it an attack move (<see cref="MoveOrder.Attack"/>). With the debug "Move instantly" on, the selected characters
    /// are teleported there instead (a player-issued move only: jobs and fights keep walking).
    /// </summary>
    public void Move(Vector3 target, bool queued, bool attack = false)
    {
        if (InstantMove)
        {
            Say(new DebugTeleport([], target) { Tick = Session.CommandTick });
            return;
        }

        Say(new MoveOrder([], target) { Tick = Session.CommandTick, Queued = queued, Attack = attack });
    }

    /// <summary>
    /// Whether a right click on the ground now is an attack move: the Attack move option is on and its key is held.
    /// </summary>
    internal bool AttackMoveHeld => AttackMove && Session.Bindings.IsHeld(InputAction.AttackMove, Session.Input);

    /// <summary>
    /// A right press on a HUD button that takes one (Meitou's): a storage's Put or Take priority button in the building panel goes down a level,
    /// and the orders panel's JOBS toggle turns every job off (<see cref="OrdersPanel.RightClick"/>).
    /// </summary>
    bool HudButtonRightDown(Vector2 p) =>
        UiVisible && MyGuiPresentation.HitTest(ArrangeUi(), p.X, p.Y) is { } c
            && (BuildingSelection.PriorityRightClick(c.Action) || OrdersPanel.RightClick(c.Action));

    /// <summary>
    /// Whether a <paramref name="button"/> press at <paramref name="p"/> passes the Meitou HUD by. Any press while a context menu is open: its rows,
    /// drawn over the HUD, act on the release and a press beside it does nothing (<see cref="LeftDown"/>). On a squad portrait
    /// (<see cref="PortraitBar.PortraitMemberAt"/>), a right press, which is the portrait's hold for the context menu (<see cref="PortraitRightDown"/>)
    /// as on the classic bar, and any press while an item is held, which gives the item to that member; the dock would select or focus it at once.
    /// </summary>
    bool PressPassesHud(MouseButton button, Vector2 p)
    {
        if (NativeFrontendDialogActive || HudComposer?.EditOverlay.Active == true) return false;
        if (ContextMenuWindow.OpenMenu is not null) return true;
        if (button == MouseButton.Left && UiVisible && InventoryWindows.Held is null && TutorialOverlayAt(ArrangeUi(), p) is not null) return true;

        return (button == MouseButton.Right || InventoryWindows.Held is not null) && PortraitBar.PortraitMemberAt(p) is not null;
    }

    /// <summary>
    /// Whether a press at <paramref name="p"/> is the interface's, not the world's: over one of its controls, or anywhere while a screen, a dialog
    /// or the character editor has the pointer or an item is on it.
    /// </summary>
    internal bool InterfaceTakesPress(Vector2 p) =>
        UiVisible && (TitleOpen || ModalOpen || CharacterEditor.EditorOpen || UiHoldsPointer || InventoryWindows.Held is not null) || OverHud(p);

    /// <summary>
    /// Returns true when the click belonged to the HUD or the interface (the camera input should not see it).
    /// </summary>
    public bool MouseDown(MouseButton button, Vector2 p, bool shift, bool ctrl = false, bool alt = false) =>
        MouseDownCore(button, p, shift, ctrl, alt, deferWorldRight: false);

    /// <summary>
    /// Runs the HUD and interface stages of a right-button press when Command and Orbit share a button. Returns true when consumed (never
    /// orbits), or false when the press landed cleanly in the 3D world and should wait for drag vs click vs hold.
    /// </summary>
    internal bool TryConsumeSharedRightDown(Vector2 p, bool shift, bool ctrl, bool alt) =>
        MouseDownCore(MouseButton.Right, p, shift, ctrl, alt, deferWorldRight: true);

    /// <summary>
    /// Opens the hold-to-open context menu for the world target at <paramref name="p"/> when a button shared by Command and Orbit has been held
    /// still past <see cref="ContextMenuWindow.ContextHoldSeconds"/>. Returns true when a menu actually opened.
    /// </summary>
    internal bool TryOpenSharedContextMenu(Vector2 p, bool ctrl, bool alt)
    {
        if (alt || ctrl || SleighPanel.Contains(this, p)) return false;

        var kind = Picking.PickAt(p).Kind;
        if (kind == WorldPicking.Picked.Character)
        {
            if (!ContextMenuWindow.ContextPress(p, quick: null)) return false;

            ContextMenuWindow.UpdateContextMenu(now: true);
            return ContextMenuWindow.OpenMenu is not null;
        }
        if (kind == WorldPicking.Picked.Bed && Furniture.BedPress(p))
        {
            Furniture.UpdateBed(now: true);
            return ContextMenuWindow.OpenMenu is not null;
        }
        if (kind == WorldPicking.Picked.Seat && Furniture.SeatPress(p))
        {
            Furniture.UpdateSeat(now: true);
            return ContextMenuWindow.OpenMenu is not null;
        }
        if (kind == WorldPicking.Picked.Dummy && Furniture.DummyPress(p))
        {
            Furniture.UpdateDummy(now: true);
            return ContextMenuWindow.OpenMenu is not null;
        }
        if (kind == WorldPicking.Picked.TownTurret && Furniture.TownTurretPress(p))
        {
            ContextMenuWindow.UpdateContextMenu(now: true);
            return ContextMenuWindow.OpenMenu is not null;
        }
        if (kind == WorldPicking.Picked.TownMachine && TownMachines.Press(p))
        {
            ContextMenuWindow.UpdateContextMenu(now: true);
            return ContextMenuWindow.OpenMenu is not null;
        }
        if (kind == WorldPicking.Picked.Rock && Furniture.RockPress(p))
        {
            Furniture.UpdateRock(now: true);
            return ContextMenuWindow.OpenMenu is not null;
        }
        if (kind is WorldPicking.Picked.Site or WorldPicking.Picked.None && Build.SitePress(p))
        {
            Build.UpdateSite(now: true);
            return ContextMenuWindow.OpenMenu is not null;
        }
        if (kind is WorldPicking.Picked.None or WorldPicking.Picked.Site or WorldPicking.Picked.Rock
            && _uiHost.HasTargetMenuVerbs && Ray(p) is { } ray && Picking.MoveHit(ray.Origin, ray.Direction) is { } hit
            && GroundMenuPress(p, hit, static () => { }))
        {
            ContextMenuWindow.UpdateContextMenu(now: true);
            return ContextMenuWindow.OpenMenu is not null;
        }

        return false;
    }

    /// <summary>
    /// Executes a deferred world right-click command after a shared Command+Orbit button is released without dragging past
    /// <see cref="DragThreshold"/>.
    /// </summary>
    internal void ExecuteSharedRightClick(Vector2 p, bool shift, bool ctrl, bool alt)
    {
        WorldRightDown(p, shift, ctrl, alt);
        ContextMenuWindow.ContextRelease();
        Build.SiteRelease();
        Furniture.RockRelease();
        Furniture.BedRelease();
        Furniture.DummyRelease();
        Furniture.SeatRelease();
        Steering = false;
    }

    /// <summary>
    /// Shared body of <see cref="MouseDown"/> and <see cref="TryConsumeSharedRightDown"/>.
    /// </summary>
    bool MouseDownCore(MouseButton button, Vector2 p, bool shift, bool ctrl, bool alt, bool deferWorldRight)
    {
        Mouse = p;
        UiInput++;
        (InventoryWindows.PressShift, InventoryWindows.PressCtrl, InventoryWindows.PressAlt) = (shift, ctrl, alt);
        if (button == MouseButton.Left) _hudPress = null;
        if (button == MouseButton.Left && Formations.CancelPress()) return true;   // a formation drag's cancel: the selection stays
        if (button == MouseButton.Left && FeedbackPanel.ShortcutDown(p)) return true;
        bool overPopup = OverPopupOverlay(p);
        if (!overPopup && Wardrobe.Press(this, p, button == MouseButton.Left)) return true;
        if (!overPopup && SleighPanel.Contains(this, p))
        {
            if (button == MouseButton.Left) _sleighPanel.Press(this, p);

            return true;
        }

        // The other buttons reach the key bindings as keys do (docs/game/ui-input.md, Mouse buttons); the players key, wherever the pointer is,
        // also closes its window.
        bool bindable = button is not (MouseButton.Left or MouseButton.Right);
        if (bindable && UiVisible && PlayersKey(button)) return true;

        if (NativeMeitouHud)
        {
            if (HudComposerTakesPointer(p, overPopup) && !PressPassesHud(button, p))
            {
                if (HudComposer!.MouseDown(button, p, shift, ctrl)) return true;
            }
            else
            {
                HudComposer!.CommitEdit();
            }
        }
        if (CharacterEditor.EditorPointerDown(button, p)) return true;
        if (button != MouseButton.Left && ModButtonDown(button, p)) return true;
        if (Session.Bindings.Get(InputAction.RotateItem).Contains(Binding.Of(button)) && InventoryWindows.RotateAt(p)) return true;
        if (button == MouseButton.Right && InventoryWindows.CancelInventoryDrag()) return true;
        if (button == MouseButton.Right && ItemsWindow.CancelDrag()) return true;
        if (button == MouseButton.Right && !OverHud(p) && Build.WallCancel()) return true;
        if (button == MouseButton.Right && LevelEditorPanel.Records.GoTo(p)) return true;
        if (button == MouseButton.Right && !OverHud(p) && (LevelEditorPanel.WorldRightPress(p) || LevelEditorPanel.Records.Drop() || LevelEditorPanel.LevelClearAt(p))) return true;
        if (button == MouseButton.Right && !OverHud(p) && Build.BuildDiscard()) return true;
        if (button == MouseButton.Right && !OverHud(p) && Build.BuildPickUp(p)) return true;
        if (button == MouseButton.Left) return LeftDown(p, alt, ctrl, shift);
        bool overNotice = button == MouseButton.Right && OverNotice(p);
        if (!overPopup && !overNotice && button == MouseButton.Right && WorldMap.InventoryRightClick(p, shift)) return true;
        if (button == MouseButton.Right && ContextMenuWindow.CloseContextMenu()) return true;
        if (overPopup || overNotice) return true;
        if (button == MouseButton.Right && WorldMap.MapRightDown(p)) return true;

        // A right press on a squad portrait (the classic bar's or the Meitou HUD dock's) held 0.25 s opens the member's context menu; a quicker
        // release over it selects the member and focuses the camera on it, as the double click (FUN_140413d80, FUN_140415630,
        // docs/game/ui-input.md "Squad bar portraits").
        if (button == MouseButton.Right && PortraitBar.PortraitMemberAt(p) is { } member) return PortraitRightDown(p, member, shift);
        if (button == MouseButton.Right && HudButtonRightDown(p)) return true;
        if (UiVisible && Session.Bindings.Get(InputAction.PanMap).Contains(Binding.Of(button)) && WorldMap.MapPointerDown(p, button)) return true;
        if (button == MouseButton.Right && !OverHud(p))
            return !deferWorldRight && WorldRightDown(p, shift, ctrl, alt);
        if (bindable && !UiEditing && !ModalOpen && !TitleOpen && !CharacterEditor.EditorOpen)
        {
            var held = InputBindings.Modifiers(ctrl, shift, alt);
            if (UiVisible && Chat.Open(button)) return true;
            if (UiVisible && WindowHotkey(button, held)) return true;
            if (GameHotkeys.Trigger(button, shift, held)) return true;
        }
        if (button is MouseButton.Button4 or MouseButton.Button5) return false;
        return OverHud(p);
    }

    /// <summary>
    /// A left press past the HUD's own handlers: the interface, the debug world click, the level editor, a ground item's label, the build mode, else
    /// the start of a selection drag; always taken.
    /// </summary>
    bool LeftDown(Vector2 p, bool alt, bool ctrl, bool shift)
    {
        // An open menu takes no press: its rows act on the release, a press beside it does nothing (FUN_1407a7f10).
        if (ContextMenuWindow.OpenMenu is not null) return true;
        if (UiMouseDown(p)) return true;
        if (OverHud(p)) return true;

        // Debug "Explode on click": the host takes the press on the ground (the point under the cursor, if any) instead of the selection.
        if (Picking.WorldClick is { } worldClick && !WorldMap.MapTabShown
                && worldClick(Ray(p) is { } wr ? Picking.MoveHit(wr.Origin, wr.Direction) : null))
            return true;

        if (LevelEditorPanel.LevelEditor && LevelEditorPanel.WorldPress(p, ctrl, shift)) return true;

        // A ground item's name label takes the left press; its release over it is the item's pick-up
        // (FUN_1401638f0).
        if (GroundItemPicks.LabelAt(p) is { } label)
        {
            GroundItemPicks.LabelPress = label;
            return true;
        }
        if (Build.BuildClick()) return true;

        // Alt + Left-click drag in the 3D world opens the radial tactical ping menu in multiplayer.
        if (alt && TacticalPings.Available && !TitleOpen && !CharacterEditor.EditorOpen && !Build.Active && !WorldMap.MapTabShown
            && Ray(p) is { } pingRay && Picking.MoveHit(pingRay.Origin, pingRay.Direction) is { } pingHit)
        {
            TacticalPings.BeginDrag(p, pingHit);
            return true;
        }

        _dragFrom = p;
        Dragging = false;
        return true;
    }

    /// <summary>
    /// A right press on squad portrait <paramref name="member"/>: the context press on it, else the press a quick release selects; always
    /// taken.
    /// </summary>
    bool PortraitRightDown(Vector2 p, CharacterId member, bool shift)
    {
        ContextMenuWindow.ContextMenu? PortraitMenu(Vector2 at) =>
            Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == member) is { } shown
                ? ContextMenuWindow.CharacterMenu(shown, at)
                : null;

        if (ContextMenuWindow.ContextPressOn(p, PortraitMenu, () => FocusMember(member, shift), ContextMenuWindow.PortraitHoldSeconds))
            return true;

        _memberPress = member;
        return true;
    }

    /// <summary>
    /// A right press on the world: the Ctrl orders on a downed character, else the click on what is under the cursor; always taken.
    /// </summary>
    bool WorldRightDown(Vector2 p, bool shift, bool ctrl, bool alt)
    {
        if (!alt && !ctrl && SleighPanel.Menu(this, p)) return true;

        // Ctrl + right click on a downed or dead character picks it up, or puts it down when a selected character carries it. A plain right click
        // on one of your own downed characters that needs no first aid picks it up too (the original's quick right click). A name label Highlight
        // shows is drawn over everything: a click on it is the item's, never the body lying beside it.
        var downed = ctrl && GroundItemPicks.HighlightLabelAt(p) is null ? Picking.PickDowned(p) : null;
        if (downed is { } body && OrderTakers().Where(c => c.Carrying == body).Select(c => c.Id).ToArray() is { Length: > 0 } carriers)
            Say(new Simulation.Carrying.PutDownOrder(carriers) { Tick = Session.CommandTick });
        else if (downed is { } lift && SelectedIds() is { Count: > 0 })
        {
            if (Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == lift) is { } liftTarget
                && ContextMenuWindow.NeedsPickUpOffer(liftTarget))
            {
                CarryOffers.Offer(lift);
            }
            else
            {
                Say(new Simulation.Carrying.PickUpOrder([], lift) { Tick = Session.CommandTick });
            }
        }
        else
            PickedRightDown(p, shift, alt);
        return true;
    }

    /// <summary>
    /// A right press on the nearest target along the ray (PickAt): its own click, else a move to the ground under the cursor.
    /// </summary>
    void PickedRightDown(Vector2 p, bool shift, bool alt)
    {
        // On a character: the quick order (trade with a trader, attack anyone else, treat a hurt ally, pick up a downed one of yours, loot anyone
        // else's) is given when the button comes up before the context menu's hold time; held longer, the menu opens instead (ContextMenuWindow).
        var kind = Picking.PickAt(p).Kind;
        if (kind == WorldPicking.Picked.Character)
        {
            // A click that gives the character nothing goes on to its cage when it is one of the player's caged by another faction (FUN_1407fc6e0).
            var quick = QuickOrder(p) is { } order ? order.Do : CageClick(p, alt);
            if (!ContextMenuWindow.ContextPress(p, quick)) quick?.Invoke();
            return;
        }
        if (kind == WorldPicking.Picked.GroundItem && GroundItemPicks.GroundItemClick(p)) return;
        if (kind == WorldPicking.Picked.Container && Furniture.ContainerClick(p, alt)) return;
        if (kind == WorldPicking.Picked.Door && Furniture.DoorClick(p, alt)) return;
        if (kind == WorldPicking.Picked.Bed && Furniture.BedPress(p)) return;
        if (kind == WorldPicking.Picked.Seat && Furniture.SeatPress(p)) return;
        if (kind == WorldPicking.Picked.Cage && Furniture.CageClick(p)) return;
        if (kind == WorldPicking.Picked.Dummy && Furniture.DummyPress(p)) return;
        if (kind == WorldPicking.Picked.TownTurret && Furniture.TownTurretPress(p)) return;
        if (kind == WorldPicking.Picked.TownMachine && TownMachines.Press(p)) return;
        if (kind == WorldPicking.Picked.ModObject && ModPicks.Press(p)) return;
        if (kind is WorldPicking.Picked.None && ModPicks.GroundPress(p, shift)) return;
        bool attack = AttackMoveHeld;
        if (kind is WorldPicking.Picked.None && Formations.Press(p, shift, attack)) return;
        if (kind == WorldPicking.Picked.Rock && Furniture.RockPress(p)) return;
        if (kind is WorldPicking.Picked.Site or WorldPicking.Picked.None && Build.SitePress(p)) return;
        if (Ray(p) is { } ray && Picking.MoveHit(ray.Origin, ray.Direction) is { } hit)
        {
            // An attack move is given once: steering would give plain moves after it.
            void MoveThere()
            {
                Move(hit, shift, attack);
                MoveMarker.PlaceMarker(hit, attack);
                (Steering, _steerTarget, _steerTick) = (!shift && !attack, hit, Session.CommandTick);
            }

            if (!GroundMenuPress(p, hit, MoveThere)) MoveThere();
        }
    }

    /// <summary>
    /// A right press on the ground the code mods give rows for (<see cref="ModTargetVerbs"/>, <see cref="UiMenuTargetKind.WorldPoint"/>): held, a
    /// menu of their rows opens; released quickly, <paramref name="move"/> runs as without them. False (nothing started) without such rows.
    /// </summary>
    bool GroundMenuPress(Vector2 p, Vector3 hit, Action move)
    {
        if (!_uiHost.HasTargetMenuVerbs) return false;

        var target = new UiMenuTarget(UiMenuTargetKind.WorldPoint, "", hit);
        return ContextMenuWindow.ContextPressOn(p, at => ContextMenuWindow.Menu("", at, [.. ModTargetVerbs(target)]), move);
    }

    /// <summary>
    /// The order a quick right click on a character gives and the mouse pointer that shows it (PointerView), or null when there is none: the click
    /// does nothing then (the original treats any character hit as handled, so it does not move either). The target is the nearest character under
    /// the cursor, as the original's pick takes it; with nothing selected the pointer is still given (<c>Do</c> is null). See
    /// <see cref="QuickOrderFor"/>.
    /// </summary>
    internal (string Pointer, CharacterId Target, Action? Do)? QuickOrder(Vector2 p)
    {
        if (Picking.PickWhereAt(p, _ => true) is not { } hit
                || Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == hit.Id) is not { } target)
            return null;
        return QuickOrderFor(target, SelectedIds());
    }

    /// <summary>
    /// The quick click's cage order on the character under the cursor with a selection (<see cref="Simulation.Locks.CageClickOrder"/>: Alt picks a
    /// locked cage or escapes an unlocked one, else the hint) for a caged character of the player's; the simulation tests whose cage it is. Null with
    /// nobody selected or on any other character.
    /// </summary>
    Action? CageClick(Vector2 p, bool alt)
    {
        if (SelectedIds().Count == 0 || Picking.PickWhereAt(p, _ => true) is not { } hit) return null;
        if (Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == hit.Id) is not { IsPlayer: true, Prison: not null }) return null;

        var occupant = hit.Id;
        return () => Say(new Simulation.Locks.CageClickOrder([], occupant, alt) { Tick = Session.CommandTick, Clicked = true });
    }

    /// <summary>
    /// The sneaking quick click on a standing character that is not imprisoned: loot (26) on a slave (state 1), else stealth KO (228). Engine:
    /// the slave's loot only when its inventory opens (<see cref="CharacterSnapshot.CanOpenInventory"/>, a slave asleep in a bed), else the
    /// stealth KO; the original gives the loot only on a slave the lead is not an enemy of, a test Meitou does not model, and loot is refused on a
    /// standing slave, so the click did nothing (docs/game/ui-input.md "Quick right click on a character").
    /// </summary>
    static (string Pointer, CharacterId Target, Action? Do) SneakOrder(CharacterSnapshot c, Action? loot, Action? knockOut) =>
        c.Slave is { State: 1 } && c.CanOpenInventory ? ("scavenge", c.Id, loot) : ("knockout", c.Id, knockOut);

    /// <summary>
    /// The talk pointer:<c>s_talk</c> while the character holds a line for the player (Dialogue <c>playerInterruptionDialog</c> +0xc8,
    /// <c>FUN_1407fb410</c>), else <c>talk</c>.
    /// </summary>
    string TalkPointer(CharacterSnapshot c) => c.WantsToTalk ? "s_talk" : "talk";

    /// <summary>
    /// The quick right click on <paramref name="c"/> (<c>FUN_1407fb410</c>, docs/game/ui-input.md "Quick right click"). The lead is the selected
    /// character nearest to it (with nothing selected the nearest of the player's characters, which gives the pointer only). Own characters: dead,
    /// loot; needing first aid (organic need above 0.01) 25, else robot repair 60 (all the selection); a standing shopkeeper of the player's faction
    /// (an independent member, <see cref="CharacterSnapshot.IsTrader"/>, Meitou only), trade; down and not carried, pick up (the nearest);
    /// carried by the lead, put down; carried by another, nothing. Others carried by a non-player: nothing. Hostile ones
    /// (<see cref="PointerView.Hostile(CharacterSnapshot)"/>): down, loot; standing and the lead sneaking, stealth KO (or loot of a slave); fighting
    /// or without a talk, attack (with a gunner on a turret, Shoot At); a prisoner, loot. Neutral ones: down, loot (<c>search</c> pointer for a
    /// bandit, slave or not-real faction, else <c>scavenge</c>); standing and the lead sneaking, pick the shackles of a prisoner, loot a slave, else
    /// stealth KO; else talk when it has something to say (a trader with no Trade line trades), otherwise nothing (<c>green</c> pointer when allied
    /// to the lead). With only animals selected only the hostile rows apply (<see cref="HostileQuickOrder"/>).
    /// </summary>
    internal (string Pointer, CharacterId Target, Action? Do)? QuickOrderFor(CharacterSnapshot c, IReadOnlyList<CharacterId> selection,
        bool sneak = true)
    {
        var characters = Session.CurrentSnapshot.Characters;
        if (NearestTo(c, characters, o => selection.Count > 0 ? selection.Contains(o.Id) : IsViewers(o)) is not { } lead) return null;

        // One character's order goes to the nearest selected that stands and is no animal, a carried one's carrier in its place (FUN_1407fae70).
        // With only animals selected (the original's +0x268: no human among the selection) the click gives only the attack on a standing hostile.
        var doer = NearestTo(c, OrderTakers(selection), o => !o.Down && !o.Animal)?.Id ?? default;
        long tick = Session.CommandTick;
        bool give = selection.Count > 0 && characters.Any(o => selection.Contains(o.Id) && !o.Animal);
        bool animalsOnly = selection.Count > 0 && !give;
        Action? Do(Action a) => give ? a : null;
        Action? One(Action a) => doer.IsNone ? null : Do(a);
        bool carried = !c.CarriedBy.IsNone;
        if (carried && !characters.Any(o => o.Id == c.CarriedBy && IsViewers(o))) return null;
        bool dead = c.Body is { Dead: true }, down = c.Down;
        var id = c.Id;

        // Every loot row with Shift goes to the order dispatcher (FUN_1407fb410 / FUN_1407fae70 pass 26 to FUN_1407fa650, Verified), which makes it
        // the Foraging animals job on a character.
        var loot = Do(() => SquadWindows.OrderOrJob(Data.Gameplay.Ai.TaskType.LootTarget, id,
            () => Say(new Simulation.Carrying.OpenLootOrder([], id) { Tick = tick })));
        if (selection.Count > 0 && !IsViewers(lead) && c.Faction != lead.Faction)
        {
            if (down) return animalsOnly ? null : ("search", id, loot);
            return ("attk", id, AttackClick(c, selection, lead, tick));
        }

        if (!IsViewers(c) && PointerPanel.Hostile(c)) return HostileQuickOrder(c, selection, lead, doer, loot, animalsOnly, sneak);
        if (!IsViewers(c) && !down && Ui.CarryOfferBanner.ActiveSparFighter(Session.CurrentSnapshot, selection, id) is { } sparFighter)
            return ("attk", id, AttackClick(c, [sparFighter], lead, tick));
        if (animalsOnly) return null;
        if (IsViewers(c))
        {
            if (dead) return ("search", id, loot);
            if (c.Body is { NeedsAid: true })
            {
                bool robot = c.Body is { NeedsRobotAid: true };
                return ("med", id,
                    Do(() => SquadWindows.OrderOrJob(robot ? Data.Gameplay.Ai.TaskType.FirstAidRobot : Data.Gameplay.Ai.TaskType.FirstAidOrder, id,
                    () => Say(new Simulation.FirstAid.TreatOrder(selection, id) { Tick = tick, Robot = robot }))));
            }
            // A standing member of an independent squad keeping a shop a code mod gave it trades, as a trader with no line to say (Meitou only).
            if (!down && c.IsTrader && Independent(id))
                return ("talk", id, One(() => Say(new Simulation.Trading.OpenTrade(doer, id) { Tick = tick })));
            if (!down) return null;
            if (!carried) return lead.Id == id ? null : ("lift", id, One(() => Say(new Simulation.Carrying.PickUpOrder([], id) { Tick = tick })));
            return lead.Carrying == id ? ("lift", id, One(() => Say(new Simulation.Carrying.PutDownOrder([doer]) { Tick = tick }))) : null;
        }
        bool sneaking = sneak && c.CanStealthKo;
        if (down) return (c.NoLootGuilt ? "search" : "scavenge", id, loot);
        if (sneaking)
        {
            if (c.Prison is not null)
                return ("lockpick", id, One(() =>
                {
                    Say(new Simulation.Locks.PickLockOrder([doer], id) { Tick = tick });
                    Say(new Simulation.Locks.ShackleOrder([doer], id, Simulation.Locks.ShackleWork.Pick) { Tick = tick });
                }));
            return SneakOrder(c, loot, One(() => Say(new Simulation.Carrying.StealthKoOrder([doer], id) { Tick = tick })));
        }

        // Order 12 (Task_PlayerTalkto) walks over and starts the conversation, a trader's included: its trade window is a reply of that conversation
        // (DA_TRADE).
        if (c.CanTalk) return (TalkPointer(c), id, One(() => Say(new Simulation.Dialogue.TalkOrder(doer, id) { Tick = tick })));
        // engine: a trader with no Trade line. One with Trade lines but nothing to say to the lead gives no order, as in the original (#3277).
        if (c.TradesWithoutTalk) return ("talk", id, One(() => Say(new Simulation.Trading.OpenTrade(doer, id) { Tick = tick })));
        return c.RegardsLeadFriendly ? ("green", id, null) : null;   // slot 126: the target regards the lead as friendly
    }

    /// <summary>
    /// The quick right click's rows for a hostile <paramref name="c"/> (<c>FUN_1407fb410</c>): down, loot; standing and the lead sneaking, stealth KO
    /// (or loot of a slave, <see cref="SneakOrder"/>); a prisoner, loot; fighting or without a talk, attack; else talk. With only animals selected
    /// (<paramref name="animalsOnly"/>) a downed or imprisoned one gives nothing and a standing one is attacked even when it would talk.
    /// </summary>
    (string Pointer, CharacterId Target, Action? Do)? HostileQuickOrder(CharacterSnapshot c, IReadOnlyList<CharacterId> selection,
        CharacterSnapshot lead, CharacterId doer, Action? loot, bool animalsOnly, bool sneak)
    {
        var id = c.Id;
        long tick = Session.CommandTick;
        Action? One(Action a) => doer.IsNone ? null : a;

        if (c.Down) return animalsOnly ? null : ("search", id, loot);
        if (sneak && c.CanStealthKo) return SneakOrder(c, loot, One(() => Say(new Simulation.Carrying.StealthKoOrder([doer], id) { Tick = tick })));
        if (c.Prison is not null) return animalsOnly ? null : ("search", id, loot);
        if (animalsOnly || c.InCombat || !(c.IsDiplomat || c.Slave is { State: 1 }) || !c.CanTalk)
            return ("attk", id, selection.Count == 0 ? null : AttackClick(c, selection, lead, tick));

        return (TalkPointer(c), id, One(() => Say(new Simulation.Dialogue.TalkOrder(doer, id) { Tick = tick })));
    }

    /// <summary>
    /// The quick click's attack on <paramref name="c"/> by every selected character: appended to each queue, Shift or not (<c>FUN_1407fb410</c>
    /// passes 1 to <c>FUN_1407f9e20</c>); Shoot At (235) when the lead is on a turret.
    /// </summary>
    Action AttackClick(CharacterSnapshot c, IReadOnlyList<CharacterId> selection, CharacterSnapshot lead, long tick)
    {
        var id = c.Id;

        // Fighting back at someone attacking the squad is defence, not an assault on its faction.
        bool defence = c.FightsPlayer;
        return () =>
        {
            if (lead.Turret is not null) Say(new Simulation.Combat.ShootAtOrder(selection, id) { Tick = tick, Queued = true });
            else SquadWindows.OrderOrJob(Data.Gameplay.Ai.TaskType.MeleeAttack, id,
                () => Say(new Simulation.Combat.AttackOrder(selection, id) { Tick = tick, Picked = true, Defensive = defence }));
        };
    }

    /// <summary>
    /// The one of <paramref name="characters"/> passing <paramref name="take"/> nearest <paramref name="target"/>; null when none does.
    /// </summary>
    static CharacterSnapshot? NearestTo(CharacterSnapshot target, IEnumerable<CharacterSnapshot> characters, Func<CharacterSnapshot, bool> take) =>
        characters.Where(take).MinBy(o => Vector3.DistanceSquared(o.Position, target.Position));

    /// <summary>
    /// A pointer move: to the first that takes it (the character editor, a scroll thumb, the map, the screens), else a drag past the threshold starts
    /// the box select.
    /// </summary>
    public void MouseMove(Vector2 p)
    {
        Mouse = p;
        if (_sleighPanel.Slide(this, p, false)) return;
        if (TacticalPings.Dragging)
        {
            TacticalPings.Move(p);
            if (NativeMeitouHud) HudComposer!.MouseMove(p);
            return;
        }
        if (NativeMeitouHud) HudComposer!.MouseMove(p);
        if (!NativeMeitouHud && ChatPanel.PointerMove(p)) return;
        if (LevelEditorPanel.WorldMove(p, SlowModifier || (HeldModifiers & Host.Input.KeyModifiers.Shift) != 0)) return;
        Production.QueuePointerMove(p);
        if (CharacterEditor.EditorPointerMove(p)) return;
        if (ScrollBars.ScrollThumbMove(p)) return;
        if (UiVisible && _uiHost.PointerMove(p)) return;
        if (WorldMap.MapPointerMove(p)) return;
        if (UiVisible && FaithfulScreens.PointerMove(p)) return;
        if (_dragFrom is { } from && !Dragging && Vector2.Distance(from, p) >= DragThreshold) Dragging = true;
    }

    /// <summary>
    /// A button release: to the context menu, a ground item's label, the squad windows, the map, a portrait's press (focuses the member) and a held
    /// move order, else the left button's box select or click ends.
    /// </summary>
    public void MouseUp(MouseButton button, Vector2 p, bool shift)
    {
        Mouse = p;
        UiInput++;
        if (button == MouseButton.Left && _sleighPanel.Slide(this, p, true)) return;
        if (button == MouseButton.Left && TacticalPings.Dragging)
        {
            TacticalPings.Release(p);
            if (NativeMeitouHud) HudComposer!.MouseUp(button, p, shift);
            return;
        }
        if (NativeMeitouHud) HudComposer!.MouseUp(button, p, shift);
        if (button == MouseButton.Left && !NativeMeitouHud && ChatPanel.PointerUp(p)) return;
        if (button == MouseButton.Left) FeedbackPanel.ShortcutUp(p);
        CharacterEditor.EditorPointerUp(button);
        bool contextRelease = ContextMenuWindow.ContextMenuRelease(button, p);
        if (button == MouseButton.Left) Production.QueuePointerUp(p, contextRelease);

        // A left release the context menu took still ends a job row's drag (its copy would follow the pointer on).
        if (button == MouseButton.Left && contextRelease) OrdersPanel.JobDrag = null;
        if (contextRelease) return;
        if (button == MouseButton.Left && GroundItemPicks.LabelPress is { } labelled)
        {
            GroundItemPicks.LabelPress = null;
            if (GroundItemPicks.LabelAt(p) == labelled) GroundItemPicks.LabelPickUp(labelled);
            return;
        }
        if (button == MouseButton.Left && LevelEditorPanel.WorldRelease(p)) return;
        if (button == MouseButton.Left && Build.BuildRelease()) return;
        if (button == MouseButton.Left)
        {
            WorldMap.MapPickUp(p, shift);
            ItemsWindow.PointerUp(p);
            InventoryWindows.InventoryPointerUp(p);
            OrdersPanel.JobDragEnd(p);
            _uiHost.PointerUp(p);
            ClickHudControl(p);
            SquadWindows.SquadPointerUp(p, shift);
            CharactersWindow.PointerUp();
            RelationsEditor.PointerUp();
            FaithfulScreens.PointerUp(p);
            UpdateMenuPause();
            WorldMap.MapDrag = null;
        }
        if (button == MouseButton.Middle) WorldMap.MapDrag = null;
        if (UiVisible && Session.Bindings.Get(InputAction.PanMap).Contains(Binding.Of(button))) WorldMap.MapDrag = null;
        if (button == MouseButton.Right && _memberPress is { } pressed)
        {
            _memberPress = null;
            if (PortraitBar.PortraitMemberAt(p) == pressed) FocusMember(pressed, shift);
            return;
        }
        if (button == MouseButton.Right && WorldMap.MapRightUp(p)) return;
        if (button == MouseButton.Right)
        {
            ContextMenuWindow.ContextRelease();
            Build.SiteRelease();
            Furniture.RockRelease();
            Furniture.BedRelease();
            Furniture.DummyRelease();
            Furniture.SeatRelease();
        }
        if (button == MouseButton.Right && Steering)
        {
            Steer(final: true);
            Steering = false;
        }
        if (button != MouseButton.Left || _dragFrom is not { } from) return;
        _dragFrom = null;
        if (Dragging)
        {
            Dragging = false;
            BoxRelease(from, p, shift);
        }
        else
        {
            // An item nearer than any character ends the click: nothing is selected and nothing cleared.
            if (Picking.ClickedItem(p) is not null) return;

            // A click on another faction's character shows it in the information and medical panels and keeps the squad's selection
            // (docs/game/ui-screens.md section 4). Shift keeps the selection, a click on your own or on the ground clears the inspection.
            // Without Shift the nearest character under the cursor takes the click, the player's or another's, as the original's one ray does
            // (docs/game/ui-input.md "Character picking"): a body carried on a squad member's shoulder is in front of its carrier.
            var nearest = Picking.PickWhere(p, _ => true);
            CharacterId? nearestOwn = nearest is { } first && Own(first) ? first : null;
            var hit = shift ? Picking.Pick(p) : nearestOwn;
            if (hit is { } own && DeadOwn(own))
            {
                Inspect(own);
                return;
            }

            var other = hit is null && !shift ? nearest : null;

            // A building under the cursor (and no character) is selected and the characters keep their selection (docs/game/ui-input.md "Building
            // picking and selection").
            // A code mod's object under the cursor is selected as a building is (docs/modding.md "World objects").
            if (hit is null && nearest is null && ModPicks.SelectAt(p) is { } modObject)
            {
                BuildingSelection.SetBuilding(modObject);
                Inspect(CharacterId.None);
                return;
            }

            if (hit is null && nearest is null && BuildingSelection.PickBuilding(p) is { } building)
            {
                BuildingSelection.SetBuilding(building);
                Inspect(CharacterId.None);
                return;
            }
            if (hit is null && other is null && BuildingSelection.DeselectBuildings)
                BuildingSelection.SetBuilding(null);
            if (other is { } stranger)
            {
                InspectStranger(stranger, shift);
                return;
            }

            Select(hit is { } id ? new[] { id } : [], shift, toggle: true);
            if (!shift || hit is not null) Inspect(CharacterId.None);
        }
    }

    /// <summary>
    /// The end of a box select: the player's characters in the box are selected (Shift: added). A box with none of them but with another faction's
    /// character shows the one nearest its centre in the HUD panels, as a click on it does, when Box select inspects is on.
    /// </summary>
    void BoxRelease(Vector2 from, Vector2 to, bool shift)
    {
        var boxed = Picking.InBox(from, to);
        if (boxed.Count == 0 && BoxSelectInspects && Picking.StrangerInBox(from, to) is { } stranger)
        {
            InspectStranger(stranger, shift);
            return;
        }

        Select(boxed, shift);
        if (boxed.Count > 0) Inspect(CharacterId.None);
    }

    /// <summary>
    /// Shows another faction's character in the HUD panels and keeps the squad's selection (a click or a box on it, docs/game/ui-screens.md
    /// section 4).
    /// </summary>
    void InspectStranger(CharacterId stranger, bool shift)
    {
        if (Viewer.Mode != Simulation.Player.PlayerMode.FreeClans) Select([], shift, toggle: true);
        Inspect(stranger);
    }

    /// <summary>
    /// A click on one of your own dead characters, with or without Shift, keeps the squad's selection and shows the corpse in the HUD panels as
    /// another faction's character: the original's select skips the clear for the dead and puts them in the object slot instead
    /// (<c>FUN_1407f9000</c>, <c>FUN_1407f7f20</c>, docs/game/ui-input.md "Selection").
    /// </summary>
    bool DeadOwn(CharacterId id) => Session.CharacterOf(id) is { Body.Dead: true };

    /// <summary>
    /// Whether the character is selectable by the viewer: one of the player's that the player leads (a member of an independent squad is clicked as
    /// another faction's), or any non-player character while admin NPC control is on.
    /// </summary>
    bool Own(CharacterId id) => !Independent(id) && Session.CharacterOf(id) is { } c && MaySelect(c);

    /// <summary>
    /// Whether the character is in one of the player's squads the player does not lead (<see cref="WorldSnapshot.IndependentSquads"/>).
    /// </summary>
    internal bool Independent(CharacterId id) => Session.CurrentSnapshot.IndependentSquads.Any(s => s.Members.Contains(id));

    /// <summary>
    /// Shows <paramref name="target"/> (another faction's character or your own dead one; <see cref="CharacterId.None"/> for nobody) in the HUD
    /// panels.
    /// </summary>
    internal void Inspect(CharacterId target)
    {
        if (!target.IsNone) BuildingSelection.SetBuilding(null);
        Say(new InspectCommand(target) { Tick = Session.CommandTick });
    }

    /// <summary>
    /// Once a frame: while the right button is held after a move order, the order is given again at the floor or terrain point under the cursor once
    /// every world tick (also when the camera moves and the cursor does not). <paramref name="final"/> (the button is let go) gives the last point
    /// unless this tick already has the same one.
    /// </summary>
    public void Steer(bool final = false)
    {
        if (!final)
        {
            HotkeyEventsThisFrame = 0;
            GameHotkeys.ReleaseClickKeys();
        }

        ContextMenuWindow.UpdateContextMenu();
        FactionWindow.UpdateFactionName();
        TownPanel.UpdateTownName();
        Furniture.UpdateBed();
        Furniture.UpdateDummy();
        Furniture.UpdateSeat();
        WorldMap.UpdateMap();
        if (!final) Build.UpdateBuild();
        if (!final) Formations.Update();
        if (!Steering || InstantMove || OverHud(Mouse)) return;   // a teleport happens on the press, not every frame
        if (Ray(Mouse) is not { } ray || Picking.MoveHit(ray.Origin, ray.Direction) is not { } hit) return;
        MoveMarker.PlaceMarker(hit);   // the marker follows the cursor every frame; the order only once a tick
        if (!final && Session.CommandTick == _steerTick) return;
        if (final && Session.CommandTick == _steerTick && hit == _steerTarget) return;
        Move(hit, queued: false);
        (_steerTarget, _steerTick) = (hit, Session.CommandTick);
    }

    /// <summary>
    /// A portrait's right click: selects the member (Shift toggles) and focuses the camera on it, as the double click.
    /// </summary>
    internal void FocusMember(CharacterId member, bool shift)
    {
        Select([member], shift, toggle: true);
        if (FlyTo?.Invoke(member) != true) CentreOn(member);
    }

    /// <summary>
    /// Selects the squad's <paramref name="index"/>th member (<paramref name="shift"/> adds); the second press within half a second centres the
    /// camera on it and follows.
    /// </summary>
    internal void SelectMember(int index, bool shift, bool doubleTap)
    {
        var members = ActiveSquadMembers();
        if (index < 0 || index >= members.Count) return;
        Select([members[index]], shift, toggle: true);
        if (!doubleTap) SkipFlight?.Invoke(members[index]);
        else if (FlyTo?.Invoke(members[index]) != true) CentreOn(members[index]);
    }

    /// <summary>
    /// Where the first selected character stands, or null with none selected.
    /// </summary>
    public Vector3? SelectedPosition => Selected().FirstOrDefault() is { } lead ? lead.Position : null;

    /// <summary>
    /// Centres the camera on the lead selected character and follows it (after a load, which drops the follow).
    /// </summary>
    public void FollowSelected()
    {
        if (Selected().FirstOrDefault() is { } lead) CentreOn(lead.Id);
    }

    /// <summary>
    /// The character the camera centres on for <paramref name="c"/>: a carried body is centred where its carrier stands, however deep the chain.
    /// </summary>
    internal CharacterSnapshot Carrier(CharacterSnapshot c)
    {
        var characters = Session.CurrentSnapshot.Characters;
        for (int depth = 0; depth < 8 && !c.CarriedBy.IsNone; depth++)
        {
            CharacterSnapshot? carrier = null;
            foreach (var k in characters)
            {
                if (k.Id == c.CarriedBy) { carrier = k; break; }
            }
            if (carrier is null) break;

            c = carrier;
        }

        return c;
    }

    /// <summary>
    /// The character focused since the interior view last looked: its floor becomes the viewed floor (<see cref="Host.WorldSync.InteriorView"/>).
    /// </summary>
    internal CharacterId? FloorFocus { get; set; }

    /// <summary>
    /// Places the camera's pivot on a character, keeping the view, shows its floor and follows it. With <paramref name="follow"/> false (the
    /// <c>focus_char</c> key) it is not followed; with <paramref name="showFloor"/> false too (a dialogue's cut to an announcer) only the pivot moves
    /// and the floor in view stays, as in the original (<c>FUN_1407f2ab0</c>).
    /// </summary>
    internal void CentreOn(CharacterId id, bool follow = true, bool showFloor = true)
    {
        if (Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id) is not { } c) return;
        var view = Session.Camera.Current;
        c = Carrier(c);
        var pos = c.BedPosition ?? c.Position;
        Session.Camera.Place(new Vector2(pos.X, pos.Z), view.Yaw, view.Pitch, view.Distance, pos.Y);
        Follow = follow ? id : null;
        if (showFloor) FloorFocus = id;
    }

    /// <summary>
    /// Flies the camera to <paramref name="position"/> (cutting there when a flight cannot run), stopping any character follow.
    /// </summary>
    internal void FocusPosition(Vector3 position)
    {
        if (FlyToPosition?.Invoke(position) == true) return;

        var view = Session.Camera.Current;
        Session.Camera.Place(new Vector2(position.X, position.Z), view.Yaw, view.Pitch, view.Distance, position.Y);
        Follow = null;
    }

    /// <summary>
    /// Drops the transient state of the mouse (a drag box, a steering right click) and the F10 switch "Teleport on map": the world it belonged to is
    /// gone. A server's client does not offer that switch, so one left on in a game of the player's own would stay on there with no row to end it.
    /// </summary>
    public void Reset()
    {
        DamageFloaters.Floaters.Clear();
        _dragFrom = null;
        Dragging = false;
        Steering = false;
        Formations.Cancel();
        WorldMap.MapDrag = null;
        WorldMap.DisarmMapPick();
        (InventoryWindows.Held, InventoryWindows.LiftPress, InventoryWindows.Lifting, InventoryWindows.HeldSerial) = (null, null, null, 0);
        InventoryWindows.Placed = null;
        _selectedFor = null;
        _selected = [];
        _selectedIdsFor = null;
        _selectedIds = [];
        BuildingSelection.Selected = null;
        Follow = null;
        ContextMenuWindow.CloseContextMenu();
    }

    #endregion

    #region Selection

    /// <summary>
    /// The snapshot <see cref="_selected"/> was found for.
    /// </summary>
    WorldSnapshot? _selectedFor;
    /// <summary>
    /// The selected characters of <see cref="_selectedFor"/>.
    /// </summary>
    IReadOnlyList<CharacterSnapshot> _selected = [];
    /// <summary>
    /// The inspected character of <see cref="_selectedFor"/>; null without one.
    /// </summary>
    CharacterSnapshot? _inspected;
    /// <summary>
    /// The snapshot <see cref="_selectedIds"/> was found for.
    /// </summary>
    WorldSnapshot? _selectedIdsFor;
    /// <summary>
    /// The selected characters' ids of <see cref="_selectedIdsFor"/>.
    /// </summary>
    IReadOnlyList<CharacterId> _selectedIds = [];

    /// <summary>
    /// The selected characters' ids, found once per snapshot (a mod's frame and the HUD read them many times a frame).
    /// </summary>
    internal IReadOnlyList<CharacterId> SelectedIds()
    {
        var selected = Selected();
        var snapshot = _selectedFor;
        if (!ReferenceEquals(snapshot, _selectedIdsFor))
        {
            var ids = new CharacterId[selected.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = selected[i].Id;
            _selectedIds = ids;
            _selectedIdsFor = snapshot;
        }

        return _selectedIds;
    }

    /// <summary>
    /// The ids of the player's characters in the snapshot.
    /// </summary>
    internal IReadOnlyList<CharacterId> PlayerCharacters() =>
        [.. Session.CurrentSnapshot.Characters.Where(c => c.IsPlayer).Select(c => c.Id)];

    /// <summary>
    /// The active squad's members in squad order, the first leading (the squad bar's; the number keys and select_all pick from them, the original's
    /// <c>UiSelectSquadMember</c> / <c>UiSelectAllInSquad</c>). The squad of the first selected character, else the first squad, when the active one
    /// is unknown; every player character in a world with no squad list.
    /// </summary>
    internal IReadOnlyList<CharacterId> ActiveSquadMembers()
    {
        var snapshot = Session.CurrentSnapshot;

        // No cached squad: the first selected character's squad, else the first squad of the roster, else nothing (FUN_1407f5520).
        var firstSelected = Selected().Count > 0 ? Selected()[0].Id : CharacterId.None;
        var squad = snapshot.PlayerSquads.FirstOrDefault(s => s.Id == snapshot.ActiveSquad)
            ?? snapshot.PlayerSquads.FirstOrDefault(s => s.Members.Contains(firstSelected)) ?? snapshot.PlayerSquads.FirstOrDefault();
        // A world with no squad list at all (tests, bare sessions) keeps every player character.
        if (squad is null) return snapshot.PlayerSquads.Count == 0 ? PlayerCharacters() : [];
        var present = PlayerCharacters().ToHashSet();
        return [.. squad.Members.Where(present.Contains)];
    }


    /// <summary>
    /// The selected characters of the current snapshot, found once per snapshot (the HUD box is asked for on every hit test).
    /// </summary>
    internal IReadOnlyList<CharacterSnapshot> Selected()
    {
        var snapshot = Session.CurrentSnapshot;
        if (!ReferenceEquals(snapshot, _selectedFor))
        {
            _selected = [.. snapshot.Characters.Where(c => c.Selected)];
            _inspected = snapshot.Characters.FirstOrDefault(c => c.Inspected);
            _selectedFor = snapshot;
        }
        return _selected;
    }

    IReadOnlyList<CharacterSnapshot> _takers = [];
    /// <summary>
    /// The snapshot <see cref="_takers"/> was found for.
    /// </summary>
    WorldSnapshot? _takersFor;

    /// <summary>
    /// The characters an order given to the selection goes to (<see cref="OrderTakers(IReadOnlyList{CharacterId})"/>), found once per snapshot. The
    /// one way the interface reads who carries out an order from the selection; never test <c>Selected()</c> for carriers or doers directly.
    /// </summary>
    internal IReadOnlyList<CharacterSnapshot> OrderTakers()
    {
        var snapshot = Session.CurrentSnapshot;
        if (!ReferenceEquals(snapshot, _takersFor))
        {
            _takers = OrderTakers(SelectedIds());
            _takersFor = snapshot;
        }
        return _takers;
    }

    /// <summary>
    /// The characters an order given to <paramref name="ids"/> goes to, in their order: each one, or its carrier in its place while one of the
    /// viewer's characters carries it, each once (<see cref="Takers"/> over the viewer's characters).
    /// </summary>
    internal IReadOnlyList<CharacterSnapshot> OrderTakers(IReadOnlyList<CharacterId> ids)
    {
        var takers = new List<CharacterSnapshot>(ids.Count);
        foreach (var id in Takers(ids, Viewers))
            if (Session.CharacterOf(id) is { } c) takers.Add(c);

        return takers;

        CharacterSnapshot? Viewers(CharacterId id) => Session.CharacterOf(id) is { } c && IsViewers(c) ? c : null;
    }

    /// <summary>
    /// <paramref name="ids"/> as the simulation's giver hands an order to them (<see cref="Simulation.Player.OrderGiver.ToCarriers"/>,
    /// docs/game/ai-tasks.md "Order givers"), read on the snapshot: each one <paramref name="own"/> finds, carried by another it finds, gives way to
    /// its carrier, each once and in place of the first it stands for. The simulation's copy reads the world's tables and seats; this one the
    /// snapshot a client holds, so the two stay apart.
    /// </summary>
    internal static IReadOnlyList<CharacterId> Takers(IReadOnlyList<CharacterId> ids, Func<CharacterId, CharacterSnapshot?> own)
    {
        List<CharacterId>? swapped = null;
        for (int k = 0; k < ids.Count; k++)
        {
            var id = ids[k];
            var taker = own(id) is { CarriedBy: { IsNone: false } carrier } && own(carrier) is not null ? carrier : id;
            if (taker != id && swapped is null) swapped = [.. ids.Take(k)];
            if (swapped is not null && !swapped.Contains(taker)) swapped.Add(taker);
        }

        return swapped ?? ids;
    }

    /// <summary>
    /// The character the HUD panels describe: the other faction's character last clicked, else the first selected one (docs/game/ui-screens.md
    /// section 4). The selection stays whoever is inspected.
    /// </summary>
    internal CharacterSnapshot? Lead() => Selected().FirstOrDefault() is { } first ? _inspected ?? first : _inspected;

    #endregion

    #region Data services

    /// <summary>
    /// Resolves a faction (a position in the world's faction list) to its name; the host sets it.
    /// </summary>
    public Func<int, string?>? FactionName { get; set; }

    /// <summary>
    /// The host's answer for <see cref="ModExtensions"/>, when it gave one.
    /// </summary>
    Func<Simulation.SimulationExtensions?>? _modExtensions;

    /// <summary>
    /// The code mods' simulation registrations (job offers and job types); null without code mods. The game's mod host holds them and gives them on
    /// a replica; without it a session with a world reads them from its player system.
    /// </summary>
    public Func<Simulation.SimulationExtensions?> ModExtensions
    {
        get => _modExtensions ?? WorldExtensions;
        set => _modExtensions = value;
    }

    /// <summary>
    /// The registrations the session's own world has.
    /// </summary>
    Simulation.SimulationExtensions? WorldExtensions() =>
        (Session as WorldSession)?.World.Systems.OfType<Simulation.Player.PlayerSystem>().FirstOrDefault()?.Extensions;

    /// <summary>
    /// The owner a building's name bar shows for an owner faction and the building's town (Building slot 113, docs/game/ui-screens.md "Selected
    /// building"): the player's faction always, another only in an explored town that is not secret; the host sets it.
    /// </summary>
    public Func<int, Simulation.Locks.FixtureTown, string?>? OwnerName { get; set; }

    /// <summary>
    /// The ARMOUR record of an item, null for anything else (the host sets it).
    /// </summary>
    public Func<string, ArmourData?>? ArmourOf { get; set; }
    /// <summary>
    /// An item's Value and Sell value with no trader, and the Avg. Price of a trade item (null for others); the host sets it. Null: no prices for
    /// this item.
    /// </summary>
    public Func<TooltipRuntime.ItemTip, (int Value, int Sell, int? Average)?>? PricesOf { get; set; }
    /// <summary>
    /// The player faction's name as shown (<see cref="ShownFactionName(int)"/>); the host sets it. Display only.
    /// </summary>
    public Func<string>? PlayerFactionName { get; set; }
    /// <summary>
    /// The name of a record by string id (a body part of an armour's coverage) as the mods' text sources show it; the host sets it. Display only.
    /// </summary>
    public Func<string, string?>? RecordName { get; set; }
    /// <summary>
    /// The game data's population: the records and the item factory (the Items window makes its stock from them); the host sets it. Null before a
    /// world is loaded.
    /// </summary>
    internal Func<Simulation.Population.PopulationData?>? PopulationOf { get; set; }


    #endregion
}
