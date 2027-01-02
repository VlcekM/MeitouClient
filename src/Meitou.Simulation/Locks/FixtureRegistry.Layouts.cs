using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Locks;

/// <summary>
/// Town buildings laid out with other layout names than the boot gave them (docs/game/factions-squads-towns.md "Town residents", Layouts): a town
/// override houses its residents afresh, and a loaded save's building states name the layouts the original furnished them with. Each such building
/// replaces the boot's in its town (<see cref="PopulationData.Relay"/>) and is published with <see cref="Ruins"/>, whose placement carries the names,
/// so the host draws, paths and lights it so.
/// </summary>
public sealed partial class FixtureRegistry
{
    /// <summary>
    /// A loaded save's layouts: every town building whose saved state names its interior layout takes the saved interior and exterior names (the
    /// original's furniture was generated from them). When a building no human faction owns in a saved zone has no saved interior layout name (e.g. a save whose
    /// zone file lacked its building state), falls back to the layout of a saved resident platoon whose <c>homebuilding</c> names it. Before the
    /// replaced towns' own zones are laid out (<see cref="ApplyTownRuins(World, PopulationData, int)"/>).
    /// </summary>
    public void LayoutsFromSave(World world, PopulationData data, SaveGame? save = null, SaveHandles? handles = null)
    {
        if (Saved is null) return;

        var resident = save is not null && handles is not null ? ResidentLayouts(save, handles, data) : null;
        foreach (var site in data.Sites)
        {
            foreach (var booted in site.Buildings.ToList())
            {
                var saved = Saved.GetValueOrDefault(booted.Key);
                var b = saved is null ? booted : FurnishFromSave(world, data, site.Index, booted, saved);
                if (saved is not null && saved.Strings.TryGetValue(ResidentRuins.InteriorKey, out string? interior))
                {
                    // The level editor's own copy of the saved layout stays: the save names it by the layout it was made from.
                    string exterior = saved.Strings.GetValueOrDefault(ResidentRuins.ExteriorKey, "");
                    Relay(world, data, site.Index, b, EditedLayouts.Kept(b.LayoutName(exterior: false), interior),
                        EditedLayouts.Kept(b.LayoutName(exterior: true), exterior));
                }
                else if (resident is not null && world.SavedZones.Contains(b.Zone) && !HumanOwned(data, site.Index, b, world)
                    && TryResidentLayout(resident, b, out var fallback) && b.InteriorLayouts.Contains(fallback.Interior))
                    Relay(world, data, site.Index, b, fallback.Interior, fallback.Exterior);
            }
        }
    }

    /// <summary>
    /// A taken-over building takes the furniture of the faction its saved state names (<see cref="FurnitureOwnerKey"/>), before its contents,
    /// locks and beds are placed.
    /// </summary>
    TownBuilding FurnishFromSave(World world, PopulationData data, int site, TownBuilding b, FcsRecord saved)
    {
        if (saved.Strings.GetValueOrDefault(FurnitureOwnerKey) is not { Length: > 0 } owner) return b;

        var furnished = data.Refurnish(site, b, owner);
        if (!ReferenceEquals(furnished, b)) Publish(world, data, site, b, furnished);
        return furnished;
    }

    /// <summary>
    /// The signature before <c>save</c> and <c>handles</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void LayoutsFromSave(World world, PopulationData data) => LayoutsFromSave(world, data, null, null);

    /// <summary>
    /// Resident templates' layout names indexed by building key and by level handle, for <see cref="LayoutsFromSave"/>.
    /// </summary>
    internal sealed record ResidentLayoutMap(
        Dictionary<string, (string Interior, string Exterior)> ByKey,
        Dictionary<(ZoneCoordinate Zone, int Slot, int Serial), (string Interior, string Exterior)> ByHandle);

    /// <summary>
    /// Interior and exterior layout names of each saved resident platoon's template, indexed by building key (when the save holds the building state)
    /// and by level handle <c>(zone, slot, serial)</c>. Only templates with a non-empty <c>layout interior</c> are entered, so a housemate guard squad
    /// does not shadow its home's shop or bar layout.
    /// </summary>
    internal static ResidentLayoutMap ResidentLayouts(SaveGame save, SaveHandles handles, PopulationData data)
    {
        var byKey = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        var byHandle = new Dictionary<(ZoneCoordinate, int, int), (string, string)>();
        foreach (var platoon in save.Platoons)
        {
            if (!platoon.Record.Bools.GetValueOrDefault("is resident")) continue;

            string templateId = platoon.Record.Strings.GetValueOrDefault(ResidentRuins.SquadTemplateKey, "");
            if (templateId.Length == 0 || data.Db.Find(templateId) is not { } rec || !ResidentHomes.IsTemplate(rec)) continue;

            var t = SquadTemplate.From(rec);
            if (t.LayoutInterior.Length == 0) continue;

            var h = Hand.Read(platoon.Record, "homebuilding");
            if (h.IsNull || h.Type != (int)FcsRecordType.Building) continue;

            int c = h.C - 1;
            var zone = new ZoneCoordinate(c % WorldLayout.ZoneCount, c / WorldLayout.ZoneCount);
            if (handles.Building(h) is { } state && state.StringId.EndsWith("-S23", StringComparison.Ordinal))
                byKey.TryAdd($"{zone.X}.{zone.Y}:{state.StringId[..^4]}", (t.LayoutInterior, t.LayoutExterior));
            else byHandle.TryAdd((zone, h.I, h.S), (t.LayoutInterior, t.LayoutExterior));
        }

        return new(byKey, byHandle);
    }

    /// <summary>
    /// Looks up <paramref name="b"/> in <paramref name="resident"/> by key, else by its level handle.
    /// </summary>
    internal static bool TryResidentLayout(ResidentLayoutMap resident, TownBuilding b, out (string Interior, string Exterior) layout) =>
        resident.ByKey.TryGetValue(b.Key, out layout) || resident.ByHandle.TryGetValue((b.Zone, b.HandleSlot, b.HandleSerial), out layout);

    /// <summary>
    /// Houses town <paramref name="site"/>'s residents afresh in its buildings <paramref name="keys"/> (a town override houses the replacement's
    /// residents): a home takes its template's layouts and naming; any other building its level files' naming (<see cref="TownBuilding.LevelNaming"/>)
    /// and, unless it stands furnished, their layouts (<see cref="TownBuilding.LevelLayouts"/>): housing leaves the furniture of a building no
    /// template takes, so a former home keeps its own (docs/game/factions-squads-towns.md "Town overrides").
    /// </summary>
    void RelayTown(World world, PopulationData data, int site, IReadOnlySet<string> keys, IReadOnlySet<string>? extraExcluded = null)
    {
        var town = data.Sites[site];
        var homes = HomesIn(world, data, site, town.Buildings, extraExcluded);
        foreach (var b in town.Buildings.ToList())
        {
            if (!keys.Contains(b.Key)) continue;
            if (homes.TryGetValue(b.Key, out var t))
                Relay(world, data, site, b, t.LayoutInterior, t.LayoutExterior, ResidentRuins.Naming(t, b.LevelNaming));
            else if (b.Furnished && !IsDestroyed(b))
                Relay(world, data, site, b, b.LayoutName(exterior: false), b.LayoutName(exterior: true), b.LevelNaming);
            else Relay(world, data, site, b, b.LevelLayouts.Interior, b.LevelLayouts.Exterior, b.LevelNaming);
        }
    }

    /// <summary>
    /// The templates town <paramref name="site"/>'s residents are housed by in <paramref name="buildings"/>, by building key
    /// (<see cref="ResidentRuins"/>): none in a human faction's building or any key in <paramref name="extraExcluded"/>.
    /// </summary>
    internal static Dictionary<string, SquadTemplate> HomesIn(World world, PopulationData data, int site, IReadOnlyList<TownBuilding> buildings,
        IReadOnlySet<string>? extraExcluded = null)
    {
        int factionIndex = data.FactionOfSite(site);
        var faction = factionIndex >= 0 ? data.FactionRecord(factionIndex) : null;
        string? playerId = data.PlayerFaction >= 0 ? data.FactionRecord(data.PlayerFaction).Id : null;
        int player = data.PlayerFactionOf(world);
        var excluded = data.PlayerOwnedIn(world, site);
        if (extraExcluded is { Count: > 0 }) excluded.UnionWith(extraExcluded);

        return ResidentRuins.HomeTemplates(data.Db, data.Sites[site].Town, faction, buildings, playerId, excluded,
            data.ResidentAdmit(site, player));
    }

    /// <summary>
    /// Lays one building out afresh: its town takes the new one, the published list has it, a registered town's item slots follow, and a standing
    /// one's room and lamps. A registered town's fixtures follow when it is registered again (<see cref="TownReplaced"/>). A building only renamed
    /// (<paramref name="naming"/>) keeps the rest.
    /// </summary>
    void Relay(World world, PopulationData data, int site, TownBuilding b, string interior, string exterior, BuildingNaming? naming = null)
    {
        var relaid = data.Relay(site, b, interior, exterior, naming);
        if (relaid.LayoutName(exterior: false) == b.LayoutName(exterior: false) && relaid.LayoutName(exterior: true) == b.LayoutName(exterior: true))
            return;

        Publish(world, data, site, b, relaid);
    }

    /// <summary>
    /// A building made again in <paramref name="old"/>'s place: the published list has it, a registered town's item slots follow, and a standing
    /// one's room and lamps.
    /// </summary>
    void Publish(World world, PopulationData data, int site, TownBuilding old, TownBuilding made)
    {
        bool destroyed = IsDestroyed(old);
        _ruins[old.Key] = Listing(made, destroyed);
        RuinsRevision++;
        world.ItemSlots.RelayBuilding(world, data, site, old, made);
        if (!destroyed && _sites.Contains(site) && data.Sight is { } sight) world.Sight.Relay(sight, made);
    }

    /// <summary>
    /// A building laid out afresh: its placement names its layouts (<see cref="TownBuildings.Relay"/>).
    /// </summary>
    static bool Relaid(TownBuilding b) => b.Resolved?.Placement.InteriorLayout is not null;

    /// <summary>
    /// Writes a building's layout names into its saved record when it was laid out afresh and has an interior: the original's state save writes
    /// them from the interior object, ruin or not, and a building without one has none (<c>FUN_1405547f0</c>). A layout edited in the level editor
    /// and not saved goes by the name of the one it was made from, which the original finds too.
    /// </summary>
    static void WriteLayouts(TownBuilding b, Data.Fcs.FcsRecord state)
    {
        if (!b.HasInterior || b.Resolved?.Placement is not { InteriorLayout: { } interior } placement) return;
        state.Strings[ResidentRuins.InteriorKey] = EditedLayouts.BaseName(interior);
        state.Strings[ResidentRuins.ExteriorKey] = EditedLayouts.BaseName(placement.ExteriorLayout ?? "");
    }
}