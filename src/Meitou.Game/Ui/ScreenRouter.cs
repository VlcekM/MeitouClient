using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Game.DevTools;
using Meitou.Game.Rendering.Characters;
using Meitou.Localisation;
using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// Routes the faithful screens to the features that own them: each screen's actions, bindings and added content.
/// </summary>
sealed class ScreenRouter(PlayerInterface player)
{
    /// <summary>
    /// Use light text on the dark panel and enabled buttons while retaining the selected state.
    /// </summary>
    static void SupportInk(UiBindings b, MyGuiLayout layout)
    {
        b.Properties["lbTitle"] = new Dictionary<string, string> { ["TextColour"] = "#F5E3BC", ["FontName"] = "Kenshi_StandardFont_Large" };
        foreach (var widget in layout.Widgets)
        {
            if (widget.Type != "Button" || b.Disabled.Contains(widget.Name) || b.Hidden.Contains(widget.Name)) continue;
            if (b.Properties.TryGetValue(widget.Name, out var props) && props.GetValueOrDefault("StateSelected") == "true") continue;

            b.Properties.TryAdd(widget.Name, new Dictionary<string, string> { ["TextColour"] = MyGuiColours.PanelInk });
        }
    }

    /// <summary>
    /// A faithful screen's event: its click sound, the inventory scroll bars and the lists' own, then the feature that owns the screen.
    /// </summary>
    internal void FaithfulAction(MyGuiEvent e)
    {
        if (player.OverlayText(e)) return;

        player.InterfaceSounds.SoundForScreen(e);
        if (player.ModScreenAction(e)) return;

        if (e.Action.StartsWith("inventory-scroll:", StringComparison.Ordinal))
        {
            player.ScrollBars.ScrollInventory(e.Screen, float.Parse(e.Action[17..], CultureInfo.InvariantCulture));
            return;
        }

        if (e.Action.StartsWith("inventory-scroll-page:", StringComparison.Ordinal))
        {
            player.ScrollBars.ScrollInventoryPage(e.Screen, float.Parse(e.Action[22..], CultureInfo.InvariantCulture));
            return;
        }

        if (player.ScrollBars.ListScrollAction(e.Action)) return;

        if (e.Screen == "editor") player.CharacterEditor.EditorAction(e);
        else if (e.Screen == "file") player.CharacterEditor.Files.FileDialogAction(e);
        else if (e.Screen == BugReport.Screen) player.FeedbackPanel.Report.Action(e);
        else if (e.Screen == HelpWindow.Screen) player.Help.Action(e);
        else if (e.Screen == FeedbackPanel.FeedbackScreen) player.FeedbackPanel.FeedbackFormAction(e);
        else if (e.Screen == Multiplayer.MultiplayerLayouts.DialogScreen) player.MultiplayerDialog.Action(e);
        else if (e.Screen == Multiplayer.MultiplayerLayouts.HostScreen) player.HostMenu.Action(e);
        else if (e.Screen == Multiplayer.MultiplayerLayouts.PlayersScreen) player.Players.Action(e);
        else if (e.Screen == Multiplayer.ArenaWindow.Screen) player.ArenaWindow.Action(e);
        else if (e.Screen == Multiplayer.HubWindow.Screen) player.HubWindow.Action(e);
        else if (e.Screen == Multiplayer.TitlesWindow.Screen) player.TitlesWindow.Action(e);
        else if (e.Screen == Multiplayer.TicketWindow.Screen) player.Tickets.Action(e);
        else if (e.Screen == Multiplayer.MultiplayerLayouts.MotdScreen) player.Motd.Action(e);
        else if (e.Screen == Multiplayer.MultiplayerLayouts.WarningScreen) player.Warning.Action(e);
        else if (e.Screen == Multiplayer.MultiplayerLayouts.RulesScreen) player.RulesPrompt.Action(e);
        else if (e.Screen == Building.ShopSignPicker.ScreenId) player.ShopSignPicker.Action(e);
        else if (e.Screen == DebugCharactersLayout.Screen) player.CharactersWindow.Action(e);
        else if (e.Screen == DebugItemsLayout.Screen) player.ItemsWindow.Action(e);
        else if (e.Screen == DebugSpawnLayout.Screen) player.SpawnWindow.Action(e);
        else if (e.Screen == DebugResearchLayout.Screen) player.ResearchWindow.Action(e);
        else if (e.Screen == DebugRelationsLayout.Screen) player.RelationsEditor.Action(e);
        else if (player.ModWindows.Action(e)) { }
        else if (e.Screen == Modding.LuaHudOverlay.ScreenId) player.LuaHudEvent?.Invoke(e);
        else if (player.Frontend.HandleFrontendAction(e)) player.UpdateMenuPause();
        else if (e.Screen == "stats" && e.Action == "select") player.StatsWindow.SelectedStat = e.Text;
        else if (e.Screen == "stats" && e.Action.StartsWith("stat:", StringComparison.Ordinal)) player.StatsWindow.SelectedStat = e.Action[5..];
        else if (e.Screen == "build") player.Build.BuildAction(e);
        else if (e.Screen == "leveleditor") player.LevelEditorPanel.LevelEditorAction(e);
        else if (e.Screen == Editor.LevelTransformWindow.Screen) player.LevelEditorPanel.Transform.Action(e);
        else if (e.Screen == Editor.LevelRecordWindow.Screen) player.LevelEditorPanel.Records.Action(e);
        else if (e.Screen == Editor.LevelFogWindow.Screen) player.LevelEditorPanel.Fog.Action(e);
        else if (e.Screen == Editor.LevelLayoutWindow.Screen) player.LevelEditorPanel.Layout.Action(e);
        else if (e.Screen == Editor.LevelNavigationWindow.Screen) player.LevelEditorPanel.Navigation.Action(e);
        else if (e.Screen == "dialogue") player.DialogueWindow.DialogueAction(e);
        else if (e.Screen == TradeWindows.CharacterTradeScreen) player.TradeWindows.CharacterTradeAction(e);
        else if (e.Screen == ExchangeWindow.ScreenId) player.Exchange.ScreenAction(e);
        else if (e.Screen == DismantleStashWindow.ScreenId) player.DismantleStash.ScreenAction(e);
        else if (e.Screen == "prospect") player.Prospecting.ProspectScreenAction(e);
        else if (e.Screen == "tutorials") player.TutorialWindow.TutorialsWindowAction(e);
        else if (e.Screen == TownPanel.TownScreen) player.TownPanel.TownAction(e);
        else if (e.Screen == "overview")
        {
            player.WorldMap.MapAction(e.Widget);
            player.Production.ResearchAction(e);
            player.Production.CraftAction(e);
            player.SquadWindows.Ai.AiAction(e);
            player.SquadWindows.SquadsAction(e);
            player.FactionWindow.FactionAction(e);
        }
        else if (ProductionWindows.IsMachineScreen(e.Screen)) player.Production.MachineAction(e);
        else if (e.Screen == "loot" && e.Widget == "OpenBagButton") player.TradeWindows.LootBagOpen = !player.TradeWindows.LootBagOpen;
        else if (e.Screen == "loot" && e.Widget == "LimbsButton") player.InventoryWindows.ToggleLimbs(player.TradeWindows.LootBody());
        else if (TradeWindows.IsLootScreen(e.Screen) && e.Widget == "ArrangeButton") ArrangeAction(e.Screen);
        else if (e.Screen == "trader" && e.Widget == "ArrangeButton")
            player.Say(new Simulation.Trading.ArrangeStock { Tick = player.Session.CommandTick });
        else if (InventoryWindows.ScreenKind(e.Screen) == "inventory" && e.Action.StartsWith(InventoryLayout.DyeAction, StringComparison.Ordinal))
            ToggleItemDye(e);
        else if (InventoryWindows.ScreenKind(e.Screen) == "inventory"
            && e.Action.StartsWith(InventoryLayout.HeadHairAction, StringComparison.Ordinal))
        {
            ToggleHeadgearHair(e);
        }
        else if (InventoryWindows.ScreenKind(e.Screen) is "inventory" or "limbs"
            && e.Action.StartsWith(InventoryLayout.SlotToggleActionPrefix, StringComparison.Ordinal))
        {
            ToggleSlotHidden(e);
        }
        else if (InventoryWindows.ScreenKind(e.Screen) is "inventory" or "bag")
        {
            if (e.Widget == "OpenBagButton") player.InventoryWindows.ToggleBag(player.InventoryWindows.WindowCharacter(e.Screen));
            else if (e.Widget == "LimbsButton") player.InventoryWindows.ToggleLimbs();
            else if (e.Widget == "ArrangeButton") ArrangeAction(e.Screen);
        }
    }

    /// <summary>
    /// ARRANGE pressed in a character window (the inventory, a pinned one, the loot window or either's bag): arranges the grid that window shows
    /// of the character it shows, when that is one of the viewer's own (<see cref="InventoryWindows.BindArrangeButton"/>): the pockets in the
    /// window itself, the worn bag in the bag window.
    /// </summary>
    void ArrangeAction(string screen)
    {
        if (player.InventoryWindows.WindowCharacter(screen) is not { } owner || !player.IsViewers(owner)) return;

        bool bag = InventoryWindows.ScreenKind(screen) == "bag" || screen == "loot-bag";
        player.Say(new Simulation.Items.ArrangeInventory(owner.Id, bag) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Sends the requested dye state for the item shown in this inventory window.
    /// </summary>
    void ToggleItemDye(MyGuiEvent e)
    {
        if (player.InventoryWindows.WindowCharacter(e.Screen) is not { } owner || !player.IsViewers(owner)) return;

        string section = e.Action[InventoryLayout.DyeAction.Length..];
        var item = owner.ItemGrid?.Items.FirstOrDefault(i => i.Section == section);
        if (item is null || player.InventoryLayout.DyeState(item) is not bool enabled) return;

        player.Say(new Simulation.Items.SetItemDye(owner.Id, item.Index, section, item.Record, !enabled) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// A slot's visibility toggle pressed in the inventory or limbs window (<see cref="InventoryLayout.AddSlotVisibilityToggles"/>): hides or shows
    /// that section on the window's character, when it is the viewer's.
    /// </summary>
    void ToggleSlotHidden(MyGuiEvent e)
    {
        if (player.InventoryWindows.WindowCharacter(e.Screen) is not { } owner || !player.IsViewers(owner)) return;

        string section = e.Action[InventoryLayout.SlotToggleActionPrefix.Length..];
        if (!Simulation.Items.InventoryCommands.IsHideableSlot(section)) return;

        bool hide = !owner.HiddenSlots.Contains(section);
        player.Say(new Simulation.Items.SetSlotHidden(owner.Id, section, hide) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Toggles hair visibility while wearing headgear on the window's character (<see cref="InventoryLayout.AddHeadHairToggle"/>).
    /// </summary>
    void ToggleHeadgearHair(MyGuiEvent e)
    {
        if (player.InventoryWindows.WindowCharacter(e.Screen) is not { } owner || !player.IsViewers(owner)) return;
        if (owner.DrawnLook() is not { Animal: null, Headless: false, HidesHead: false } look) return;
        if (look.Hair is null && look.HiddenHair is null) return;

        var next = HairFit.NextMode(look, owner.HeadgearHair);
        player.Say(new Simulation.Items.SetHeadgearHair(owner.Id, next) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// The bindings of a faithful screen: its buttons disabled unless an owner enables them, then the owning feature's texts, actions and
    /// geometry.
    /// </summary>
    internal UiBindings BindFaithfulScreen(string id)
    {
        // Kenshi scales every resource's pixels with the screen (docs/formats/mygui.md, "Kenshi's resource scale"): list lines, text insets and
        // template parts follow the UI scale, as the text does. A feature may still set its own.
        var b = new UiBindings
        {
            TemplateScale = player.UiScale,
            TextHeight = c => player.UiTextHeight(c, player.StandardPixels),
            TextWidths = c => player.UiTextWidths(c, player.StandardPixels),
        };
        var layout = player.FaithfulScreens.Layout(id);
        string screen = id;
        bool pinned = InventoryWindows.IsPinnedInventory(id) || InventoryWindows.IsPinnedBag(id);
        id = InventoryWindows.ScreenKind(id);   // a pinned window and its bag bind as the inventory and the bag, for their own character
        var lead = pinned || id == "limbs" ? player.InventoryWindows.WindowCharacter(screen)
            : id is "inventory" or "bag" ? player.InventoryWindows.InventoryOwner()
            : player.Selected().FirstOrDefault();
        foreach (var button in layout.Widgets.Where(w => w.Type == "Button" && !w.Properties.ContainsKey("TemplateEvent")))
            b.Disabled.Add(button.Name);

        if (id == BugReport.Screen)
        {
            player.FeedbackPanel.Report.Bind(b);
            SupportInk(b, layout);
            return b;
        }

        if (id == HelpWindow.Screen)
        {
            player.Help.Bind(b);
            return b;
        }

        if (id == FeedbackPanel.FeedbackScreen)
        {
            player.FeedbackPanel.BindFeedbackScreen(b);
            SupportInk(b, layout);
            return b;
        }

        if (id == Multiplayer.MultiplayerLayouts.DialogScreen)
        {
            player.MultiplayerDialog.Bind(b);
            return b;
        }

        if (id == Multiplayer.MultiplayerLayouts.HostScreen)
        {
            player.HostMenu.Bind(b);
            return b;
        }

        if (id == Multiplayer.MultiplayerLayouts.PlayersScreen)
        {
            player.Players.Bind(b);
            return b;
        }

        if (id == Multiplayer.ArenaWindow.Screen)
        {
            player.ArenaWindow.Bind(b);
            return b;
        }

        if (id == Multiplayer.HubWindow.Screen)
        {
            player.HubWindow.Bind(b);
            return b;
        }

        if (id == Multiplayer.TitlesWindow.Screen)
        {
            player.TitlesWindow.Bind(b);
            return b;
        }

        if (id == Multiplayer.TicketWindow.Screen)
        {
            player.Tickets.Bind(b);
            SupportInk(b, layout);
            return b;
        }

        if (id == Multiplayer.MultiplayerLayouts.MotdScreen)
        {
            player.Motd.Bind(b);
            return b;
        }

        if (id == Multiplayer.MultiplayerLayouts.WarningScreen)
        {
            player.Warning.Bind(b);
            return b;
        }

        if (id == Multiplayer.MultiplayerLayouts.RulesScreen)
        {
            player.RulesPrompt.Bind(b);
            return b;
        }

        if (id == Building.ShopSignPicker.ScreenId)
        {
            player.ShopSignPicker.Bind(b);
            return b;
        }

        if (id == DebugCharactersLayout.Screen)
        {
            player.CharactersWindow.Bind(b);
            return b;
        }

        if (id == DebugItemsLayout.Screen)
        {
            player.ItemsWindow.Bind(b);
            return b;
        }

        if (id == DebugSpawnLayout.Screen)
        {
            player.SpawnWindow.Bind(b);
            return b;
        }

        if (id == DebugResearchLayout.Screen)
        {
            player.ResearchWindow.Bind(b);
            return b;
        }

        if (id == DebugRelationsLayout.Screen)
        {
            player.RelationsEditor.Bind(b);
            return b;
        }

        if (player.ModWindows.Bind(id, b)) return b;

        if (id == Modding.LuaHudOverlay.ScreenId && player.LuaHudBind is { } bindLua)
        {
            bindLua(b);
            return b;
        }

        if (player.Frontend.BindFrontend(id, b)) return b;
        if (id == "editor")
        {
            player.CharacterEditor.BindEditor(b);
            return b;
        }

        if (id == "file")
        {
            player.CharacterEditor.Files.BindFileDialog(b);
            return b;
        }

        BindFeatureScreen(id, screen, b, layout, lead, pinned);

        if (id is "inventory" or "bag" or "limbs" or "trader" or "loot" or "loot-bag") player.InventoryLayout.BindInventoryGeometry(screen, b);
        return b;
    }

    /// <summary>
    /// Hands an in-game screen to the feature that owns it: trade, dialogue, prospecting, tutorials, town, build, level editor, machines, loot,
    /// the character windows and the overview.
    /// </summary>
    void BindFeatureScreen(string id, string screen, UiBindings b, MyGuiLayout layout, CharacterSnapshot? lead, bool pinned)
    {
        if (id == "trader") player.TradeWindows.BindTraderScreen(b);
        else if (id == "dialogue") player.DialogueWindow.BindDialogueScreen(b);
        else if (id == TradeWindows.CharacterTradeScreen) player.TradeWindows.BindCharacterTradeScreen(b);
        else if (id == ExchangeWindow.ScreenId) player.Exchange.BindScreen(b);
        else if (id == DismantleStashWindow.ScreenId) player.DismantleStash.BindScreen(b);
        else if (id == "prospect") player.Prospecting.BindProspectScreen(b);
        else if (id == "tutorials") player.TutorialWindow.BindTutorialsWindow(b);
        else if (id == TownPanel.TownScreen) player.TownPanel.BindTownScreen(b);
        else if (id == "build") player.Build.BindBuildScreen(b);
        else if (id == "leveleditor") player.LevelEditorPanel.BindLevelEditorScreen(b);
        else if (id == Editor.LevelTransformWindow.Screen) player.LevelEditorPanel.Transform.Bind(b);
        else if (id == Editor.LevelRecordWindow.Screen) player.LevelEditorPanel.Records.Bind(b);
        else if (id == Editor.LevelFogWindow.Screen) player.LevelEditorPanel.Fog.Bind(b);
        else if (id == Editor.LevelLayoutWindow.Screen) player.LevelEditorPanel.Layout.Bind(b);
        else if (id == Editor.LevelNavigationWindow.Screen) player.LevelEditorPanel.Navigation.Bind(b);
        else if (ProductionWindows.IsMachineScreen(screen)) player.Production.BindMachineScreen(screen, b);
        else if (TradeWindows.IsLootScreen(id)) player.TradeWindows.BindLootScreen(id, b);
        else if (id is "inventory" or "stats" or "bag" or "limbs") BindCharacterWindow(id, b, layout, lead, pinned);
        else if (id == "overview") BindOverview(b, layout);
    }

    /// <summary>
    /// The caption of the character window <paramref name="id"/> (stats, bag, limbs or inventory): the lead's name, the backpack's name or the
    /// window's own title when there is none.
    /// </summary>
    string CharacterWindowCaption(string id, CharacterSnapshot? lead) => id switch
    {
        "stats" => player.ShownLeadName(lead, ShownPlace.Panel) ?? "CHARACTER STATS",
        "bag" => player.ShownBackpackName(lead) ?? "BACKPACK",
        "limbs" => "LIMBS",
        _ => player.ShownLeadName(lead, ShownPlace.Panel) ?? "INVENTORY",
    };

    /// <summary>
    /// The character windows: the inventory, stats, bag and limbs windows' captions and buttons, the stats window's geometry.
    /// </summary>
    void BindCharacterWindow(string id, UiBindings b, MyGuiLayout layout, CharacterSnapshot? lead, bool pinned)
    {
        b.Text["Root"] = CharacterWindowCaption(id, lead).ToUpperInvariant();
        if (id == "limbs")
        {
            b.Text["lbLeftArm"] = "-ARMS-";
            b.Text["lbLeftLeg"] = "-LEGS-";
        }

        if (id is "inventory" or "bag" or "limbs")
        {
            // Each window binds only what its own layout has: the character window the data panel and the limbs button, the generic (bag) window
            // the capacity box; the limb window has neither.
            if (id == "inventory")
            {
                b.Properties["datapanel"] = new Dictionary<string, string> { ["SkipCaption"] = "true" };
                if (lead?.ItemGrid is { BagWidth: > 0, BagHeight: > 0 })
                {
                    b.Disabled.Remove("OpenBagButton");
                    b.Actions["OpenBagButton"] = "OpenBagButton";
                }
            }

            if (id == "bag")
            {
                b.Hidden.Add("CapacityText");
                b.Hidden.Add("TypeText");
            }

            if (id != "limbs") player.InventoryWindows.BindArrangeButton(b, lead);
            if (id == "inventory") BindLimbsButton(b, lead, pinned);
        }
        else
        {
            player.StatsWindow.BindStatsGeometry(layout, b);
        }
    }

    /// <summary>
    /// The overview: its caption, the map buttons and every tab's bindings.
    /// </summary>
    void BindOverview(UiBindings b, MyGuiLayout layout)
    {
        // The window stands centred across, its top 5 % of the screen's height down, for every tab (the ManagementScreen constructor FUN_14049f5b0,
        // docs/game/ui-screens.md "Overview window").
        b.WindowTop = 0.05f;

        // The window's caption is the selected tab's name (FUN_14049bf90); the research tab writes its level and rate over it (BindResearchTab).
        var tabs = layout.Find("TabsMain")?.Children.Where(w => w.Type == "TabItem").ToArray() ?? [];
        int shown = player.FaithfulScreens.GetTab("overview", "TabsMain");
        b.Text["Root"] = shown >= 0 && shown < tabs.Length ? Loc.Tr(tabs[shown].Properties.GetValueOrDefault("Caption") ?? "") : "OVERVIEW";
        foreach (string name in new[] { "MapCenterButton", "MapZoomInButton", "MapZoomOutButton" })
        {
            b.Disabled.Remove(name);
            b.Actions[name] = name;
        }

        foreach (var tab in layout.Widgets.Where(w => w.Type == "TabItem"))
            b.Properties[tab.Name] = new Dictionary<string, string> { ["Visible"] = "true" };
        player.FactionWindow.BindFactionTab(b);
        player.FactionWindow.ClanTab.Bind(b);
        player.FactionWindow.MarketTab.Bind(b);
        player.FactionWindow.PlotsTab.Bind(b);
        if (shown >= 0 && shown < tabs.Length && tabs[shown].Name == "MessagesTab") player.DialogueLog.Bind(b);
        player.SquadWindows.BindSquadsTab(b);
        player.Production.BindResearchTab(b);
        player.Production.BindCraftTab(b);
        player.SquadWindows.Ai.BindFormation(b);

        // Editor preview markers are unrelated to the current camera and orders.
        b.Hidden.Add("CameraMarker");
        b.Hidden.Add("MovemementMarker");
        b.NativeScroll.Add("MapScrollView");   // the map pans and zooms itself (WorldMap); the canvas is not the layout's 4096 px
    }

    /// <summary>
    /// The inventory's limbs button bound as an enabled action, disabled without a character, in a pinned window or without a limb window.
    /// </summary>
    static void BindLimbsButton(UiBindings b, CharacterSnapshot? lead, bool pinned)
    {
        b.Disabled.Remove("LimbsButton");
        b.Actions["LimbsButton"] = "LimbsButton";
        if (lead is null || pinned || !InventoryWindows.HasLimbWindow(lead)) b.Disabled.Add("LimbsButton");
    }

    /// <summary>
    /// Adds a faithful screen's own controls (<see cref="AddOwnContent"/>), then the UI extensions' over them.
    /// </summary>
    internal void AddFaithfulContent(string id, List<UiControl> controls)
    {
        AddOwnContent(id, controls);
        player.AddModScreenControls(id, controls);
    }

    /// <summary>
    /// Adds a faithful screen's own controls: the owning feature's content, the map, the overview's tabs, the trader's stock and the character
    /// windows' item cells.
    /// </summary>
    void AddOwnContent(string id, List<UiControl> controls)
    {
        if (id == DebugCharactersLayout.Screen)
        {
            player.CharactersWindow.AddContent(controls);
            return;
        }

        if (id == DebugItemsLayout.Screen)
        {
            player.ItemsWindow.AddContent(controls);
            return;
        }

        if (id == DebugSpawnLayout.Screen)
        {
            player.SpawnWindow.AddContent(controls);
            return;
        }

        player.ModWindowSlots.AddContent(id, controls);
        if (AddFrontendContent(id, controls) || AddFeatureContent(id, controls)) return;

        // The bag window has no caption buttons (the vanilla screenshot): OPEN BAG closes it.
        if (InventoryWindows.ScreenKind(id) is "bag" or "loot-bag") controls.RemoveAll(IsCaptionButton);
        if (player.UiMode == UiMode.Meitou && InventoryWindows.ScreenKind(id) == "inventory")
            AddPinTooltip(controls, player.FaithfulScreens.IsPinned(id));

        player.WorldMap.AddMapContent(id, controls);
        if (id == "overview")
        {
            player.Production.AddResearchContent(controls);
            player.Production.AddCraftContent(controls);
            player.SquadWindows.Ai.AddAiContent(controls);
            player.SquadWindows.AddSquadsContent(controls);
            player.FactionWindow.AddFactionContent(controls);
            player.FactionWindow.ClanTab.AddContent(controls);
            player.FactionWindow.MarketTab.AddContent(controls);
            player.FactionWindow.PlotsTab.AddContent(controls);
        }

        if (id == "trader")
        {
            player.TradeWindows.ArrangeTraderWindow(controls);
            player.TradeWindows.AddTraderContent(controls);
            return;
        }

        AddInventoryContent(id, controls);
    }

    /// <summary>
    /// The title, stats, new game, message, save / load / import and character editor windows' content; false for any other screen.
    /// </summary>
    bool AddFrontendContent(string id, List<UiControl> controls)
    {
        if (id == "title")
        {
            if (player.MeitouMainMenu) player.TitleMenu.MeitouTitleMenu(controls);
            player.TitleMenu.AddDataProblems(controls);
            return true;
        }

        if (id == "stats")
        {
            player.StatsWindow.AddStatsContent(controls);
            return true;
        }

        if (id == "new-game")
        {
            player.Frontend.AddStartLines(controls);
            player.AdvancedOptions.AddAdvancedContent(controls);
            return true;
        }

        if (id == "message")
        {
            player.Frontend.StyleMessageBox(controls);
            return true;
        }

        // The slot details are Faithful's datapanel (Meitou writes a paragraph in the bindings); the import's advanced options show in both.
        if (id is "load" or "import" or "save")
        {
            if (player.UiMode == UiMode.Faithful) player.Frontend.AddSlotInfo(controls);
            if (id == "import") player.AdvancedOptions.AddAdvancedContent(controls, "import");
            return true;
        }

        if (id == "editor")
        {
            player.CharacterEditor.AddEditorContent(controls);
            return true;
        }

        if (id == Multiplayer.MultiplayerLayouts.DialogScreen)
        {
            if (player.MultiplayerDialog.Hosting) player.AdvancedOptions.AddAdvancedContent(controls, id);
            else player.MultiplayerDialog.Browser.AddShield(controls);

            return true;
        }

        return false;
    }

    /// <summary>
    /// The build, dialogue, character trade, prospecting and machine windows' content, the town panel's mod lines and the feedback form's fit to its
    /// texts; false for any other screen.
    /// </summary>
    bool AddFeatureContent(string id, List<UiControl> controls)
    {
        if (id == FeedbackPanel.FeedbackScreen)
        {
            player.FeedbackPanel.FitFeedbackForm(controls);
            return true;
        }

        if (id == TownPanel.TownScreen)
        {
            player.TownPanel.AddModLines(controls);
            return true;
        }

        if (id == "build")
        {
            player.Build.AddBuildContent(controls);
            return true;
        }

        if (id == "dialogue")
        {
            player.DialogueWindow.AddDialogueChoices(controls);
            return true;
        }

        if (id == TradeWindows.CharacterTradeScreen)
        {
            player.TradeWindows.AddCharacterTradeRows(controls);
            return true;
        }

        if (id == ExchangeWindow.ScreenId)
        {
            player.Exchange.AddScreenContent(controls);
            return true;
        }

        if (id == DismantleStashWindow.ScreenId)
        {
            player.DismantleStash.AddScreenContent(controls);
            return true;
        }

        if (id == "prospect")
        {
            player.Prospecting.AddProspectContent(controls);
            return true;
        }

        if (ProductionWindows.IsMachineScreen(id))
        {
            player.Production.AddMachineContent(id, controls);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Explain what the pin does and how to open another inventory directly.
    /// </summary>
    static void AddPinTooltip(List<UiControl> controls, bool pinned)
    {
        int index = controls.FindIndex(c => c.Action.StartsWith("mygui:pin", StringComparison.Ordinal));
        if (index < 0) return;

        var pin = controls[index];
        string action = pinned ? Loc.Tr("Unpin inventory") : Loc.Tr("Keep open when selecting another character");
        var properties = UiTooltips.RowProperties([(action, ""), (InventoryWindows.PortraitHint, "")]);
        foreach (var (key, value) in pin.Properties) properties.TryAdd(key, value);

        controls[index] = pin with { Properties = properties };
    }

    /// <summary>
    /// A window's close or pin button.
    /// </summary>
    static bool IsCaptionButton(UiControl c) =>
        c.Action.StartsWith("mygui:close", StringComparison.Ordinal) || c.Action.StartsWith("mygui:pin", StringComparison.Ordinal);

    /// <summary>
    /// A character window's slots and grid (inventory, bag, limbs, loot, a pinned inventory) and its items' cells.
    /// </summary>
    void AddInventoryContent(string id, List<UiControl> controls)
    {
        // The loot windows show the open loot's body as the character windows show the lead; a pinned window its own character.
        var shown = player.InventoryWindows.WindowCharacter(id);
        string screen = id;
        id = InventoryWindows.ScreenKind(id);
        if (id is not ("inventory" or "bag" or "limbs" or "loot" or "loot-bag") || shown is not { ItemGrid: { } grid } lead) return;

        bool bagWindow = id is "bag" or "loot-bag";
        string gridSection = bagWindow ? "backpack_content" : "main";
        int columns = bagWindow ? grid.BagWidth : grid.Width, rows = bagWindow ? grid.BagHeight : grid.Height;
        if (bagWindow) player.InventoryLayout.ArrangeContainerGrid(screen, controls);
        else if (id == "limbs") player.InventoryLayout.ArrangeLimbSlots(controls, lead);
        else
        {
            player.InventoryLayout.ArrangeEquipmentGrid(controls, grid);
            player.InventoryLayout.AddModSlots(controls);
            InventoryLayout.CloseSlots(controls, lead);
            if (InventoryLayout.LeavesMainOut(lead)) InventoryLayout.TrimAnimalWindow(controls);
        }

        if (id is "inventory" or "loot") player.InventoryLayout.AddInventorySummary(controls, lead);
        foreach (var item in grid.Items.Where(i => ShownInWindow(i, bagWindow, id)))
        {
            if (player.InventoryWindows.Lifted(Simulation.Items.ItemOwner.Of(lead.Id), item.Index)) continue;
            if (controls.FirstOrDefault(c => c.Name == item.Section) is not { } slot) continue;

            var area = slot.Bounds;
            if (item.Section == gridSection && columns > 0 && rows > 0)
            {
                area = new(area.X + item.X * area.Width / columns, area.Y + item.Y * area.Height / rows,
                    item.Width * area.Width / columns, item.Height * area.Height / rows);
            }
            else
            {
                area = new(area.X + item.X * player.InventoryCell, area.Y + item.Y * player.InventoryCellHeight,
                    item.Width * player.InventoryCell, item.Height * player.InventoryCellHeight);
            }

            // The name carries the character: the loot window's cells would otherwise take over the same names' tooltips in the player's window.
            string name = $"inventory-item-{lead.Id}-{item.Index}";
            var tip = TooltipRuntime.ItemTip.Of(item, player.TradeWindows.SellTip(lead.Id, item.Index))
                with { Owner = Simulation.Items.ItemOwner.Of(lead.Id), Index = item.Index };
            var clip = slot.Bounds.Intersect(slot.Clip ?? slot.Bounds);
            player.ItemCells.AddItemCell(controls, name, area, item.Record, item.Material, item.Name, item.Quantity, tip, "InventoryItem",
                item.Index, clip, charge: item.Charge, colour: item.Colour, rotated: item.Rotated, playerFaction: lead.IsPlayer,
                dyeEnabled: item.DyeEnabled);
        }

        if (id is "inventory" or "limbs" && player.IsViewers(lead))
            player.InventoryLayout.AddSlotVisibilityToggles(controls, lead);
    }

    /// <summary>
    /// Whether an item shows in a window: a bag window its backpack's contents, the limbs window the limb slots, the others the rest.
    /// </summary>
    static bool ShownInWindow(InventoryItemView i, bool bagWindow, string id) =>
        bagWindow ? i.Section == "backpack_content"
        : id == "limbs" ? i.Section.EndsWith("_replace", StringComparison.Ordinal)
        : i.Section != "backpack_content";
}
