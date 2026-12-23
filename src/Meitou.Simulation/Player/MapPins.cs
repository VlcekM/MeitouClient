using System.Collections.Concurrent;
using Meitou.Data.Gameplay;

namespace Meitou.Simulation.Player;

/// <summary>
/// Sharing scope of a custom player map pin (<see cref="MapPin"/>).
/// </summary>
public enum MapPinScope : byte
{
    /// <summary>
    /// Visible only to the player who placed the pin.
    /// </summary>
    Private = 0,

    /// <summary>
    /// Visible to everyone in the owner's faction.
    /// </summary>
    Faction = 1,

    /// <summary>
    /// Visible to the owner's faction and all permanent allied player factions.
    /// </summary>
    Allies = 2,

    /// <summary>
    /// Visible to the owner's faction, permanent allies, and temporary coalition mates.
    /// </summary>
    Coalition = 3,
}

/// <summary>
/// A custom user-placed map marker replicated per seat according to its <see cref="Scope"/>.
/// </summary>
/// <param name="Id">Unique pin identifier within the world.</param>
/// <param name="Name">Displayed pin label.</param>
/// <param name="X">World X coordinate.</param>
/// <param name="Z">World Z coordinate.</param>
/// <param name="Scope">Visibility scope (<see cref="MapPinScope"/>).</param>
/// <param name="Faction">Owning faction index.</param>
/// <param name="OwnerKey">Member key of the player who placed the pin.</param>
/// <param name="OwnerName">Displayed name of the player who placed the pin.</param>
/// <param name="ColourIndex">Palette index (0..4) choosing the marker tint.</param>
public sealed record MapPin(int Id, string Name, float X, float Z, MapPinScope Scope, int Faction, string OwnerKey, string OwnerName,
    int ColourIndex);

/// <summary>
/// Places a new custom map pin at world coordinates (<paramref name="X"/>, <paramref name="Z"/>).
/// </summary>
public sealed record AddMapPinCommand(string Name, float X, float Z, MapPinScope Scope, int ColourIndex) : SimCommand;

/// <summary>
/// Removes an existing custom map pin (<paramref name="PinId"/>) owned by the seat (or by the seat's faction for leaders).
/// </summary>
public sealed record RemoveMapPinCommand(int PinId) : SimCommand;

/// <summary>
/// Updates the label, sharing scope, or colour of an existing custom map pin (<paramref name="PinId"/>).
/// </summary>
public sealed record UpdateMapPinCommand(int PinId, string Name, MapPinScope Scope, int ColourIndex) : SimCommand;

/// <summary>
/// Server-authoritative store of custom map pins, enforcing per-player limits, ownership checks, and per-seat visibility filtering.
/// </summary>
internal sealed class MapPinStore
{
    #region Constants & State

    /// <summary>
    /// Maximum custom pins a single player may keep at once.
    /// </summary>
    const int MaxPinsPerOwner = 50;

    /// <summary>
    /// Maximum character length of a pin label.
    /// </summary>
    internal const int MaxNameLength = 48;

    /// <summary>
    /// World map half-extent (matching <c>WorldMap.MapExtent</c>).
    /// </summary>
    const float MapExtent = 147456f;

    /// <summary>
    /// Number of pin palette colours supported by the map UI.
    /// </summary>
    internal const int ColourCount = 5;

    /// <summary>
    /// All stored pins in creation order.
    /// </summary>
    readonly List<MapPin> _pins = [];

    /// <summary>
    /// Next unique pin id to assign.
    /// </summary>
    int _nextId = 1;

    /// <summary>
    /// Incremented whenever any pin is added, restored, updated, or removed.
    /// </summary>
    long _version;

    /// <summary>
    /// Per-seat cached visible pin list keyed by seat id, reused while pins, relations, faction, and member key are unchanged.
    /// Concurrent: a send's capture asks for distinct seats in parallel (<see cref="Replication.ReplicationParts.PrepareSeats"/>).
    /// </summary>
    readonly ConcurrentDictionary<int, (long Version, long RelationsChanges, int Faction, string Key, IReadOnlyList<MapPin> Pins)> _visibleCache = [];

    /// <summary>
    /// Read-only view of all stored pins for saving.
    /// </summary>
    internal IReadOnlyList<MapPin> All => _pins;

    #endregion

    #region Commands & Queries

    /// <summary>
    /// Applies a map pin add, update, or remove command from its seat.
    /// </summary>
    internal void Apply(World world, SimCommand command)
    {
        if (world.Players.SeatOf(command) is not { Faction.Exists: true } seat) return;

        switch (command)
        {
            case AddMapPinCommand add:
                Add(world, seat, add);
                break;
            case RemoveMapPinCommand remove:
                Remove(seat, remove.PinId);
                break;
            case UpdateMapPinCommand update:
                Update(seat, update);
                break;
        }
    }

    /// <summary>
    /// Restores a pin from a save file, advancing <see cref="_nextId"/> past it.
    /// </summary>
    internal void Restore(string name, float x, float z, MapPinScope scope, int faction, string ownerKey, string ownerName, int colourIndex)
    {
        string clean = CleanName(name);
        int colour = Math.Clamp(colourIndex, 0, ColourCount - 1);
        _pins.Add(new(_nextId++, clean, ClampCoord(x), ClampCoord(z), scope, faction, ownerKey, ownerName, colour));
        _version++;
    }

    /// <summary>
    /// Returns every pin visible to <paramref name="seat"/> given <paramref name="relations"/>.
    /// </summary>
    internal IReadOnlyList<MapPin> VisibleTo(PlayerSeat seat, FactionRelations? relations)
    {
        if (_pins.Count == 0 || !seat.Faction.Exists) return [];

        int faction = seat.Faction.Index;
        string key = seat.MemberKey;
        long relChanges = relations?.Changes ?? -1;
        if (_visibleCache.TryGetValue(seat.Id, out var cached)
            && cached.Version == _version && cached.RelationsChanges == relChanges
            && cached.Faction == faction && cached.Key == key)
        {
            return cached.Pins;
        }

        List<MapPin>? visible = null;
        for (int i = 0; i < _pins.Count; i++)
        {
            var pin = _pins[i];
            if (CanSee(pin, faction, key, relations)) (visible ??= []).Add(pin);
        }

        IReadOnlyList<MapPin> result = visible is null ? [] : visible;
        _visibleCache[seat.Id] = (_version, relChanges, faction, key, result);
        return result;
    }

    /// <summary>
    /// Whether a seat of <paramref name="viewerFaction"/> with <paramref name="viewerKey"/> may see <paramref name="pin"/>.
    /// </summary>
    static bool CanSee(MapPin pin, int viewerFaction, string viewerKey, FactionRelations? relations) => pin.Scope switch
    {
        MapPinScope.Private => pin.OwnerKey == viewerKey,
        MapPinScope.Faction => pin.Faction == viewerFaction,
        MapPinScope.Allies => pin.Faction == viewerFaction || (relations is not null && relations.Treaty(viewerFaction, pin.Faction) == FactionTreaty.Allied),
        MapPinScope.Coalition => pin.Faction == viewerFaction || (relations is not null && relations.IsTacticalAlly(viewerFaction, pin.Faction)),
        _ => false,
    };

    /// <summary>
    /// Whether <paramref name="seat"/> may edit or delete <paramref name="pin"/>.
    /// </summary>
    static bool CanEdit(PlayerSeat seat, MapPin pin)
    {
        if (pin.OwnerKey == seat.MemberKey) return true;
        if (pin.Scope == MapPinScope.Private) return false;

        return pin.Faction == seat.Faction.Index && (seat.Id == 0 || seat.Faction.Roles.Leads(seat.MemberKey));
    }

    /// <summary>
    /// Adds a new pin for <paramref name="seat"/> when within the per-player cap.
    /// </summary>
    void Add(World world, PlayerSeat seat, AddMapPinCommand cmd)
    {
        int owned = 0;
        for (int i = 0; i < _pins.Count; i++)
        {
            if (_pins[i].OwnerKey == seat.MemberKey) owned++;
        }

        if (owned >= MaxPinsPerOwner)
        {
            world.Post(cmd, Loc.Tr("You have reached the maximum number of map pins ({1}).", MaxPinsPerOwner));
            return;
        }

        string name = CleanName(cmd.Name);
        var scope = Enum.IsDefined(cmd.Scope) ? cmd.Scope : MapPinScope.Private;
        int colour = Math.Clamp(cmd.ColourIndex, 0, ColourCount - 1);
        _pins.Add(new(_nextId++, name, ClampCoord(cmd.X), ClampCoord(cmd.Z), scope, seat.Faction.Index, seat.MemberKey, seat.Name, colour));
        _version++;
    }

    /// <summary>
    /// Removes pin <paramref name="pinId"/> if <paramref name="seat"/> is authorized.
    /// </summary>
    void Remove(PlayerSeat seat, int pinId)
    {
        for (int i = 0; i < _pins.Count; i++)
        {
            if (_pins[i].Id != pinId) continue;
            if (CanEdit(seat, _pins[i]))
            {
                _pins.RemoveAt(i);
                _version++;
            }

            return;
        }
    }

    /// <summary>
    /// Updates an existing pin's name, scope, and colour if <paramref name="seat"/> is authorized.
    /// </summary>
    void Update(PlayerSeat seat, UpdateMapPinCommand cmd)
    {
        for (int i = 0; i < _pins.Count; i++)
        {
            var pin = _pins[i];
            if (pin.Id != cmd.PinId) continue;
            if (!CanEdit(seat, pin)) return;

            var scope = Enum.IsDefined(cmd.Scope) ? cmd.Scope : pin.Scope;
            int colour = Math.Clamp(cmd.ColourIndex, 0, ColourCount - 1);
            _pins[i] = pin with { Name = CleanName(cmd.Name), Scope = scope, ColourIndex = colour };
            _version++;
            return;
        }
    }

    /// <summary>
    /// Sanitizes and trims a pin label, falling back to a default name when blank.
    /// </summary>
    static string CleanName(string raw)
    {
        string cleaned = new([.. (raw ?? "").Where(c => !char.IsControl(c))]);
        cleaned = cleaned.Trim();
        if (cleaned.Length == 0) return Loc.Tr("Map pin");

        return cleaned.Length > MaxNameLength ? cleaned[..MaxNameLength] : cleaned;
    }

    /// <summary>
    /// Clamps a coordinate to valid world map bounds.
    /// </summary>
    static float ClampCoord(float v) => float.IsFinite(v) ? Math.Clamp(v, -MapExtent, MapExtent) : 0f;

    #endregion
}
