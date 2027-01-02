using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui;

/// <summary>
/// The overview's Plots tab in the faithful UI, and the shared formatting/action helpers used by both <see cref="PlotsTab"/> and
/// <see cref="Hud.OverviewPlotsTab"/> to inspect and manage owned outposts, town houses, outpost plots, house leases, and inn rentals from a
/// distance (issue #3178).
/// </summary>
sealed class PlotsTab(PlayerInterface player)
{
    #region Tab & Constants

    /// <summary>
    /// The Plots tab's index in the overview's tabs: immediately after <see cref="MarketTab.Index"/>.
    /// </summary>
    internal const int Index = MarketTab.Index + 1;

    /// <summary>
    /// The tab's widget name in the overview layout.
    /// </summary>
    const string TabName = "PlotsTab";

    /// <summary>
    /// The left and right panels inside the faithful Plots tab.
    /// </summary>
    const string ListPanel = "PlotsListPanel", DetailPanel = "PlotsDetailPanel";

    /// <summary>
    /// Action prefixes for faithful Plots tab buttons.
    /// </summary>
    const string SelectPrefix = "plots:select:";
    const string RenameAction = "plots:rename";
    const string CycleAccessAction = "plots:access";
    const string TogglePublicAction = "plots:public";
    const string ShowAction = "plots:show";
    const string MapAction = "plots:map";
    const string SellAction = "plots:sell";

    /// <summary>
    /// Confirm a quoted city sale or a free return of a plot to a player town.
    /// </summary>
    const string ReturnAction = "plots:return";

    const string RentOutAction = "plots:rent-out";
    const string UnlistAction = "plots:unlist";
    const string EndLeaseAction = "plots:end-lease";


    /// <summary>
    /// Open or close the faction ledger.
    /// </summary>
    const string LedgerAction = "plots:ledger";

    /// <summary>
    /// Page through the retained transaction history.
    /// </summary>
    const string OlderAction = "plots:older", NewerAction = "plots:newer";

    /// <summary>
    /// A negative page shows the property inspector.
    /// </summary>
    int _ledgerPage = -1;

    /// <summary>
    /// Currently selected property key in the faithful UI.
    /// </summary>
    string _selectedKey = "";

    /// <summary>
    /// Visual tone for a property's status badge.
    /// </summary>
    internal enum StatusTone
    {
        /// <summary>
        /// Calm neutral tone for ordinary owned properties.
        /// </summary>
        Neutral,

        /// <summary>
        /// Positive green tone for active healthy rentals or income leases.
        /// </summary>
        Good,

        /// <summary>
        /// Warm brass tone for market listings or notice states.
        /// </summary>
        Brass,

        /// <summary>
        /// Alert red tone for overdue rent, ending notices, or eminent domain reclaims.
        /// </summary>
        Bad,
    }

    /// <summary>
    /// Binds the faithful Plots tab into the overview layout.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        _ = b;
        AddTab();
    }

    /// <summary>
    /// Appends the Plots tab to <c>TabsMain</c> when missing.
    /// </summary>
    void AddTab()
    {
        var layout = player.FaithfulScreens.Layout("overview");
        if (layout.Find(TabName) is not null || layout.Find("TabsMain") is null) return;

        var tab = MyGuiTemplates.Expand(new MyGuiLayout(layout.Version, [TabItem()]), player.UiResources).Roots[0];

        MyGuiWidget Put(MyGuiWidget w) => w.Name == "TabsMain"
            ? w with { Children = [.. w.Children, tab] }
            : w with { Children = [.. w.Children.Select(Put)] };

        player.FaithfulScreens.Replace("overview", layout with { Roots = [.. layout.Roots.Select(Put)] });
    }

    /// <summary>
    /// Builds the faithful tab widget with side-by-side property list and detail panels.
    /// </summary>
    static MyGuiWidget TabItem()
    {
        var properties = new Dictionary<string, string> { ["Caption"] = "PLOTS" };
        var place = new UiRect(0, 0.0501433f, 1, 0.948424f);
        return Widget("TabItem", TabName, "", "Stretch", place, properties, [Frame(ListPanel, 0), Frame(DetailPanel, 0.51f)]);
    }

    /// <summary>
    /// Creates a half-width framed panel at <paramref name="x"/>.
    /// </summary>
    static MyGuiWidget Frame(string panel, float x)
    {
        var inner = Widget("Widget", panel, "PanelEmpty", "Stretch", new(0.02f, 0.0146789f, 0.95f, 0.965138f), new(), []);
        return Widget("Widget", "", "Kenshi_GenericTextBoxSkin", "Stretch", new(x, 0.0120846f, 0.49f, 0.983384f), new(), [inner]);
    }

    /// <summary>
    /// Helper creating a fractional MyGUI widget definition.
    /// </summary>
    static MyGuiWidget Widget(string type, string name, string skin, string align, UiRect position, Dictionary<string, string> properties,
        IReadOnlyList<MyGuiWidget> children) =>
        new(type, name, skin, "", align, position, true, properties, new Dictionary<string, string>(), children);

    #endregion

    #region Faithful Content & Actions

    /// <summary>
    /// The faithful detail frame is fixed height. Reserve room for totals and navigation and keep both parts of a sale on the same page.
    /// </summary>
    void AddLedger(List<UiControl> controls, WorldSnapshot snapshot, float row)
    {
        if (controls.FirstOrDefault(c => c.Name == DetailPanel) is not { } host) return;

        var rows = snapshot.PropertyLedger;
        int perPage = Math.Max(1, ((int)(host.Bounds.Height * 0.96f / row) - 6) / 3);
        var estimate = new UpkeepEstimate(snapshot);
        int assessments = Math.Max(1, (estimate.Properties.Length + perPage - 1) / perPage);
        int pages = assessments + Math.Max(1, (rows.Count + perPage - 1) / perPage);
        _ledgerPage = Math.Clamp(_ledgerPage, 0, pages - 1);
        var lines = new List<PlayerInterface.HudLine>
        {
            new(Loc.Tr("Fee ledger"), string.Create(CultureInfo.InvariantCulture, $"{_ledgerPage + 1}/{pages}")),
        };

        if (_ledgerPage > 0) lines.Add(new("", Loc.Tr("Previous"), Action: NewerAction, ButtonWidth: 0.95f));
        if (_ledgerPage + 1 < pages) lines.Add(new("", Loc.Tr("Next"), Action: OlderAction, ButtonWidth: 0.95f));

        if (_ledgerPage < assessments) AddAssessments(lines, estimate, _ledgerPage * perPage, perPage);
        else AddTransactions(lines, rows, (_ledgerPage - assessments) * perPage, perPage);

        AddLines(controls, DetailPanel, lines, row);
    }

    /// <summary>
    /// Keep a house's name, location and both figures together across page breaks.
    /// </summary>
    static void AddAssessments(List<PlayerInterface.HudLine> lines, UpkeepEstimate estimate, int start, int count)
    {
        lines.Add(new(Loc.Tr("Property upkeep"), estimate.Rate, Tooltip: estimate.OutpostRule));
        lines.Add(new(Loc.Tr("Assessed value"), Loc.Tr("c.{1,num}", estimate.Total)));
        lines.Add(new(Loc.Tr("Est. daily upkeep"), estimate.DailyTotal));

        if (estimate.Properties.Length == 0) lines.Add(new(Loc.Tr("No properties subject to upkeep"), ""));

        foreach (var house in estimate.Properties.Skip(start).Take(count))
        {
            lines.Add(new(house.Name, UpkeepEstimate.Location(house), PlayerInterface.GreyColour));
            lines.Add(new(Loc.Tr("Value or tier"), UpkeepEstimate.Basis(house)));
            lines.Add(new(Loc.Tr("Est. daily upkeep"), estimate.Daily(house)));
        }
    }

    /// <summary>
    /// Past settlements follow the current estimate.
    /// </summary>
    static void AddTransactions(List<PlayerInterface.HudLine> lines, IReadOnlyList<Data.Save.PropertyTransaction> rows, int start, int count)
    {
        if (rows.Count == 0)
        {
            lines.Add(new(Loc.Tr("No transactions yet"), ""));
            return;
        }

        foreach (var (label, cats) in PropertyReceipts.Totals(rows)) lines.Add(CashLine(label, cats));

        foreach (var item in rows.Skip(start).Take(count))
        {
            lines.Add(new(PropertyReceipts.Time(item), item.Name, PlayerInterface.GreyColour));
            lines.Add(CashLine(PropertyReceipts.Label(item), item.Amount));
            if (item.Withheld > 0) lines.Add(CashLine(PropertyReceipts.Charge(item), -item.Withheld));
        }
    }

    /// <summary>
    /// Signed amount and direction colour for a faithful ledger line.
    /// </summary>
    static PlayerInterface.HudLine CashLine(string label, decimal cats) =>
        new(label, PropertyReceipts.Amount(cats), PlayerInterface.MainColour, cats < 0 ? PlayerInterface.BadBrightColour : PlayerInterface.GoodColour);


    /// <summary>
    /// Populates the faithful Plots tab panels when selected.
    /// </summary>
    internal void AddContent(List<UiControl> controls)
    {
        if (player.FaithfulScreens.GetTab("overview", "TabsMain") != Index) return;

        var snapshot = player.Session.CurrentSnapshot;
        var properties = snapshot.FactionProperties;
        var selected = KeepSelected(properties);
        float row = 26 * player.UiScale;

        var summary = Summarize(snapshot);
        bool clans = ClansMode(player, snapshot);
        AddLines(controls, ListPanel, BuildListLines(properties, selected, summary, clans), row);
        if (_ledgerPage >= 0 && clans) AddLedger(controls, snapshot, row);
        else AddLines(controls, DetailPanel, BuildDetailLines(snapshot, selected, summary.Raids), row);
    }

    /// <summary>
    /// Handles a faithful UI click on a Plots tab button.
    /// </summary>
    internal bool Action(MyGuiEvent e)
    {
        if (e.Action is LedgerAction or OlderAction or NewerAction)
        {
            _ledgerPage = e.Action switch
            {
                OlderAction => _ledgerPage + 1,
                NewerAction => Math.Max(0, _ledgerPage - 1),
                _ => _ledgerPage < 0 ? 0 : -1,
            };
            player.InterfaceSounds.Sound("General_Click");
            return true;
        }

        if (e.Action.StartsWith(SelectPrefix, StringComparison.Ordinal))
        {
            _ledgerPage = -1;
            _selectedKey = e.Action[SelectPrefix.Length..];
            player.InterfaceSounds.Sound("General_Click");
            return true;
        }

        var snapshot = player.Session.CurrentSnapshot;
        if (FindByKey(snapshot.FactionProperties, _selectedKey) is not { } entry) return false;

        switch (e.Action)
        {
            case ReturnAction:
                ConfirmReturn(player, entry);
                return true;
            case RenameAction:
                AskRename(player, entry);
                return true;
            case TogglePublicAction:
                ToggleOutpostPublic(player, entry);
                return true;
            case CycleAccessAction:
                CycleAccess(player, entry);
                return true;
            case ShowAction:
                FocusCamera(player, entry);
                return true;
            case MapAction:
                FocusMap(player, entry);
                return true;
            case SellAction:
                AskSell(player, entry);
                return true;
            case RentOutAction:
                AskRentOut(player, entry);
                return true;
            case UnlistAction:
                Unlist(player, entry);
                return true;
            case EndLeaseAction:
                ConfirmEndRent(player, entry);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Builds the list lines for the left faithful panel.
    /// </summary>
    List<PlayerInterface.HudLine> BuildListLines(IReadOnlyList<FactionPropertyEntry> properties,
        FactionPropertyEntry? selected, Summary summary, bool clans)
    {
        var lines = new List<PlayerInterface.HudLine>
        {
            new("---" + Loc.Tr("Properties") + "---", "", PlayerInterface.GreyColour),
            new(Loc.Tr("Owned"), summary.OwnedCount.ToString(CultureInfo.InvariantCulture)),
        };

        if (clans)
        {
            lines.Add(new(Loc.Tr("Rented"), summary.RentedCount.ToString(CultureInfo.InvariantCulture)));
            if (summary.Raids is { } raids)
            {
                lines.Add(new(Loc.Tr("Outposts"), raids.Count.ToString(CultureInfo.InvariantCulture)));
                lines.Add(new(PlotRaids.Label, raids.Range, Tooltip: raids.Hint));
            }

            lines.Add(new("", Loc.Tr("Fee ledger"), Action: LedgerAction, ButtonWidth: 0.95f) { Switched = _ledgerPage >= 0 });

            if (summary.DailyRentOut > 0)
            {
                string rentCol = summary.OverdueCount > 0 ? PlayerInterface.BadBrightColour : PlayerInterface.MainColour;
                lines.Add(new(Loc.Tr("Rent / day"), Loc.Tr("c.{1,num}/d", summary.DailyRentOut), PlayerInterface.MainColour, rentCol));
            }

            if (summary.DailyIncome > 0)
            {
                lines.Add(new(Loc.Tr("Income / day"), Loc.Tr("+c.{1,num}/d", summary.DailyIncome),
                    PlayerInterface.MainColour, PlayerInterface.GoodColour));
            }
        }
        else
        {
            lines.Add(new(Loc.Tr("Outposts"), summary.OutpostCount.ToString(CultureInfo.InvariantCulture)));
            lines.Add(new(Loc.Tr("Houses"), summary.HouseCount.ToString(CultureInfo.InvariantCulture)));
        }

        if (properties.Count == 0)
        {
            string hint = clans
                ? Loc.Tr("Buy a town house, build an outpost, or rent a property from the Market tab or an inn to manage it here.")
                : Loc.Tr("Buy a town house or build an outpost to manage it here.");
            lines.Add(new(Loc.Tr("No properties yet"), "", PlayerInterface.GreyColour));
            lines.Add(new(hint, "", PlayerInterface.GreyColour));
            return lines;
        }

        AddPropertyRows(lines, properties, selected);
        return lines;
    }

    /// <summary>
    /// Add each selectable property with its lease or ownership status.
    /// </summary>
    void AddPropertyRows(List<PlayerInterface.HudLine> lines, IReadOnlyList<FactionPropertyEntry> properties, FactionPropertyEntry? selected)
    {
        string selectedKey = selected is not null ? KeyOf(selected) : "";
        for (int i = 0; i < properties.Count; i++)
        {
            var entry = properties[i];
            var (status, tone) = StatusBadge(entry);
            string colour = tone switch
            {
                StatusTone.Bad => PlayerInterface.BadBrightColour,
                StatusTone.Good => PlayerInterface.GoodColour,
                _ => PlayerInterface.MainColour,
            };
            string key = KeyOf(entry);
            string label = entry.LocationName.Length > 0 && entry.Kind != FactionPropertyKind.Outpost
                ? entry.Name + " · " + entry.LocationName
                : entry.Name;
            if (entry.Role is FactionPropertyRole.Rented or FactionPropertyRole.RentedOut && entry.OtherFaction >= 0)
                label += " (" + (player.ShownFactionName(entry.OtherFaction) ?? "") + ")";

            lines.Add(new(label, status, PlayerInterface.MainColour, colour, Action: SelectPrefix + key, ButtonWidth: 0.30f)
            {
                Switched = key == selectedKey,
            });
        }
    }

    /// <summary>
    /// Shared daily cash movements for the two property detail panels. Rental rates are shown separately in Lease.
    /// </summary>
    internal static IEnumerable<(string Label, string Value)> FinanceRows(FactionPropertyEntry entry)
    {
        if (entry.Finances is not { } a) yield break;

        yield return (Loc.Tr("Finances today"), "");
        if (a.PropertyPaid > 0) yield return (Loc.Tr("Property upkeep"), Loc.Tr("c.{1,num}", a.PropertyPaid));
        if (a.BuildingPaid > 0) yield return (Loc.Tr("Building upkeep"), Loc.Tr("c.{1,num}", a.BuildingPaid));
        if (a.Sales > 0) yield return (Loc.Tr("Gross sales"), Loc.Tr("c.{1,num}", a.Sales));
        if (a.Fees > 0) yield return (Loc.Tr("Shop fees"), Loc.Tr("c.{1,num}", a.Fees));
        if (a.TaxPaid > 0) yield return (Loc.Tr("Sales tax paid"), Loc.Tr("c.{1,num}", a.TaxPaid));
        if (a.Sales > 0) yield return (Loc.Tr("Shop proceeds"), Loc.Tr("c.{1,num}", a.Proceeds));
        if (a.TaxReceived > 0) yield return (Loc.Tr("Tax income"), Loc.Tr("c.{1,num}", a.TaxReceived));
    }

    /// <summary>
    /// Builds the detail and remote action lines for the right faithful panel.
    /// </summary>
    List<PlayerInterface.HudLine> BuildDetailLines(WorldSnapshot snapshot, FactionPropertyEntry? entry, PlotRaids? raids)
    {
        var lines = new List<PlayerInterface.HudLine>
        {
            new("---" + Loc.Tr("Details") + "---", "", PlayerInterface.GreyColour),
        };
        if (entry is null)
        {
            lines.Add(new(Loc.Tr("Select a property to view details and manage it remotely."), "", PlayerInterface.GreyColour));
            return lines;
        }

        AddPropertyDetails(lines, entry, raids, snapshot);
        AddLeaseDetails(lines, entry);
        AddPropertyActions(lines, snapshot, entry);
        return lines;
    }

    /// <summary>
    /// The selected property's location, condition, outpost figures and daily finances.
    /// </summary>
    static void AddPropertyDetails(List<PlayerInterface.HudLine> lines, FactionPropertyEntry entry, PlotRaids? raids, WorldSnapshot snapshot)
    {
        var (status, tone) = StatusBadge(entry);
        string statusCol = tone switch
        {
            StatusTone.Bad => PlayerInterface.BadBrightColour,
            StatusTone.Good => PlayerInterface.GoodColour,
            _ => PlayerInterface.MainColour,
        };
        lines.Add(new(entry.Name, status, PlayerInterface.MainColour, statusCol));
        lines.Add(new(Loc.Tr("Type"), TypeLabel(entry.Kind)));
        if (entry.LocationName.Length > 0) lines.Add(new(Loc.Tr("Location"), entry.LocationName));
        if (HasPosition(entry)) lines.Add(new(Loc.Tr("Coordinates"), FormatCoords(entry.Position)));
        lines.Add(new(Loc.Tr("Condition"), ConditionLabel(entry)));
        if (entry.Kind == FactionPropertyKind.Outpost)
        {
            lines.Add(new(Loc.Tr("Tier {1}", entry.TownLevel),
                Loc.Tr("{1,num}/{2,num}", (int)entry.PowerGenerated, (int)entry.PowerDemand)));

            if (raids is { } clan) lines.Add(new(PlotRaids.Label, clan.AtTier(entry.TownLevel), Tooltip: clan.Hint));
            if (snapshot.Rules.OutpostUpkeep is not null)
                lines.Add(new(Loc.Tr("Est. daily upkeep"), Loc.Tr("c.{1,num}", UpkeepEstimate.OutpostDaily(snapshot, entry))));
        }

        if (entry.SubCount > 0)
        {
            string subLabel = entry.Kind switch
            {
                FactionPropertyKind.Outpost => Loc.Tr("Sub-buildings"),
                FactionPropertyKind.InnUnit => Loc.Tr("Linked chests"),
                _ => Loc.Tr("Furniture"),
            };
            lines.Add(new(subLabel, entry.SubCount.ToString(CultureInfo.InvariantCulture)));
        }

        foreach (var (label, value) in FinanceRows(entry)) lines.Add(new(label, value));

        if (entry.ReclaimHoursLeft >= 0)
        {
            int left = (int)Math.Ceiling(entry.ReclaimHoursLeft);
            lines.Add(new(Loc.Tr("Reclaim notice"), Loc.Tr("Reclaimed in {1,num} h", left), PlayerInterface.MainColour, PlayerInterface.BadBrightColour));
        }
    }

    /// <summary>
    /// The other party and rent for an active lease, or the asking price of a listing.
    /// </summary>
    void AddLeaseDetails(List<PlayerInterface.HudLine> lines, FactionPropertyEntry entry)
    {
        if (entry.Role is FactionPropertyRole.Rented or FactionPropertyRole.RentedOut)
        {
            lines.Add(new("---" + Loc.Tr("Lease") + "---", "", PlayerInterface.GreyColour));
            string otherLabel = entry.Role == FactionPropertyRole.Rented ? Loc.Tr("Rented from") : Loc.Tr("Rented to");
            string otherName = player.ShownFactionName(entry.OtherFaction) ?? "";
            lines.Add(new(otherLabel, otherName));
            lines.Add(new(Loc.Tr("Daily rent"), Loc.Tr("c.{1,num} a day", entry.RentPerDay)));
            lines.Add(new(Loc.Tr("Billing"), Loc.Tr("Auto-renews daily")));
            AddLeaseTimingLine(lines, entry);
        }
        else if (entry.IsListed)
        {
            string kind = entry.ListedForRent ? Loc.Tr("For rent") : Loc.Tr("For sale");
            string price = entry.ListedForRent ? Loc.Tr("c.{1,num} a day", entry.ListedPrice) : Loc.Tr("c.{1,num}", entry.ListedPrice);
            lines.Add(new(Loc.Tr("Market listing"), kind + ": " + price));
        }
    }

    /// <summary>
    /// The actions available remotely for the selected property.
    /// </summary>
    void AddPropertyActions(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, FactionPropertyEntry entry)
    {
        lines.Add(new("---" + Loc.Tr("Actions") + "---", "", PlayerInterface.GreyColour));
        if (CanReturn(snapshot, entry)) lines.Add(new("", ReturnLabel(entry), Action: ReturnAction));

        if (entry.CanManageAccess)
        {
            if (entry.Kind == FactionPropertyKind.Outpost)
            {
                lines.Add(new(Loc.Tr("Open to public"), entry.Public ? Loc.Tr("Public") : Loc.Tr("Private"),
                    Action: TogglePublicAction, ButtonWidth: 0.36f) { Switched = entry.Public });
            }
            else if (ClansMode(player, snapshot))
            {
                lines.Add(new(Loc.Tr("Access"), BuildingSelection.AccessTierLabel(entry.EntryAccess),
                    Action: CycleAccessAction, ButtonWidth: 0.36f));
            }
            else
            {
                bool isPublic = entry.EntryAccess == AccessTier.Public;
                lines.Add(new(Loc.Tr("Open to public"), isPublic ? Loc.Tr("Public") : Loc.Tr("Private"),
                    Action: CycleAccessAction, ButtonWidth: 0.36f) { Switched = isPublic });
            }
        }


        if (entry.CanRename) lines.Add(new("", Loc.Tr("Rename"), Action: RenameAction, ButtonWidth: 0.45f));
        if (HasPosition(entry) && player.Session.Camera.InRange(entry.Position))
            lines.Add(new("", Loc.Tr("Show"), Action: ShowAction, ButtonWidth: 0.45f));
        if (HasPosition(entry)) lines.Add(new("", Loc.Tr("Map"), Action: MapAction, ButtonWidth: 0.45f));

        if (CanShowMarketActions(snapshot, entry))
        {
            if (entry.IsListed)
            {
                lines.Add(new(Loc.Tr("Market listing"), Loc.Tr("Unlist"), PlayerInterface.MainColour, PlayerInterface.BadBrightColour,
                    Action: UnlistAction, ButtonWidth: 0.40f));
            }
            else
            {
                if (ClanSection.LeadsFaction(snapshot))
                    lines.Add(new("", Loc.Tr("Sell"), Action: SellAction, ButtonWidth: 0.45f));
                if (snapshot.Rules.Landlords)
                    lines.Add(new("", Loc.Tr("Rent out"), Action: RentOutAction, ButtonWidth: 0.45f));
            }
        }

        if (CanEndLease(entry))
        {
            string endLabel = entry.Role == FactionPropertyRole.Rented ? Loc.Tr("End renting") : Loc.Tr("End lease");
            lines.Add(new(Loc.Tr("Lease:"), endLabel, PlayerInterface.MainColour, PlayerInterface.BadBrightColour,
                Action: EndLeaseAction, ButtonWidth: 0.45f));
        }
        else if (entry.Role == FactionPropertyRole.RentedOut && entry.EndsIn >= 0)
        {
            int left = (int)Math.Ceiling(entry.EndsIn);
            lines.Add(new(Loc.Tr("Ending in {1,num} h on your notice.", left), "", PlayerInterface.BadBrightColour));
        }
    }

    /// <summary>
    /// Appends the due / overdue / ending line for an active lease.
    /// </summary>
    static void AddLeaseTimingLine(List<PlayerInterface.HudLine> lines, FactionPropertyEntry entry)
    {
        if (entry.EndsIn >= 0)
        {
            int left = (int)Math.Ceiling(entry.EndsIn);
            lines.Add(new(Loc.Tr("Ending in"), Loc.Tr("{1,num} h", left), PlayerInterface.MainColour, PlayerInterface.BadBrightColour));
            return;
        }

        if (entry.HoursToDue <= 0)
            lines.Add(new(Loc.Tr("Next rent due"), Loc.Tr("Overdue (grace period)"), PlayerInterface.MainColour, PlayerInterface.BadBrightColour));
        else
            lines.Add(new(Loc.Tr("Due in"), Loc.Tr("{1,num} h", (int)Math.Ceiling(entry.HoursToDue))));
    }

    /// <summary>
    /// Keeps the selected property valid across snapshot updates, falling back to the first property.
    /// </summary>
    FactionPropertyEntry? KeepSelected(IReadOnlyList<FactionPropertyEntry> properties)
    {
        if (FindByKey(properties, _selectedKey) is { } found) return found;
        if (properties.Count == 0)
        {
            _selectedKey = "";
            return null;
        }

        _selectedKey = KeyOf(properties[0]);
        return properties[0];
    }

    /// <summary>
    /// Adds <paramref name="lines"/> onto panel <paramref name="panel"/>.
    /// </summary>
    void AddLines(List<UiControl> controls, string panel, List<PlayerInterface.HudLine> lines, float row)
    {
        if (controls.FirstOrDefault(c => c.Name == panel) is not { } host || host.Bounds.Width <= 0 || host.Bounds.Height <= 0) return;

        player.AddLines(controls, panel, lines, row, player.StandardPixels, top: 0.03f * host.Bounds.Height);
    }

    #endregion

    #region Shared Helpers & Remote Actions

    /// <summary>
    /// Only faction leaders can accept a current offer.
    /// </summary>
    internal static bool CanReturn(WorldSnapshot snapshot, FactionPropertyEntry entry) =>
        entry.ReturnTerms is not null && ClanSection.LeadsFaction(snapshot);

    /// <summary>
    /// A player-town return never offers money.
    /// </summary>
    internal static string ReturnLabel(FactionPropertyEntry entry) =>
        entry.ReturnTerms is { Town: > 0 } ? Loc.Tr("Return to owner") : Loc.Tr("Sell back to city");

    /// <summary>
    /// Send only the terms the user saw, even if a new snapshot arrives while the confirmation is open.
    /// </summary>
    internal static void ConfirmReturn(PlayerInterface player, FactionPropertyEntry entry)
    {
        if (entry.ReturnTerms is not { } terms || !CanReturn(player.Session.CurrentSnapshot, entry)) return;

        string body = terms.Town == 0
            ? Loc.Tr("Sell {1} back to the city for c.{2,num}? Furniture and stored items go with the house.", entry.Name, terms.Price)
            : Loc.Tr("Are you sure you want to return {1} to the owner of {2} for free? Furniture and stored items go with it.",
                entry.Name, entry.LocationName);
        player.Confirm(entry.Name, body, () =>
        {
            player.Say(new ReturnHouseCommand(entry.Id, terms) { Tick = player.Session.CommandTick });
        }, yes: ReturnLabel(entry), cancel: Loc.Tr("Cancel"));
    }


    /// <summary>
    /// Summary counters displayed across the Plots tab header.
    /// </summary>
    internal readonly record struct Summary(int OwnedCount, int OutpostCount, int HouseCount, int RentedCount, int RentedOutCount,
        long DailyRentOut, long DailyIncome, int OverdueCount, int EndingCount, PlotRaids? Raids);

    /// <summary>
    /// Computes aggregate counts, raid strength and daily rent totals from the unfiltered faction snapshot.
    /// </summary>
    internal static Summary Summarize(WorldSnapshot snapshot)
    {
        var properties = snapshot.FactionProperties;
        int outposts = 0, houses = 0, lowestTier = int.MaxValue, highestTier = 0;
        int owned = 0, rented = 0, rentedOut = 0, overdue = 0, ending = 0;
        long rentOut = 0, income = 0;

        for (int i = 0; i < properties.Count; i++)
        {
            var entry = properties[i];
            if (entry.Kind == FactionPropertyKind.Outpost)
            {
                outposts++;
                lowestTier = Math.Min(lowestTier, entry.TownLevel);
                highestTier = Math.Max(highestTier, entry.TownLevel);
            }
            else if (entry.Kind == FactionPropertyKind.TownHouse)
            {
                houses++;
            }

            switch (entry.Role)
            {
                case FactionPropertyRole.Rented:
                    rented++;
                    rentOut += entry.RentPerDay;
                    if (entry.EndsIn >= 0) ending++;
                    else if (entry.HoursToDue <= 0) overdue++;
                    break;
                case FactionPropertyRole.RentedOut:
                    rentedOut++;
                    income += entry.RentPerDay;
                    if (entry.EndsIn >= 0) ending++;
                    else if (entry.HoursToDue <= 0) overdue++;
                    break;
                default:
                    owned++;
                    break;
            }
        }

        PlotRaids? raids = snapshot.Rules.RaidScaling is { } rule ? new PlotRaids(rule, outposts, lowestTier, highestTier) : null;

        return new Summary(owned, outposts, houses, rented, rentedOut, rentOut, income, overdue, ending, raids);
    }

    /// <summary>
    /// Stable selection key for a property entry.
    /// </summary>
    internal static string KeyOf(FactionPropertyEntry entry) =>
        entry.Kind == FactionPropertyKind.Outpost
            ? "outpost:" + entry.TownNumber.ToString(CultureInfo.InvariantCulture)
            : "bld:" + entry.Id;

    /// <summary>
    /// Finds an entry in <paramref name="properties"/> matching <paramref name="key"/>.
    /// </summary>
    internal static FactionPropertyEntry? FindByKey(IReadOnlyList<FactionPropertyEntry> properties, string key)
    {
        if (key.Length == 0) return null;

        for (int i = 0; i < properties.Count; i++)
        {
            if (KeyOf(properties[i]) == key) return properties[i];
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="entry"/> matches the active filter mode (MP: 0 = All, 1 = Owned, 2 = Rented, 3 = Rented out; SP: 0 = All,
    /// 1 = Outposts, 2 = Houses) and search text.
    /// </summary>
    internal static bool MatchesFilter(FactionPropertyEntry entry, int filterMode, string needle, string otherFactionName, bool onServer)
    {
        if (onServer)
        {
            if (filterMode == 1 && entry.Role != FactionPropertyRole.Owned) return false;
            if (filterMode == 2 && entry.Role != FactionPropertyRole.Rented) return false;
            if (filterMode == 3 && entry.Role != FactionPropertyRole.RentedOut) return false;
        }
        else
        {
            if (filterMode == 1 && entry.Kind != FactionPropertyKind.Outpost) return false;
            if (filterMode == 2 && entry.Kind != FactionPropertyKind.TownHouse) return false;
        }

        if (needle.Length == 0) return true;

        return entry.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || entry.TypeName.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || entry.LocationName.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || (onServer && otherFactionName.Contains(needle, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Localized short type label for a property kind.
    /// </summary>
    internal static string ShortTypeLabel(FactionPropertyKind kind) => kind switch
    {
        FactionPropertyKind.Outpost => Loc.Tr("Outpost"),
        FactionPropertyKind.OutpostPlot => Loc.Tr("Plot"),
        FactionPropertyKind.InnUnit => Loc.Tr("Inn"),
        _ => Loc.Tr("House"),
    };

    /// <summary>
    /// Localized full type label for a property kind.
    /// </summary>
    internal static string TypeLabel(FactionPropertyKind kind) => kind switch
    {
        FactionPropertyKind.Outpost => Loc.Tr("Outpost"),
        FactionPropertyKind.OutpostPlot => Loc.Tr("Outpost plot"),
        FactionPropertyKind.InnUnit => Loc.Tr("Inn unit"),
        _ => Loc.Tr("Town house"),
    };

    /// <summary>
    /// Localized status badge label and visual tone for <paramref name="entry"/>.
    /// </summary>
    internal static (string Label, StatusTone Tone) StatusBadge(FactionPropertyEntry entry)
    {
        if (entry.ReclaimHoursLeft >= 0) return (Loc.Tr("Reclaiming"), StatusTone.Bad);
        if (entry.EndsIn >= 0) return (Loc.Tr("Ending"), StatusTone.Bad);
        if (entry.Role is FactionPropertyRole.Rented or FactionPropertyRole.RentedOut && entry.HoursToDue <= 0)
            return (Loc.Tr("Overdue"), StatusTone.Bad);
        if (entry.Role == FactionPropertyRole.Rented) return (Loc.Tr("Rented"), StatusTone.Brass);
        if (entry.Role == FactionPropertyRole.RentedOut) return (Loc.Tr("Rented out"), StatusTone.Good);
        if (entry.IsListed) return (Loc.Tr("Listed"), StatusTone.Brass);
        return (Loc.Tr("Owned"), StatusTone.Neutral);
    }

    /// <summary>
    /// Localized condition text for <paramref name="entry"/>.
    /// </summary>
    internal static string ConditionLabel(FactionPropertyEntry entry) =>
        entry.Destroyed ? Loc.Tr("Ruined")
        : entry.Complete ? Loc.Tr("Complete")
        : Loc.Tr("Under construction");

    /// <summary>
    /// Formats a property's ground coordinates.
    /// </summary>
    internal static string FormatCoords(Vector3 pos) =>
        string.Format(CultureInfo.InvariantCulture, "X {0}, Z {1}", (int)MathF.Round(pos.X), (int)MathF.Round(pos.Z));

    /// <summary>
    /// Whether <paramref name="entry"/> has a usable world position.
    /// </summary>
    internal static bool HasPosition(FactionPropertyEntry entry) => entry.Position != Vector3.Zero;

    /// <summary>
    /// Whether the viewer can press End renting / End lease on <paramref name="entry"/>.
    /// </summary>
    internal static bool CanEndLease(FactionPropertyEntry entry) =>
        entry.Role == FactionPropertyRole.Rented || (entry.Role == FactionPropertyRole.RentedOut && entry.EndsIn < 0);

    /// <summary>
    /// Whether remote market listing buttons (Sell, Rent out, Unlist) apply to <paramref name="entry"/>.
    /// </summary>
    internal static bool CanShowMarketActions(WorldSnapshot snapshot, FactionPropertyEntry entry) =>
        entry.CanListOnMarket && entry.Role == FactionPropertyRole.Owned && ClanTab.Available(snapshot)
        && (entry.IsListed || ClanSection.LeadsFaction(snapshot) || snapshot.Rules.Landlords);

    /// <summary>
    /// Whether the session is running in Clans multiplayer mode (shows renting, fee ledger, market visibility and four-tier access).
    /// </summary>
    internal static bool ClansMode(PlayerInterface player, WorldSnapshot snapshot) =>
        player.Chat.OnServer && snapshot.Viewer.Mode == PlayerMode.FreeClans;

    /// <summary>
    /// Whether outpost ally-building controls apply to <paramref name="entry"/>.
    /// </summary>
    internal static bool ShowOutpostAllyBuild(PlayerInterface player, WorldSnapshot snapshot, FactionPropertyEntry entry) =>
        entry.Kind == FactionPropertyKind.Outpost && ClansMode(player, snapshot);

    /// <summary>
    /// Whether outpost market-visibility controls apply to <paramref name="entry"/>.
    /// </summary>
    internal static bool ShowOutpostTradeVis(PlayerInterface player, WorldSnapshot snapshot, FactionPropertyEntry entry) =>
        entry.Kind == FactionPropertyKind.Outpost && ClansMode(player, snapshot) && !snapshot.Viewer.NoPlayerShops;

    /// <summary>
    /// Opens the remote rename dialog for an outpost or building/plot.
    /// </summary>
    internal static void AskRename(PlayerInterface player, FactionPropertyEntry entry)
    {
        if (!entry.CanRename) return;

        player.InterfaceSounds.Sound("General_Click");
        if (entry.Kind == FactionPropertyKind.Outpost)
        {
            player.PromptText(Loc.Tr("Rename outpost"), Loc.Tr("Enter a new name for this outpost."), Loc.Tr("Outpost name"),
                entry.Name, 64, name =>
                {
                    if (name.Trim().Length > 0)
                        player.Say(new RenameTown(entry.TownNumber, name) { Tick = player.Session.CommandTick });
                }, Loc.Tr("Rename"), Loc.Tr("Cancel"));
            return;
        }

        player.RenameBuildingDialog.Ask(entry.Id, entry.Name);
    }

    /// <summary>
    /// Updates an outpost's Open to public flag remotely.
    /// </summary>
    internal static void ToggleOutpostPublic(PlayerInterface player, FactionPropertyEntry entry)
    {
        if (entry.Kind != FactionPropertyKind.Outpost || !entry.CanManageAccess) return;

        player.InterfaceSounds.Sound("General_Click");
        player.Say(new SetTownPublic(entry.TownNumber, !entry.Public) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Updates a house or plot's four-tier entry access remotely.
    /// </summary>
    internal static void SetAccess(PlayerInterface player, FactionPropertyEntry entry, AccessTier tier)
    {
        if (entry.Kind == FactionPropertyKind.Outpost || !entry.CanManageAccess) return;

        player.InterfaceSounds.Sound("General_Click");
        player.Say(new SetSiteAccessTier(entry.Id, AccessTarget.Entry, tier) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Cycles a house or plot's entry access (four tiers in Clans mode; Public/Private toggle in single player and Co-op).
    /// </summary>
    static void CycleAccess(PlayerInterface player, FactionPropertyEntry entry)
    {
        var next = ClansMode(player, player.Session.CurrentSnapshot)
            ? entry.EntryAccess switch
            {
                AccessTier.Private => AccessTier.Ally,
                AccessTier.Ally => AccessTier.Coalition,
                AccessTier.Coalition => AccessTier.Public,
                _ => AccessTier.Private,
            }
            : entry.EntryAccess == AccessTier.Public ? AccessTier.Private : AccessTier.Public;
        SetAccess(player, entry, next);
    }

    /// <summary>
    /// Updates an outpost's multiplayer market visibility remotely.
    /// </summary>
    internal static void SetTradeVisibility(PlayerInterface player, FactionPropertyEntry entry, OutpostTradeVisibility visibility)
    {
        if (entry.Kind != FactionPropertyKind.Outpost) return;

        player.InterfaceSounds.Sound("General_Click");
        player.Say(new SetTownTradeVisibility(entry.TownNumber, visibility) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Updates an outpost's multiplayer ally building permission remotely.
    /// </summary>
    internal static void SetAllyBuildAccess(PlayerInterface player, FactionPropertyEntry entry, OutpostBuildAccess access)
    {
        if (entry.Kind != FactionPropertyKind.Outpost) return;

        player.InterfaceSounds.Sound("General_Click");
        player.Say(new SetTownAllyBuildAccess(entry.TownNumber, access) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Opens the house-market sell prompt for <paramref name="entry"/>.
    /// </summary>
    internal static void AskSell(PlayerInterface player, FactionPropertyEntry entry)
    {
        if (!entry.CanListOnMarket || entry.IsListed) return;

        player.InterfaceSounds.Sound("General_Click");
        PropertyGifts.AskSell(player, entry.Id);
    }

    /// <summary>
    /// Opens the house-market rent-out prompt for <paramref name="entry"/>.
    /// </summary>
    internal static void AskRentOut(PlayerInterface player, FactionPropertyEntry entry)
    {
        if (!entry.CanListOnMarket || entry.IsListed) return;

        player.InterfaceSounds.Sound("General_Click");
        PropertyGifts.AskRentOut(player, entry.Id);
    }

    /// <summary>
    /// Removes <paramref name="entry"/> from the global house market.
    /// </summary>
    internal static void Unlist(PlayerInterface player, FactionPropertyEntry entry)
    {
        if (!entry.IsListed || entry.Kind == FactionPropertyKind.InnUnit) return;

        player.InterfaceSounds.Sound("General_Click");
        PropertyGifts.UnlistHouse(player, entry.Id);
    }

    /// <summary>
    /// Closes the Overview window and flies the camera to <paramref name="entry"/> when in camera range (selecting the building when it is a
    /// house/plot/unit).
    /// </summary>
    internal static void FocusCamera(PlayerInterface player, FactionPropertyEntry entry)
    {
        if (!HasPosition(entry) || !player.Session.Camera.InRange(entry.Position)) return;

        player.FaithfulScreens.Close("overview");
        if (entry.Kind != FactionPropertyKind.Outpost && player.BuildingSelection.SelectHouse(entry.Id, entry.Position) is { } pos)
        {
            player.FocusPosition(pos);
            return;
        }

        player.FocusPosition(entry.Position);
    }

    /// <summary>
    /// Switches to the World Map tab and centers the map on <paramref name="entry"/>.
    /// </summary>
    internal static void FocusMap(PlayerInterface player, FactionPropertyEntry entry)
    {
        if (!HasPosition(entry)) return;

        player.WorldMap.FocusWorldPosition(entry.Position);
    }

    /// <summary>
    /// Opens a confirmation dialog to end renting (tenant) or give notice to leave (landlord), then sends <see cref="EndLeaseCommand"/> or
    /// <see cref="EndInnLeaseCommand"/> remotely.
    /// </summary>
    internal static void ConfirmEndRent(PlayerInterface player, FactionPropertyEntry entry)
    {
        if (!CanEndLease(entry)) return;

        player.InterfaceSounds.Sound("General_Click");
        bool isTenant = entry.Role == FactionPropertyRole.Rented;
        bool isInn = entry.Kind == FactionPropertyKind.InnUnit;
        string body = isInn
            ? isTenant
                ? Loc.Tr("End the inn lease of {1} now? Rent already paid is not refunded, and items left behind revert to the owner.", entry.Name)
                : Loc.Tr("Give the tenant of {1} notice to leave?", entry.Name)
            : isTenant
                ? Loc.Tr("End renting {1}? It returns to its landlord immediately with everything inside. Rent already paid is not refunded.", entry.Name)
                : Loc.Tr("Give the tenant of {1} notice to leave?", entry.Name);
        string yes = isTenant ? Loc.Tr("End renting") : Loc.Tr("End lease");

        player.Confirm(entry.Name, body, () =>
        {
            if (isInn) player.Say(new EndInnLeaseCommand(entry.Id) { Tick = player.Session.CommandTick });
            else player.Say(new EndLeaseCommand(entry.Id) { Tick = player.Session.CommandTick });
        }, yes: yes, cancel: Loc.Tr("Cancel"));
    }

    #endregion
}
