using System.Numerics;
using Meitou.Data.Fcs;

namespace Meitou.Data.World;

/// <summary>
/// LIGHT <c>type</c> (fcs_enums.def <c>LightType</c>): the game makes an Ogre point light or spot light of it.
/// </summary>
public enum WorldLightType
{
    /// <summary>
    /// POINT (0): an Ogre point light.
    /// </summary>
    Point = 0,

    /// <summary>
    /// SPOT (1): an Ogre spotlight.
    /// </summary>
    Spot = 1,
}

/// <summary>
/// LIGHT <c>effect</c> (fcs_enums.def <c>LightEffect</c>); see <see cref="WorldLights.EffectFactor"/>.
/// </summary>
public enum WorldLightEffect
{
    /// <summary>
    /// NONE (0): steady.
    /// </summary>
    None = 0,

    /// <summary>
    /// PULSE (1): <c>0.5 + 0.5 sin 4t</c>.
    /// </summary>
    Pulse = 1,

    /// <summary>
    /// FLICKER (2): no case of it was found.
    /// </summary>
    Flicker = 2,

    /// <summary>
    /// SHIMMER (3): <c>0.95 + 0.05 sin 30t · sin 17t</c>.
    /// </summary>
    Shimmer = 3,
}

/// <summary>
/// When the game shows a building's lights (docs/formats/lights.md, "When a light is on").
/// </summary>
public enum WorldLightRule
{
    /// <summary>
    /// A light of a building outdoors (lamp posts, campfires, turret lamps, houses' own lights): drawn only while the daylight factor is at most 0.1.
    /// </summary>
    Night,

    /// <summary>
    /// A light of interior furniture standing in a building (slot 59 set): shown and hidden with the building's on state (day and night alike).
    /// </summary>
    WhenBuildingOn,
}

/// <summary>
/// One placed light of the world (docs/formats/lights.md). Lit like the sun: a surface receives
/// <c>π · max(N·L, 0) · Colour · Intensity · Attenuation(d, Radius) [· SpotFactor]</c>, in the same units as the sun term.
/// </summary>
/// <param name="Position">World position.</param>
/// <param name="Colour">The LIGHT <c>diffuse</c>, each channel byte / 255, used as is (the game does no sRGB decode).</param>
/// <param name="Intensity">The light's power: <c>brightness</c> plus the building's roll in ±<c>variance</c>/2; ≤ 0 means the game never
/// draws it.</param>
/// <param name="Radius">The LIGHT <c>radius</c>: the light reaches exactly this far (<see cref="WorldLights.Attenuation"/>).</param>
/// <param name="Direction">Unit direction a spot light points in (also set for point lights).</param>
/// <param name="InnerAngle">Spot inner cone, full angle in radians (LIGHT <c>inner</c>, degrees in the data).</param>
/// <param name="OuterAngle">Spot outer cone, full angle in radians (LIGHT <c>outer</c>); may be below <see cref="InnerAngle"/> in the data.</param>
/// <param name="Falloff">Spot falloff exponent between the cones (LIGHT <c>falloff</c>).</param>
/// <param name="Interior">Placed by a building's interior layout (furniture inside); the rest are on the building or its exterior layout.</param>
/// <param name="Floor">The holder part's <c>building floor</c> (the light's custom parameter y, <c>FUN_140815420</c>); 0 for a light of no
/// part.</param>
/// <param name="LightId">The LIGHT record's string id.</param>
/// <param name="BuildingId">The BUILDING record that owns the light.</param>
/// <param name="PlacementId">The placement (its <see cref="BuildingKey"/>, plus "/layout item id" for layout objects).</param>
/// <param name="FloorAnchor">Where the interior layout's furniture holding the light stands, when its BUILDING lists no <c>interior</c> (no interior
/// object, Building <c>+0x1f0</c>, <c>FUN_140551b20</c>): every light of it, its parts' too, takes the furniture's own floor (<c>getFloor</c>,
/// <c>+0xa4</c>) instead of <see cref="Floor"/> (the parts recursion <c>FUN_140553dc0</c>, <b>Verified</b>); null otherwise.</param>
/// <param name="PowerOn">The placed building's GAMESTATE_BUILDING <c>power on</c> when its state has one (null for layout objects and states without
/// it); what it does to the lights is Unknown.</param>
public sealed record WorldLight(
    Vector3 Position,
    Vector3 Colour,
    float Intensity,
    float Radius,
    WorldLightType Type,
    Vector3 Direction,
    float InnerAngle,
    float OuterAngle,
    float Falloff,
    WorldLightEffect Effect,
    WorldLightRule Rule,
    bool Interior,
    int Floor,
    string LightId,
    string BuildingId,
    string PlacementId,
    bool? PowerOn = null,
    Vector3? FloorAnchor = null)
{
    /// <summary>
    /// The placement id of the building whose mask bounds a separately placed indoor fixture's light; null for none. Its own
    /// <see cref="PlacementId"/> still identifies its power supply and emissive parts.
    /// </summary>
    public string? ContainerId { get; init; }

    /// <summary>
    /// The light of an open fire (<see cref="PlacedLight.OpenFire"/>): a campfire, a cooking pit, a torch. <see cref="Rule"/> stays the game's.
    /// </summary>
    public bool OpenFire { get; init; }

    /// <summary>
    /// The light belongs to a standalone fixture building (an open fire or a <see cref="WorldLights.LightFunction"/> building with no interior
    /// layout/walls), whose own placement geometry can be excluded from its lamp shadow rays instead of using a wide near-skip.
    /// </summary>
    public bool OwnFixture { get; init; }

    /// <summary>
    /// The floor view's hold on a layout object's light, as on its meshes and flame (<see cref="PlacedEffect.Layout"/>); null for a building's own.
    /// </summary>
    public LayoutObjectView? Layout { get; init; }

    /// <summary>
    /// Where the building of a building's own light stands for the floor view, as for its flame (<see cref="PlacedEffect.Standing"/>); null for a
    /// layout object's and where no one set it.
    /// </summary>
    public StandingView? Standing { get; init; }

    /// <summary>
    /// The joints the light turns about (<see cref="PlacedLight.Joints"/>); <see cref="Position"/> and <see cref="Direction"/> are the building's as
    /// placed, <see cref="Turned"/> gives them turned. Null for a light that stands still.
    /// </summary>
    public IReadOnlyList<TurnJoint>? Joints { get; init; }

    /// <summary>
    /// How far from <see cref="Position"/> the light reaches however its <see cref="Joints"/> turn: its radius, and twice its distance from each of
    /// them.
    /// </summary>
    public float Reach
    {
        get
        {
            float reach = Radius;
            if (Joints is { } joints)
                foreach (var joint in joints) reach += 2 * Vector3.Distance(Position, joint.Pivot);

            return reach;
        }
    }

    /// <summary>
    /// The light moved by <paramref name="turn"/>, a turn in the world: its place and the way it points.
    /// </summary>
    public WorldLight Turned(in Matrix4x4 turn) => this with
    {
        Position = Vector3.Transform(Position, turn),
        Direction = Vector3.Normalize(Vector3.TransformNormal(Direction, turn)),
    };

    /// <summary>
    /// The signature before <c>FloorAnchor</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public WorldLight(
        Vector3 position, Vector3 colour, float intensity, float radius, WorldLightType type, Vector3 direction, float innerAngle, float outerAngle,
        float falloff, WorldLightEffect effect, WorldLightRule rule, bool interior, int floor, string lightId, string buildingId, string placementId,
        bool? powerOn)
        : this(
            position, colour, intensity, radius, type, direction, innerAngle, outerAngle, falloff, effect, rule, interior, floor, lightId, buildingId,
            placementId, powerOn, null)
    {
    }

    /// <summary>
    /// The signature before <c>FloorAnchor</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Deconstruct(
        out Vector3 position, out Vector3 colour, out float intensity, out float radius, out WorldLightType type, out Vector3 direction,
        out float innerAngle, out float outerAngle, out float falloff, out WorldLightEffect effect, out WorldLightRule rule, out bool interior,
        out int floor, out string lightId, out string buildingId, out string placementId, out bool? powerOn)
    {
        position = Position;
        colour = Colour;
        intensity = Intensity;
        radius = Radius;
        type = Type;
        direction = Direction;
        innerAngle = InnerAngle;
        outerAngle = OuterAngle;
        falloff = Falloff;
        effect = Effect;
        rule = Rule;
        interior = Interior;
        floor = Floor;
        lightId = LightId;
        buildingId = BuildingId;
        placementId = PlacementId;
        powerOn = PowerOn;
    }
}

/// <summary>
/// The world's light list (docs/formats/lights.md): the LIGHT instances of every placed building, of the buildings' doors and of their exterior (and
/// optionally interior) layout objects, placed by
/// <see cref="WorldObjectLayout.Building(GameDatabase, GameRecord, string, Vector3, Quaternion, BuildingState?, List{PlacedLight}?, List{PlacedEffect}?)"/>,
/// plus the game's shading formulas for them.
/// </summary>
public static class WorldLights
{
    /// <summary>
    /// BuildingFunction.BF_LIGHT: the game makes such a building a light building (class BCTYPE_LIGHT), whose lights are night-only.
    /// </summary>
    public const int LightFunction = 15;

    /// <summary>
    /// The light pass draws a night-only light while the daylight factor is at most this.
    /// </summary>
    public const float NightDaylightLimit = 0.1f;

    /// <summary>
    /// Hours over which the daylight factor ramps at sunrise and at sunset: the exe's 1/12 is a fraction of the day (<c>GameClock.RampHours</c>).
    /// </summary>
    public const float DaylightRampHours = 2;

    /// <summary>
    /// The lights of every placed building of the world. Destroyed buildings give none (Unknown in the game).
    /// </summary>
    /// <param name="layouts">Building layouts (from <c>interiors.level</c>) for the lights of exterior/interior layout objects; null
    /// skips them.</param>
    /// <param name="includeInteriors">Also the interior layouts' lights (furniture inside buildings),
    /// flagged <see cref="WorldLight.Interior"/>.</param>
    public static IReadOnlyList<WorldLight> ForWorld(
        GameDatabase db,
        WorldLevelData levels,
        Func<double, double, float> terrainHeight,
        BuildingLayouts? layouts = null,
        bool includeInteriors = true)
    {
        var result = new List<WorldLight>();
        foreach (var b in levels.Buildings())
        {
            if (BuildingPlacements.Resolve(b, db, levels, terrainHeight) is { } resolved)
                result.AddRange(ForBuilding(db, levels, resolved, layouts, includeInteriors));
        }

        return result;
    }

    /// <summary>
    /// The lights of one resolved placement (see <see cref="BuildingPlacements.Resolve"/>), for per-zone use.
    /// </summary>
    public static List<WorldLight> ForBuilding(
        GameDatabase db,
        WorldLevelData levels,
        ResolvedBuilding building,
        BuildingLayouts? layouts = null,
        bool includeInteriors = true)
    {
        var result = new List<WorldLight>();
        if (building.Destroyed) return result;

        var b = building.Placement;
        var state = b.StateIn(levels);
        bool? powerOn = state is not null && state.Bools.TryGetValue("power on", out var on) ? on : null;
        var placed = new List<PlacedLight>();
        WorldObjectLayout.Building(db, building.Record, b.InstanceId, building.Position, b.Rotation, new BuildingState { Identity = b.Key }, placed);
        var standing = StandingView.Of(b, state, building.Position);
        foreach (var p in placed) result.Add(FromPlaced(p, interior: false, powerOn) with { Standing = standing });

        // A standalone placement (the character editor's bar) has no state record; its layouts are named by the placement.
        if (layouts is null) return result;

        var floors = new Lazy<(int Bottom, int Top)>(() => BuildingEffects.FloorRange(db, building));
        AddLayout(db, layouts, building, b.LayoutName(state, exterior: true), exterior: true, floors, result);
        if (includeInteriors && !b.WithoutInterior)
        {
            string interiorLayout = b.LayoutName(state, exterior: false);
            AddLayout(db, layouts, building, interiorLayout, exterior: false, floors, result);
        }

        return result;
    }

    /// <summary>
    /// Adds the lights of <paramref name="building"/>'s layout named <paramref name="name"/> (interior or exterior), each piece placed with the
    /// building and carrying the object's place in the floor view; nothing when there is no such layout.
    /// </summary>
    static void AddLayout(GameDatabase db, BuildingLayouts layouts, ResolvedBuilding building, string name, bool exterior,
        Lazy<(int Bottom, int Top)> floors, List<WorldLight> result)
    {
        if (name.Length == 0 || layouts.Find(building.Record, name, exterior) is not { } layout) return;

        foreach (var item in layouts.Items(layout, building.Placement))
        {
            var (at, rotation) = BuildingLayouts.Place(building.Position, building.Placement.Rotation, item);
            var placed = new List<PlacedLight>();
            string instanceId = $"{building.Placement.InstanceId}/{item.InstanceId}";
            var state = new BuildingState { Identity = $"{building.Placement.Key}/{item.InstanceId}" };
            WorldObjectLayout.Building(db, item.Building, instanceId, at, rotation, state, placed);
            if (placed.Count == 0) continue;

            var view = BuildingEffects.ViewOf(building.Placement, item, exterior, floors.Value);
            bool indoors = !exterior && IsIndoors(item.Building, true);
            foreach (var p in placed)
            {
                var light = FromPlaced(p, interior: !exterior, powerOn: null, indoors: indoors) with { Layout = view };
                bool ownFloor = !exterior && item.Building.GetReferences("interior").Count == 0;
                result.Add(ownFloor ? light with { FloorAnchor = at } : light);
            }
        }
    }

    /// <summary>
    /// Building slot 59 (<c>isIndoors</c>, <c>FUN_140547530</c>) is set: a BUILDING with <c>is interior furniture</c> standing in a building
    /// (<paramref name="inBuilding"/>: furniture of an interior layout, or a site with a parent). Such a light building works and lights by day too.
    /// </summary>
    public static bool IsIndoors(GameRecord building, bool inBuilding) => inBuilding && building.GetBool("is interior furniture");

    /// <summary>
    /// A placed LIGHT instance as a <see cref="WorldLight"/>; <paramref name="powerOn"/> is the owner's state <c>power on</c>, if any. Every
    /// building's lights are night-only unless it is <paramref name="indoors"/> (<see cref="IsIndoors"/>; the builder <c>FUN_140815420</c> flags a
    /// light when slot 59 is null or the building is outside furniture, which an exterior layout item and a building outside never are indoors).
    /// </summary>
    public static WorldLight FromPlaced(PlacedLight p, bool interior, bool? powerOn = null, bool indoors = false)
    {
        var rule = indoors ? WorldLightRule.WhenBuildingOn : WorldLightRule.Night;
        int floor = p.Holder.Type == FcsRecordType.BuildingPart ? p.Holder.GetInt("building floor") : 0;
        bool ownFixture = p.Owner.GetReferences("interior").Count == 0 && (p.OpenFire || p.Function == LightFunction);
        return FromRecord(p.Light, p.Position, p.Direction, p.Power, rule, p.PlacementId, p.Owner.StringId, interior, floor, powerOn)
            with { OpenFire = p.OpenFire, OwnFixture = ownFixture, Joints = p.Joints };
    }

    /// <summary>
    /// A LIGHT record at <paramref name="position"/> with its rolled <paramref name="power"/>; <paramref name="ownerId"/> is the record that
    /// carries it.
    /// </summary>
    public static WorldLight FromRecord(
        GameRecord light,
        Vector3 position,
        Vector3 direction,
        float power,
        WorldLightRule rule,
        string placementId,
        string ownerId,
        bool interior = false,
        int floor = 0,
        bool? powerOn = null) => new(
            position,
            Colour(light.GetInt("diffuse", 0xFFFFFF)),
            power,
            light.GetFloat("radius", 100),
            light.GetInt("type") == 1 ? WorldLightType.Spot : WorldLightType.Point,
            direction,
            light.GetFloat("inner", 45) * (MathF.PI / 180),
            light.GetFloat("outer", 40) * (MathF.PI / 180),
            light.GetFloat("falloff", 1),
            (WorldLightEffect)Math.Clamp(light.GetInt("effect"), 0, 3),
            rule,
            interior,
            floor,
            light.StringId,
            ownerId,
            placementId,
            powerOn);

    /// <summary>
    /// A packed 0xRRGGBB int as (r, g, b) / 255, as Ogre's <c>ColourValue::setAsARGB</c> unpacks it.
    /// </summary>
    public static Vector3 Colour(int rgb) => new Vector3((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF) / 255f;

    /// <summary>
    /// The game's distance attenuation (<c>deferred.hlsl</c> light pass), of x = distance / radius: 0.2 + 0.8 (1 − x)³ below x = 0.649,
    /// 0.242 − 3 (x − 0.6)² up to 0.8, then 3 (1 − x)², and nothing beyond the radius. Not inverse-square: 1 at the light, 0.30 at half the radius,
    /// 0.235 at 0.649 R, 0.12 at 0.8 R, 0 at R.
    /// </summary>
    public static float Attenuation(float distance, float radius)
    {
        if (radius <= 0 || distance >= radius) return 0;

        float x = Math.Clamp(distance / radius, 0, 1);
        if (x < 0.649f) return 0.2f + 0.8f * (1 - x) * (1 - x) * (1 - x);
        if (x < 0.8f) return 0.242f - 3 * (x - 0.6f) * (x - 0.6f);
        return 3 * (x - 1) * (x - 1);
    }

    /// <summary>
    /// Spot cone factor for <paramref name="cosAngle"/> = cos of the angle between the spot direction and the light-to-surface direction:
    /// <c>saturate(((cosAngle − cos(outer/2)) / (cos(inner/2) − cos(outer/2)))^falloff)</c> (Ogre's convention for the game's <c>spot</c>
    /// constant; Observed). The cones are put in order first (in the data <c>inner</c> can exceed <c>outer</c>; Meitou choice).
    /// </summary>
    public static float SpotFactor(float cosAngle, float innerAngle, float outerAngle, float falloff)
    {
        float inner = MathF.Min(innerAngle, outerAngle);
        float outer = MathF.Max(innerAngle, outerAngle);
        float cosInner = MathF.Cos(inner * 0.5f);
        float cosOuter = MathF.Cos(outer * 0.5f);
        if (cosAngle <= cosOuter) return 0;
        if (cosInner - cosOuter < 1e-5f) return 1;

        float t = Math.Clamp((cosAngle - cosOuter) / (cosInner - cosOuter), 0, 1);
        return Math.Clamp(MathF.Pow(t, falloff > 0 ? falloff : 1), 0, 1);
    }

    /// <summary>
    /// The light pass's per-frame factor on the power for <paramref name="effect"/> at time <paramref name="t"/> (the game's clock value × 60;
    /// its unit is Unknown): PULSE 0.5 + 0.5 sin 4t, SHIMMER 0.95 + 0.05 sin 30t · sin 17t, NONE and FLICKER 1 (FLICKER has no case there).
    /// </summary>
    public static float EffectFactor(WorldLightEffect effect, float t) => effect switch
    {
        WorldLightEffect.Pulse => 0.5f + 0.5f * MathF.Sin(4 * t),
        WorldLightEffect.Shimmer => 0.95f + 0.05f * MathF.Sin(30 * t) * MathF.Sin(17 * t),
        _ => 1,
    };

    /// <summary>
    /// The game's daylight factor at <paramref name="hour"/>: 0 outside [sunrise, sunset], 1 inside, ramping linearly over
    /// <see cref="DaylightRampHours"/> after sunrise and before sunset (Observed, <c>FUN_14066cb50</c>; the bounds are the CONSTANTS
    /// <c>sunrise</c>/<c>sunset</c>).
    /// </summary>
    public static float DaylightFactor(float hour, float sunrise, float sunset)
    {
        if (hour < sunrise || hour > sunset) return 0;
        if (hour < sunrise + DaylightRampHours) return (hour - sunrise) / DaylightRampHours;
        if (hour > sunset - DaylightRampHours) return (sunset - hour) / DaylightRampHours;

        return 1;
    }

    /// <summary>
    /// Whether the game draws <paramref name="light"/> at <paramref name="daylight"/> (<see cref="DaylightFactor"/>) with its building on or off.
    /// </summary>
    public static bool IsLit(WorldLight light, float daylight, bool buildingOn = true) =>
        light.Intensity > 0 && light.Rule switch
        {
            WorldLightRule.Night => daylight <= NightDaylightLimit,
            _ => buildingOn,
        };
}
