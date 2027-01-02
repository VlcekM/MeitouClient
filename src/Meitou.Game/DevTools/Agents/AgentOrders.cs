using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Trading;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// The interface's side of the agent control channel (docs/procedures/agent-play-api.md): the world and the selection as JSON, picking by entity id,
/// and the orders an agent plays with.
/// </summary>
sealed class AgentOrders(PlayerInterface player)
{
    #region World view

    // The agent control channel's view of the world (docs/procedures/todo-faster-ingame-agent-tests.md; AgentWorld has the commands): entity lists,
    // screen positions, picking and the selection and order calls.
    // Everything reads the published snapshot and the picking code the pointer uses; orders go out as the same SimCommands the player's input gives.
    // Entity ids: <c>c:&lt;slot&gt;.&lt;generation&gt;</c> for a character,
    // <c>b:&lt;instance key&gt;</c> for a building (a site of the player's or a level-data building).
    /// <summary>
    /// A building seen or looked up by the control channel, kept by id so a later command finds it again (<see cref="KnownBuilding"/>).
    /// </summary>
    sealed record ControlBuilding(string Id, string Name, string? Record, Vector3 Position, Vector2[]? Hull);

    /// <summary>
    /// An entity's box for <see cref="ControlEntityScreenJson"/>: its world corners, the world points a click on a building tries before the
    /// middle of its box, and the character it is, if one.
    /// </summary>
    readonly record struct ScreenTarget(Vector3[] Corners, Vector3[] Anchors, CharacterSnapshot? Character);

    /// <summary>
    /// The buildings seen by the control channel, by id.
    /// </summary>
    readonly Dictionary<string, ControlBuilding> _controlBuildings = [];

    /// <summary>
    /// A character's entity id, <c>c:slot.generation</c>.
    /// </summary>
    static string CharacterKey(CharacterId id) => $"c:{id.Slot}.{id.Generation}";

    /// <summary>
    /// Parses <c>c:3.1</c> (or <c>3.1</c>) into a character id; false for anything else.
    /// </summary>
    public static bool TryParseCharacter(string text, out CharacterId id)
    {
        id = CharacterId.None;
        if (text.StartsWith("c:", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        string[] parts = text.Split('.');
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int slot)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int generation))
            return false;
        id = new CharacterId(slot, generation);
        return true;
    }

    /// <summary>
    /// The published snapshot of character <paramref name="id"/>; null when it is not in it.
    /// </summary>
    CharacterSnapshot? ControlCharacter(CharacterId id) => player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id);

    /// <summary>
    /// Where an entity id stands (a character as drawn, a building at its position); null when the id names nothing known.
    /// </summary>
    public Vector3? ControlPosition(string id)
    {
        if (id.StartsWith("b:", StringComparison.OrdinalIgnoreCase))
        {
            string key = id[2..];
            if (player.Session.CurrentSnapshot.Buildings.FirstOrDefault(s => s.Id == key) is { } site)
                return site.Position;
            return KnownBuilding(id)?.Position;
        }
        return TryParseCharacter(id, out var cid) && ControlCharacter(cid) is { } c ? player.Where(c) : null;
    }

    /// <summary>
    /// A level-data building by its id: one a command saw, else looked up in the zone its key names (<c>b:x.y:instance</c>), so an id from a
    /// reply, a log or the town command works without a <c>world</c> listing round it first; null when no such building stands.
    /// </summary>
    ControlBuilding? KnownBuilding(string id)
    {
        string key = id[2..];
        if (player.LevelEditorPanel.Services?.IsCleared(key) == true)
        {
            _controlBuildings.Remove("b:" + key);
            return null;
        }

        if (_controlBuildings.TryGetValue("b:" + key, out var known)) return known;
        if (player.Build.Services is not { } host || ZoneOfKey(id) is not { } zone) return null;

        var placement = host.Placement.StaticPlacementsIn(zone).FirstOrDefault(p => p.Key == key);
        return placement is null ? null : LevelBuilding(host, placement);
    }

    /// <summary>
    /// The zone a building id's key names (<c>b:x.y:instance</c>); null for any other id.
    /// </summary>
    internal static ZoneCoordinate? ZoneOfKey(string id)
    {
        int colon = id.IndexOf(':', 2);
        string[] zone = colon > 2 ? id[2..colon].Split('.') : [];

        if (zone.Length != 2 || !int.TryParse(zone[0], NumberStyles.None, CultureInfo.InvariantCulture, out int x)
            || !int.TryParse(zone[1], NumberStyles.None, CultureInfo.InvariantCulture, out int y))
            return null;

        return new ZoneCoordinate(x, y);
    }

    /// <summary>
    /// A level-data building as the control channel keeps it (its place on the ground, name and hull), remembered by its id.
    /// </summary>
    ControlBuilding LevelBuilding(BuildServices host, BuildingPlacement p)
    {
        float y = p.WorldY ?? player.Ground(p.Position.X, p.Position.Z) + p.Position.Y;
        var b = new ControlBuilding("b:" + p.Key, host.WorldInfo(p).Name, p.BuildingId, new Vector3(p.Position.X, y, p.Position.Z),
            host.Placement.Footprint(p.BuildingId)?.Place(p.Position, p.Rotation));

        _controlBuildings[b.Id] = b;
        return b;
    }

    /// <summary>
    /// The first selected character's drawn position (waits and the state use it).
    /// </summary>
    public Vector3? ControlLeadPosition() => player.Selected().FirstOrDefault() is { } lead ? player.Where(lead) : null;

    /// <summary>
    /// Whether screen point <paramref name="s"/> is inside the window.
    /// </summary>
    bool OnScreen(Vector2 s) => s.X >= 0 && s.X < player.Width && s.Y >= 0 && s.Y < player.Height;

    /// <summary>
    /// Writes <paramref name="p"/> as an array named <paramref name="name"/>, one decimal.
    /// </summary>
    void WritePosition(Utf8JsonWriter w, string name, Vector3 p)
    {
        w.WriteStartArray(name);
        foreach (float v in new[] { p.X, p.Y, p.Z }) w.WriteNumberValue(Math.Round(v, 1));
        w.WriteEndArray();
    }

    /// <summary>
    /// Writes whether <paramref name="world"/> projects into the window and, when it does, its screen point.
    /// </summary>
    void WriteScreen(Utf8JsonWriter w, Vector3 world)
    {
        var s = player.Project(world);
        w.WriteBoolean("onScreen", s is { } v && OnScreen(v));
        if (s is { } p && OnScreen(p))
        {
            w.WriteStartArray("screen");
            w.WriteNumberValue((int)MathF.Round(p.X));
            w.WriteNumberValue((int)MathF.Round(p.Y));
            w.WriteEndArray();
        }
    }

    /// <summary>
    /// A character's state word: dead, ko, playing-dead, carried or alive.
    /// </summary>
    static string StateWord(CharacterSnapshot c) =>
        c.Body is { Dead: true } ? "dead"
        : c.Body is { Unconscious: true } ? "ko"
        : c.Body is { PlayingDead: true } ? "playing-dead"
        : !c.CarriedBy.IsNone ? "carried"
        : "alive";

    /// <summary>
    /// Writes a character's entry: id, name, faction, position and distance from <paramref name="from"/>, state, flags, health, task, order,
    /// selection and screen point.
    /// </summary>
    void WriteCharacter(Utf8JsonWriter w, CharacterSnapshot c, Vector3 from)
    {
        var at = player.Where(c);
        w.WriteStartObject();
        w.WriteString("id", CharacterKey(c.Id));
        w.WriteString("name", c.Name);
        w.WriteString("kind", "character");
        w.WriteString("faction", player.FactionName?.Invoke(c.Faction));
        WritePosition(w, "position", at);
        w.WriteNumber("distance", Math.Round(Vector2.Distance(new Vector2(at.X, at.Z), new Vector2(from.X, from.Z)), 1));
        w.WriteString("state", StateWord(c));
        w.WriteBoolean("player", c.IsPlayer);
        w.WriteBoolean("animal", c.Animal);
        w.WriteBoolean("hostile", c.HostileToPlayer);
        w.WriteBoolean("inCombat", c.InCombat);
        if (c.HealthParts.Count > 0)
        {
            float flesh = c.HealthParts.Sum(p => p.Flesh), max = c.HealthParts.Sum(p => p.Maximum);
            var worst = c.HealthParts.Where(p => p.Maximum > 0).MinBy(p => p.Flesh / p.Maximum);
            w.WriteNumber("hp", Math.Round(flesh, 1));
            w.WriteNumber("hpMax", Math.Round(max, 1));
            if (worst is not null)
            {
                w.WriteNumber("minLimb", Math.Round(worst.Flesh / worst.Maximum, 2));
                w.WriteString("minLimbName", worst.Name);
            }
        }
        if (c.Body is { } body)
        {
            w.WriteNumber("worstPart", Math.Round(body.WorstPart, 2));   // fraction of the worst body part's maximum, known for everyone
            w.WriteNumber("blood", Math.Round(body.Blood, 2));
        }
        w.WriteString("task", c.Task.ToString());
        w.WriteString("order", c.Activity is { Length: > 0 } a ? a : c.Task.ToString());
        w.WriteBoolean("selected", c.Selected);
        WriteScreen(w, at + new Vector3(0, PlayerInterface.CharacterHeight / 2, 0));
        w.WriteEndObject();
    }

    /// <summary>
    /// Writes a building's entry: id, name, record, position, distance from <paramref name="from"/> and screen point.
    /// </summary>
    void WriteBuilding(Utf8JsonWriter w, ControlBuilding b, Vector3 from)
    {
        w.WriteStartObject();
        w.WriteString("id", b.Id);
        w.WriteString("name", b.Name);
        w.WriteString("kind", "building");
        if (b.Record is not null) w.WriteString("record", b.Record);
        WritePosition(w, "position", b.Position);
        w.WriteNumber("distance", Math.Round(Vector2.Distance(new Vector2(b.Position.X, b.Position.Z), new Vector2(from.X, from.Z)), 1));
        WriteScreen(w, b.Position);
        w.WriteEndObject();
    }

    /// <summary>
    /// The entities within <paramref name="radius"/> of <paramref name="near"/> (X, Z), nearest first, as a JSON array; <paramref name="kind"/> is
    /// character, building or all.
    /// </summary>
    public string ControlWorldJson(Vector3 near, float radius, string kind, int limit)
    {
        var items = new List<(float D, Action<Utf8JsonWriter> Write)>();
        var flat = new Vector2(near.X, near.Z);
        if (kind is "character" or "all")
        {
            foreach (var c in player.Session.CurrentSnapshot.Characters)
            {
                var at = player.Where(c);
                float d = Vector2.Distance(new Vector2(at.X, at.Z), flat);
                if (d <= radius) items.Add((d, w => WriteCharacter(w, c, near)));
            }
        }
        if (kind is "building" or "all")
        {
            foreach (var s in player.Session.CurrentSnapshot.Buildings)
            {
                float d = Vector2.Distance(new Vector2(s.Position.X, s.Position.Z), flat);
                if (d > radius) continue;
                var b = new ControlBuilding("b:" + s.Id, player.Build.SiteName(s), s.Record, s.Position, null);
                _controlBuildings["b:" + s.Id] = b;
                items.Add((d, w => WriteBuilding(w, b, near)));
            }
            if (player.Build.Services is { } host)
            {
                foreach (var p in host.Placement.StaticPlacementsAround(flat, radius))
                {
                    if (player.LevelEditorPanel.Services?.IsCleared(p.Key) == true) continue;
                    float d = Vector2.Distance(new Vector2(p.Position.X, p.Position.Z), flat);
                    if (d > radius) continue;
                    var b = LevelBuilding(host, p);
                    items.Add((d, w => WriteBuilding(w, b, near)));
                }
            }
        }
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartArray();
            foreach (var (_, write) in items.OrderBy(i => i.D).Take(limit)) write(w);
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// What a left click at the pixel would hit, in its order: a ground item by its name label (<c>label</c>) or nearer than any character, else a
    /// character (the nearest the pointer would take, one hidden behind a closed building excepted), else a code mod's object, else a building, else
    /// the ground or floor; JSON object.
    /// </summary>
    public string ControlPickJson(Vector2 pixel)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteStartArray("pixel");
            w.WriteNumberValue(pixel.X);
            w.WriteNumberValue(pixel.Y);
            w.WriteEndArray();
            var ray = player.Ray(pixel);
            var terrain = ray is { } r ? player.Picking.MoveHit(r.Origin, r.Direction) : null;
            var label = player.GroundItemPicks.LabelAt(pixel);
            if ((label ?? player.Picking.ClickedItem(pixel)) is { } item)
            {
                w.WriteString("kind", "item");
                w.WriteNumber("id", item);
                w.WriteBoolean("label", label is not null);
            }
            else if (player.Picking.PickWhereAt(pixel, _ => true) is { } hit && ControlCharacter(hit.Id) is { } c)
            {
                w.WriteString("kind", "character");
                w.WriteString("id", CharacterKey(c.Id));
                w.WriteString("name", c.Name);
                WritePosition(w, "position", player.Where(c));
                w.WriteNumber("distance", Math.Round(hit.T, 1));
            }
            else if (player.ModPicks.PickAt(pixel, Modding.UiPickPurpose.Select) is var (owner, modObject))
            {
                w.WriteString("kind", "mod");
                w.WriteString("owner", owner);
                w.WriteString("id", modObject.Id);
                w.WriteString("name", modObject.Name);
                WritePosition(w, "position", modObject.Position);
            }
            else if (player.BuildingSelection.PickBuilding(pixel) is { } building)
            {
                string id = "b:" + building.Instance;
                _controlBuildings[id] = new ControlBuilding(id, building.Name, building.Record, building.Position, building.Hull);
                w.WriteString("kind", "building");
                w.WriteString("id", id);
                w.WriteString("name", building.Name);
                if (building.Record is not null) w.WriteString("record", building.Record);
                WritePosition(w, "position", building.Position);
            }
            else if (terrain is { } ground)
            {
                w.WriteString("kind", "terrain");
                WritePosition(w, "position", ground);
            }
            else w.WriteString("kind", "none");
            if (terrain is { } t) WritePosition(w, "terrain", t);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// The on-screen rectangle of an entity (JSON, the part on screen, <see cref="ScreenRect"/>) and the point a click on it takes, or
    /// <c>offscreen</c>; null when the id names nothing. A character reports whether the nearest thing under its centre is something else.
    /// </summary>
    public string? ControlEntityScreenJson(string id)
    {
        var target = id.StartsWith("b:", StringComparison.OrdinalIgnoreCase) ? BuildingTarget(id) : CharacterTarget(id);
        if (target is not { } t) return null;

        var pixels = ProjectClipped(t.Corners, player.ViewProjection, new Vector2(player.Width, player.Height));
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            WriteEntityScreen(w, id, t, pixels);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// A building's box: its hull (known from a pick, else its site's footprint) 12 m tall, else a 12 m post at its position; null when the id
    /// names nothing. A click tries the hull's middle 2 m up (inside a wall or a shack), then 6 m up.
    /// </summary>
    ScreenTarget? BuildingTarget(string id)
    {
        if (ControlPosition(id) is not { } pos) return null;

        var hull = KnownBuilding(id)?.Hull ?? SiteHull(id);
        if (hull is not { Length: > 0 })
            return new ScreenTarget([pos, pos + new Vector3(0, 12, 0)], [pos + new Vector3(0, 2, 0), pos + new Vector3(0, 6, 0)], null);

        var middle = hull.Aggregate(Vector2.Zero, (sum, p) => sum + p) / hull.Length;
        Vector3[] corners = [.. hull.Select(p => new Vector3(p.X, pos.Y, p.Y)), .. hull.Select(p => new Vector3(p.X, pos.Y + 12, p.Y))];
        Vector3[] anchors = [new(middle.X, pos.Y + 2, middle.Y), new(middle.X, pos.Y + 6, middle.Y)];

        return new ScreenTarget(corners, anchors, null);
    }

    /// <summary>
    /// The placed footprint (or plot) of the player's building site <paramref name="id"/>; null when it is not one or has none.
    /// </summary>
    Vector2[]? SiteHull(string id)
    {
        if (player.Session.CurrentSnapshot.Buildings.FirstOrDefault(s => "b:" + s.Id == id) is not { } site) return null;
        if (player.Build.Services is not { } host) return null;
        if ((host.Placement.Footprint(site.Record) ?? host.Placement.Plot(site.Record)) is not { } footprint) return null;

        return footprint.Place(site.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, PlacementCheck.YawOf(site.Rotation)));
    }

    /// <summary>
    /// A character's box: 7 m wide, as tall as a character, where it is drawn; null when the id names no character.
    /// </summary>
    ScreenTarget? CharacterTarget(string id)
    {
        if (!TryParseCharacter(id, out var cid) || ControlCharacter(cid) is not { } c) return null;

        var at = player.Where(c);
        const float half = 3.5f;
        var corners = new List<Vector3>();
        foreach (float y in new[] { 0f, PlayerInterface.CharacterHeight })
        {
            foreach (float z in new[] { -half, half })
            {
                corners.Add(at + new Vector3(-half, y, z));
                corners.Add(at + new Vector3(half, y, z));
            }
        }

        return new ScreenTarget([.. corners], [], c);
    }

    /// <summary>
    /// Writes an entity's state, rect, centre and (for a character) what covers its centre.
    /// </summary>
    void WriteEntityScreen(Utf8JsonWriter w, string id, ScreenTarget target, List<Vector2> pixels)
    {
        var screen = new Vector2(player.Width, player.Height);
        if (pixels.Count == 0 || ScreenRect(pixels, screen) is not { } rect)
        {
            w.WriteBoolean("onScreen", false);
            w.WriteString("state", "offscreen");
            return;
        }

        var centre = ClickPoint(id, target, rect, screen);
        w.WriteBoolean("onScreen", true);
        w.WriteString("state", "onscreen");
        w.WriteStartArray("rect");
        foreach (float v in new[] { rect.X, rect.Y, rect.Z, rect.W }) w.WriteNumberValue((int)MathF.Round(v));
        w.WriteEndArray();
        w.WriteStartArray("center");
        w.WriteNumberValue(centre.X);
        w.WriteNumberValue(centre.Y);
        w.WriteEndArray();

        if (target.Character is { } character) WriteOcclusion(w, character, centre);
    }

    /// <summary>
    /// Writes whether a click at <paramref name="centre"/> takes something other than <paramref name="character"/> first (or lands on the HUD).
    /// </summary>
    void WriteOcclusion(Utf8JsonWriter w, CharacterSnapshot character, Vector2 centre)
    {
        var front = player.Picking.PickWhereAt(centre, _ => true);
        bool occluded = front is null || front.Value.Id != character.Id;
        w.WriteBoolean("occluded", occluded);
        if (front is { } f && f.Id != character.Id) w.WriteString("front", CharacterKey(f.Id));
        w.WriteBoolean("overHud", player.OverHud(centre));
    }

    /// <summary>
    /// Where a click on an entity goes: for a building the first of its anchors, then the middle of its rect, at which a pick takes that building;
    /// else (or when none does) its first anchor on screen, else the middle of its rect.
    /// </summary>
    Vector2 ClickPoint(string id, ScreenTarget target, Vector4 rect, Vector2 screen)
    {
        var middle = new Vector2(rect.X + rect.Z / 2, rect.Y + rect.W / 2);
        var candidates = target.Anchors
            .Select(player.Project)
            .Where(p => p is { } s && OnScreen(s))
            .Select(p => p!.Value)
            .Append(middle)
            .Select(p => Pixel(p, screen))
            .ToList();
        if (target.Character is not null) return candidates[0];

        foreach (var pixel in candidates)
            if (player.BuildingSelection.PickBuilding(pixel) is { } hit && string.Equals("b:" + hit.Instance, id, StringComparison.OrdinalIgnoreCase))
                return pixel;

        return candidates[0];
    }

    /// <summary>
    /// <paramref name="p"/> rounded to a pixel that exists on a <paramref name="screen"/>-sized screen.
    /// </summary>
    static Vector2 Pixel(Vector2 p, Vector2 screen) =>
        new(Math.Clamp(MathF.Round(p.X), 0, screen.X - 1), Math.Clamp(MathF.Round(p.Y), 0, screen.Y - 1));

    /// <summary>
    /// The screen points of a convex set of world <paramref name="corners"/> with the part behind the camera cut away: the corners in front and,
    /// for each pair split by the near plane (clip w = 0.1, <see cref="PlayerInterface.Project"/>'s cut), the point where it crosses. Their box
    /// is the box of what is in front, where dropping the corners behind would leave only the far side's.
    /// </summary>
    internal static List<Vector2> ProjectClipped(Vector3[] corners, Matrix4x4 viewProjection, Vector2 screen)
    {
        const float near = 0.1f;
        var clip = corners.Select(c => Vector4.Transform(new Vector4(c, 1), viewProjection)).ToArray();
        var pixels = clip.Where(c => c.W > near).Select(c => ToPixel(c, screen)).ToList();
        if (pixels.Count == clip.Length) return pixels;

        for (int i = 0; i < clip.Length; i++)
        {
            for (int j = i + 1; j < clip.Length; j++)
            {
                if ((clip[i].W > near) == (clip[j].W > near)) continue;

                float t = (near - clip[i].W) / (clip[j].W - clip[i].W);
                pixels.Add(ToPixel(Vector4.Lerp(clip[i], clip[j], t), screen));
            }
        }

        return pixels;
    }

    /// <summary>
    /// The screen point of clip-space point <paramref name="c"/> (w &gt; 0).
    /// </summary>
    static Vector2 ToPixel(Vector4 c, Vector2 screen) =>
        new((c.X / c.W * 0.5f + 0.5f) * screen.X, (0.5f - c.Y / c.W * 0.5f) * screen.Y);

    /// <summary>
    /// The part on a <paramref name="screen"/>-sized screen of the box around <paramref name="pixels"/> (x, y, width, height); null when none of
    /// it is (a box only touching the right or bottom edge is not). A building reaching toward the camera has corners near its plane that project
    /// tens of thousands of pixels off, so the whole box's middle can lie off screen while the building fills it. A building without a hull is a
    /// post, a box of no width, and stays on screen.
    /// </summary>
    internal static Vector4? ScreenRect(IReadOnlyCollection<Vector2> pixels, Vector2 screen)
    {
        float x0 = pixels.Min(p => p.X);
        float y0 = pixels.Min(p => p.Y);
        float x1 = pixels.Max(p => p.X);
        float y1 = pixels.Max(p => p.Y);
        if (x1 < 0 || y1 < 0 || x0 >= screen.X || y0 >= screen.Y) return null;

        (x0, y0, x1, y1) = (MathF.Max(x0, 0), MathF.Max(y0, 0), MathF.Min(x1, screen.X), MathF.Min(y1, screen.Y));

        return new Vector4(x0, y0, x1 - x0, y1 - y0);
    }

    #endregion

    #region Selection and combat status

    /// <summary>
    /// The ids of the last select command, until the world applies it (an order given in the same breath still counts them).
    /// </summary>
    IReadOnlyList<CharacterId> _controlSelectIssued = [];

    /// <summary>
    /// The tick of the last select command.
    /// </summary>
    long _controlSelectTick = -1;

    /// <summary>
    /// The combat check's samples (<c>combat-status</c>, <c>observe --brief</c>).
    /// </summary>
    internal readonly AgentCombatWatch Combat = new(player);

    /// <summary>
    /// Selects characters like a click or box select would; false (with the reason) when an id names none.
    /// </summary>
    public bool ControlSelect(IReadOnlyList<CharacterId> ids, bool additive, out string message)
    {
        foreach (var id in ids)
        {
            if (ControlCharacter(id) is null)
            {
                message = $"no character {CharacterKey(id)}";
                return false;
            }
        }
        (_controlSelectIssued, _controlSelectTick) = (ids, player.Session.CommandTick);
        // the game's own empty select changes nothing
        if (ids.Count == 0 && !additive)
            player.Say(new SelectCommand([], false) { Clear = true, Tick = player.Session.CommandTick });
        else player.Select(ids, additive);
        message = ids.Count == 0 ? "selection cleared" : $"select issued for {ids.Count}";
        return true;
    }

    /// <summary>
    /// The height a move order to (x, z) aims at: the terrain's, or with <paramref name="top"/> the highest walkable surface's there (a deck, a roof
    /// walk), the terrain's when there is none.
    /// </summary>
    float TargetHeight(float x, float z, bool top) =>
        top && player.Picking.SurfaceBelow?.Invoke(new Vector3(x, float.MaxValue, z)) is { } surface ? surface : player.Ground(x, z);

    /// <summary>
    /// A move order for one character of any faction (an NPC, an animal), given straight to the world; false with the reason when it does not
    /// exist. With <paramref name="top"/> the target is on the highest walkable surface at (x, z), not the terrain.
    /// </summary>
    public bool ControlMoveCharacter(CharacterId id, float x, float z, bool queued, out string message, bool top = false)
    {
        if (ControlCharacter(id) is null)
        {
            message = $"refused: no character {CharacterKey(id)}";
            return false;
        }

        var target = new Vector3(x, TargetHeight(x, z, top), z);
        player.Session.Enqueue(new MoveOrder([id], target) { Tick = player.Session.CommandTick, Queued = queued });
        message = $"move issued to {CharacterKey(id)} at {x:0.#} {z:0.#}{(queued ? " (queued)" : "")}";
        return true;
    }

    /// <summary>
    /// The active squad's members.
    /// </summary>
    public IReadOnlyList<CharacterId> ControlSquad() => player.ActiveSquadMembers();

    /// <summary>
    /// Console Tab completion: character ids (c:slot.gen), the squad first, then the nearest others (at most <paramref name="limit"/> in all), from
    /// the live world; empty when none is loaded.
    /// </summary>
    public List<string> ControlCharacterKeys(int limit = 40)
    {
        var snap = player.Session.CurrentSnapshot;
        var squad = player.ActiveSquadMembers();
        var lead = player.Selected().FirstOrDefault() ?? snap.Characters.FirstOrDefault(c => c.IsPlayer);
        var from = lead is null ? Vector3.Zero : player.Where(lead);
        var keys = squad.Select(CharacterKey).ToList();
        keys.AddRange(snap.Characters.Where(c => !squad.Contains(c.Id)).OrderBy(c => Vector3.DistanceSquared(player.Where(c), from))
            .Select(c => CharacterKey(c.Id)));
        return [.. keys.Take(limit)];
    }

    /// <summary>
    /// Console Tab completion: the item names the first selected (else lead) character carries, once each.
    /// </summary>
    public List<string> ControlCarriedItemNames()
    {
        var who = ControlOrderers();
        var id = who.Count > 0 ? who[0] : (player.Selected().FirstOrDefault()
            ?? player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.IsPlayer))?.Id ?? CharacterId.None;
        return ControlCharacter(id)?.ItemGrid is { } grid ? [.. grid.Items.Select(i => i.Name).Where(n => n.Length > 0).Distinct()] : [];
    }

    /// <summary>
    /// Console Tab completion for pickup: <c>nearest</c> and the ids of the loose items nearest to the lead (at most 20).
    /// </summary>
    public List<string> ControlGroundItemKeys()
    {
        var lead = player.Selected().FirstOrDefault() ?? player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.IsPlayer);
        var from = lead is null ? Vector3.Zero : player.Where(lead);
        List<string> keys = ["nearest"];
        keys.AddRange(player.Session.CurrentSnapshot.GroundItems.OrderBy(g => Vector3.DistanceSquared(g.Position, from)).Take(20)
            .Select(g => g.Id.ToString(CultureInfo.InvariantCulture)));
        return keys;
    }

    /// <summary>
    /// The characters an order would go to: the world's selection, else what the last select command asked for.
    /// </summary>
    internal IReadOnlyList<CharacterId> ControlOrderers()
    {
        // the world has not run a tick since the select: its selection is still the old one
        if (_controlSelectTick == player.Session.CommandTick) return _controlSelectIssued;
        return player.SelectedIds().ToArray();
    }

    /// <summary>
    /// A move order to the selection at (x, z) on the terrain, or with <paramref name="top"/> on the highest walkable surface there (the same
    /// <see cref="MoveOrder"/> a right click gives); false with the reason when nothing is selected.
    /// </summary>
    public bool ControlMove(float x, float z, bool queued, out string message, bool top = false)
    {
        var who = ControlOrderers();
        if (who.Count == 0)
        {
            message = "refused: no character selected (use select first)";
            return false;
        }

        var target = new Vector3(x, TargetHeight(x, z, top), z);
        player.Move(target, queued);
        message = $"move issued to {who.Count} at {x:0.#} {z:0.#}{(queued ? " (queued)" : "")}";
        return true;
    }

    /// <summary>
    /// An attack order on a character (the quick right click's <see cref="Meitou.Simulation.Combat.AttackOrder"/>); false with the reason when it
    /// cannot be given.
    /// </summary>
    public bool ControlAttack(CharacterId target, out string message)
    {
        var who = ControlOrderers();
        if (who.Count == 0)
        {
            message = "refused: no character selected (use select first)";
            return false;
        }

        if (ControlCharacter(target) is not { } t)
        {
            message = $"refused: no character {CharacterKey(target)}";
            return false;
        }

        if (who.Contains(target))
        {
            message = "refused: a character cannot attack itself";
            return false;
        }

        if (t.IsPlayer)
        {
            message = $"refused: {t.Name} is one of the player's own";
            return false;
        }

        if (t.Body is { Dead: true })
        {
            message = $"refused: {t.Name} is dead";
            return false;
        }

        player.Say(new AttackOrder(who, target) { Tick = player.Session.CommandTick, Picked = true, Defensive = t.FightsPlayer });
        message = $"attack issued: {who.Count} on {t.Name} {CharacterKey(target)}{(t.HostileToPlayer ? "" : " (not hostile to the player)")}";
        return true;
    }

    /// <summary>
    /// Centres the strategy camera on an entity and follows it when it is a character.
    /// </summary>
    public void ControlFocusCharacter(CharacterId id) => player.CentreOn(id);

    /// <summary>
    /// <c>combat-status</c>: JSON for one character (null id: the selected, else the first squad member).
    /// </summary>
    public string? ControlCombatStatusJson(CharacterId? id, out string error)
    {
        error = "";
        var snap = player.Session.CurrentSnapshot;
        var c = id is { } want ? ControlCharacter(want) : player.Selected().FirstOrDefault() ?? snap.Characters.FirstOrDefault(x => x.IsPlayer);
        if (c is null)
        {
            error = id is null ? "no player character" : $"no character {CharacterKey(id.Value)}";
            return null;
        }

        var r = Combat.CombatFor(c)!;
        var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("id", CharacterKey(c.Id));
            w.WriteString("name", c.Name);
            w.WriteString("status", r.Status);
            w.WriteStartObject("stance");
            foreach (var (name, order) in StanceNames) w.WriteBoolean(name, (c.Orders & order) != 0);
            w.WriteEndObject();
            w.WriteString("task", c.Task.ToString());
            w.WriteBoolean("inCombat", c.InCombat);
            if (r.TargetName is null) w.WriteNull("target");
            else
            {
                w.WriteStartObject("target");
                w.WriteString("id", CharacterKey(r.Target));
                w.WriteString("name", r.TargetName);
                w.WriteNumber("dist", Math.Round(r.TargetDist ?? 0, 1));
                w.WriteEndObject();
            }

            if (r.Hostile is null) w.WriteNull("nearestHostile");
            else
            {
                w.WriteStartObject("nearestHostile");
                w.WriteString("id", CharacterKey(r.Hostile.Id));
                w.WriteString("name", r.Hostile.Name);
                w.WriteNumber("dist", Math.Round(r.HostileDist ?? 0, 1));
                w.WriteEndObject();
            }

            w.WriteStartObject("damage");
            w.WriteNumber("dealt5", Math.Round(r.Dealt5, 1));
            w.WriteNumber("dealt30", Math.Round(r.Dealt30, 1));
            w.WriteNumber("taken5", Math.Round(r.Taken5, 1));
            w.WriteNumber("taken30", Math.Round(r.Taken30, 1));
            w.WriteString("note", "approximate: hp drops sampled 4x per second; dealt = drop of a character whose last blow-taker was this one "
                + "(includes bleeding), taken = all drops");
            w.WriteEndObject();
            w.WriteStartObject("blows30");
            string[] names = ["thrown", "landed", "takenHits", "blocks", "parried", "evaded", "dodges"];
            for (int i = 0; i < names.Length; i++) w.WriteNumber(names[i], r.Blows30[i]);
            w.WriteNumber("windowSeconds", Math.Round(r.Span, 1));
            w.WriteEndObject();
            w.WriteStartArray("warn");
            foreach (var m in r.Warnings) w.WriteStringValue("warn: " + m);
            w.WriteEndArray();
            w.WriteString("line", r.Line);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    #endregion

    #region Play orders

    // The agent control channel's play API (docs/procedures/agent-play-api.md): <c>observe</c> (one JSON for a decision) and the thin wrappers that
    // give the selection the game's own order commands (stop, follow, stance, pick up, loot, first aid, build, operate, research, craft). Every
    // action goes out through PlayerInterface.Say as the same SimCommand the player's input gives; each returns false with the reason when the game
    // would refuse it. Characters are selected with <c>select</c> first; the orders go to the selection.
    /// <summary>
    /// The stance flags by the names the play API uses.
    /// </summary>
    internal static readonly (string Name, CharacterOrders Order)[] StanceNames =
        [("block", CharacterOrders.Block), ("hold", CharacterOrders.Hold), ("passive", CharacterOrders.Passive), ("ranged", CharacterOrders.Ranged),
            ("taunt", CharacterOrders.Taunt), ("sneak", CharacterOrders.Sneak), ("jobs", CharacterOrders.Jobs), ("alljobsoff", CharacterOrders.AllJobsOff)];

    /// <summary>
    /// <paramref name="v"/> rounded to one decimal.
    /// </summary>
    static double R1(double v) => Math.Round(v, 1);

    /// <summary>
    /// <paramref name="v"/> rounded to two decimals.
    /// </summary>
    static double R2(double v) => Math.Round(v, 2);

    /// <summary>
    /// Gives the order made by <paramref name="make"/> to the selection; false (with the reason) when nobody is selected.
    /// </summary>
    bool ControlOrder(Func<IReadOnlyList<CharacterId>, SimCommand> make, string what, out string message)
    {
        var who = ControlOrderers();
        if (who.Count == 0)
        {
            message = "refused: no character selected (use select first)";
            return false;
        }

        player.Say(make(who));
        message = $"{what} issued to {who.Count}: {string.Join(' ', who.Select(CharacterKey))}";
        return true;
    }

    /// <summary>
    /// Stops the selection.
    /// </summary>
    public bool ControlStop(out string message) => ControlOrder(w => new StopCommand(w) { Tick = player.Session.CommandTick }, "stop", out message);

    /// <summary>
    /// The selection follows (or with <paramref name="guard"/> guards) <paramref name="target"/>; refused for an unknown, dead or selected target.
    /// </summary>
    public bool ControlFollow(CharacterId target, bool guard, out string message)
    {
        if (ControlCharacter(target) is not { } t)
        {
            message = $"refused: no character {CharacterKey(target)}";
            return false;
        }

        if (ControlOrderers().Contains(target))
        {
            message = "refused: a character cannot follow itself";
            return false;
        }

        if (t.Body is { Dead: true })
        {
            message = $"refused: {t.Name} is dead";
            return false;
        }

        return ControlOrder(w => new FollowOrder(w, target) { Guard = guard, Tick = player.Session.CommandTick },
            $"{(guard ? "bodyguard" : "follow")} {t.Name} {CharacterKey(target)}", out message);
    }

    /// <summary>
    /// The stance toggles on: <c>on</c> true/false sets, null flips (the orders panel's click).
    /// </summary>
    public bool ControlStance(string name, bool? on, out string message)
    {
        var found = StanceNames.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (found.Name is null)
        {
            message = $"refused: unknown stance '{name}' (block hold passive ranged taunt sneak jobs alljobsoff)";
            return false;
        }

        return ControlOrder(w => new OrdersCommand(w, found.Order, on) { Tick = player.Session.CommandTick },
            $"stance {found.Name} {(on is null ? "toggle" : on.Value ? "on" : "off")}", out message);
    }

    /// <summary>
    /// The ground item to pick up: an id from observe / ground-items, or the nearest to the lead character.
    /// </summary>
    public bool ControlPickup(string which, out string message)
    {
        var items = player.Session.CurrentSnapshot.GroundItems;
        var lead = player.Selected().FirstOrDefault() ?? player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.IsPlayer);
        if (lead is null)
        {
            message = "refused: no player character";
            return false;
        }

        var from = player.Where(lead);
        GroundItemSnapshot? pick = null;
        if (which.Equals("nearest", StringComparison.OrdinalIgnoreCase))
        {
            float best = float.MaxValue;
            foreach (var g in items)
            {
                float d = Vector2.Distance(new Vector2(g.Position.X, g.Position.Z), new Vector2(from.X, from.Z));
                if (d < best) (best, pick) = (d, g);
            }
            if (pick is null)
            {
                message = "refused: no loose item in the world";
                return false;
            }
        }
        else
        {
            if (!int.TryParse(which, NumberStyles.None, CultureInfo.InvariantCulture, out int id))
            {
                message = "refused: pickup needs an item id (observe.groundItems) or 'nearest'";
                return false;
            }

            foreach (var g in items) if (g.Id == id) pick = g;
            if (pick is null)
            {
                message = $"refused: no loose item {id}";
                return false;
            }
        }
        int itemId = pick.Value.Id;
        if (!ControlOrder(w => new PickUpItemOrder(w, itemId) { Tick = player.Session.CommandTick },
            $"pickup {pick.Value.Name} #{itemId}", out message))
            return false;
        return true;
    }

    /// <summary>
    /// Loot a downed or dead character (everything that fits goes to the looter).
    /// </summary>
    public bool ControlLoot(CharacterId target, out string message)
    {
        if (ControlCharacter(target) is not { } t)
        {
            message = $"refused: no character {CharacterKey(target)}";
            return false;
        }

        if (t.IsPlayer)
        {
            message = $"refused: {t.Name} is one of the player's own";
            return false;
        }

        if (!(t.Body is { Dead: true } or { Unconscious: true }) && !t.CanOpenInventory && !t.Down)
        {
            message = $"refused: {t.Name} is standing (loot works on a dead, knocked-out or carried character)";
            return false;
        }

        return ControlOrder(w => new Simulation.Carrying.LootOrder(w, target) { Tick = player.Session.CommandTick },
            $"loot {t.Name} {CharacterKey(target)}", out message);
    }

    /// <summary>
    /// The selection gives <paramref name="patient"/> first aid (a kit in the medic's inventory needed); refused for an unknown or dead patient.
    /// </summary>
    public bool ControlFirstAid(CharacterId patient, out string message)
    {
        if (ControlCharacter(patient) is not { } t)
        {
            message = $"refused: no character {CharacterKey(patient)}";
            return false;
        }

        if (t.Body is { Dead: true })
        {
            message = $"refused: {t.Name} is dead";
            return false;
        }

        string note = t.Body is { NeedsAid: false, NeedsOrganicAid: false } ? " (note: the patient reports nothing to bandage)" : "";
        if (!ControlOrder(w => new Simulation.FirstAid.TreatOrder(w, patient) { Tick = player.Session.CommandTick },
            $"firstaid {t.Name} {CharacterKey(patient)}", out message))
            return false;
        message += note + " (needs a first aid kit in the medic's inventory)";
        return true;
    }

    #endregion

    #region Construction

    /// <summary>
    /// The building type <paramref name="query"/> names: a record id, else one name (exact, else contained; else the one unlocked); null with the
    /// error otherwise.
    /// </summary>
    BuildingBuildData? ControlBuildingData(string query, out string error)
    {
        error = "";
        if (player.Build.Services is not { } host)
        {
            error = "no build services (no world loaded)";
            return null;
        }

        var all = host.Menu.Catalog;
        var byId = all.FirstOrDefault(b => b.Id.Equals(query, StringComparison.OrdinalIgnoreCase));
        if (byId is not null) return byId;
        var named = Enumerable.Where<BuildingBuildData>(all, b => b.Name.Equals(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 0)
            named = [.. Enumerable.Where<BuildingBuildData>(all, b => b.Name.Contains(query, StringComparison.OrdinalIgnoreCase))];
        if (named.Count == 1) return named[0];
        var unlocked = named.Where(b => player.Build.Unlocked().Contains(b.Id)).ToList();
        if (unlocked.Count == 1) return unlocked[0];
        error = named.Count == 0
            ? $"no building '{query}' (build-list shows the types)"
            : $"'{query}' matches {named.Count} buildings; use the record id: {string.Join(", ", named.Take(6).Select(b => $"{b.Id} ({b.Name})"))}";
        return null;
    }

    /// <summary>
    /// The buildings the player may place now (or all with <paramref name="all"/>), with their material costs, as a JSON object.
    /// </summary>
    public string ControlBuildListJson(string text, bool all, int limit)
    {
        if (player.Build.Services is not { } host) return "{\"types\":[],\"total\":0}";
        var unlocked = player.Build.Unlocked();
        var list = Enumerable.Where<BuildingBuildData>(host.Menu.Catalog, b => (all || unlocked.Contains(b.Id)) && !b.IsNode
                && (text.Length == 0 || b.Id.Contains(text, StringComparison.OrdinalIgnoreCase)
                || b.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || b.Category.Contains(text, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(b => b.Category, StringComparer.Ordinal).ThenBy(b => b.Name, StringComparer.Ordinal).ToList();
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("total", list.Count);
            w.WriteStartArray("types");
            foreach (var b in list.Take(limit))
            {
                w.WriteStartObject();
                w.WriteString("id", b.Id);
                w.WriteString("name", b.Name);
                w.WriteString("category", b.Category);
                w.WriteBoolean("unlocked", unlocked.Contains(b.Id));
                w.WriteStartArray("materials");
                foreach (var m in b.Materials)
                {
                    w.WriteStartObject();
                    w.WriteString("item", host.ItemName(m.Item));
                    w.WriteString("record", m.Item);
                    w.WriteNumber("required", R1(m.Required));
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// What the selection holds of an item record (null when a selected character's grid is not published yet).
    /// </summary>
    int? ControlHolds(IReadOnlyList<CharacterId> who, string record)
    {
        int sum = 0;
        foreach (var id in who)
        {
            if (ControlCharacter(id)?.ItemGrid is not { } grid) return null;
            foreach (var it in grid.Items) if (it.Record == record) sum += it.Quantity;
        }
        return sum;
    }

    /// <summary>
    /// Build mode's confirm without the pointer: the ghost is judged by the same <see cref="PlacementCheck"/> the build ghost uses, then
    /// <see cref="PlaceBuildings"/> goes out (which also sends the selection to build it). Refused with the reason when the type is unknown or
    /// locked, the spot fails the placement rules, or the selection does not hold the materials (unless <paramref name="anyway"/>: a base store may
    /// supply them). <paramref name="json"/> is the structured reply. With <paramref name="top"/> the site stands on the highest walkable surface at
    /// x z (a carrier's open floor), as the ghost does on a raised surface.
    /// </summary>
    public bool ControlBuild(string type, float x, float z, float yawDegrees, bool anyway, out string message, out string json, bool top = false)
    {
        json = "";
        if (player.Build.Services is not { } host)
        {
            message = "refused: no build services (no world loaded)";
            return false;
        }

        if (ControlBuildingData(type, out string error) is not { } data)
        {
            message = "refused: " + error;
            return false;
        }

        if (!player.Build.Unlocked().Contains(data.Id))
        {
            message = $"refused: {data.Name} ({data.Id}) is not unlocked by research (build-list shows what is)";
            return false;
        }

        var query = player.Build.AtJoints(ControlBuildQuery(host, data, x, z, yawDegrees, top, out var position, out var rotation));

        var failure = PlacementCheck.Evaluate(query, out var refusal);
        if (failure != PlacementFailure.None)
        {
            message = $"refused: {PlacementCheck.Message(failure, refusal)} ({failure}) at {x:0.#} {z:0.#}";
            return false;
        }
        var who = ControlOrderers();
        var missing = new List<(string Item, float Required, int Have)>();
        bool unknown = false;
        foreach (var m in data.Materials)
        {
            if (ControlHolds(who, m.Item) is not { } have)
            {
                unknown = true;
                break;
            }

            if (have < m.Required) missing.Add((host.ItemName(m.Item), m.Required, have));
        }
        json = ControlBuildJson(host, data, position, yawDegrees, anyway, who, missing, unknown);
        if (missing.Count > 0 && !anyway)
        {
            message = $"refused: {data.Name} "
                + $"needs {string.Join(", ", missing.Select(m => $"{m.Required:0.#} x {m.Item} (the selection holds {m.Have})"))}; "
                + $"give them to the builder, or pass --anyway to place the site and supply it from a store";
            return false;
        }
        player.Say(new PlaceBuildings([new PlannedBuilding(data.Id, position, rotation)]) { Tick = player.Session.CommandTick });
        message = $"placed {data.Name} ({data.Id}) at {position.X:0.#} {position.Y:0.#} {position.Z:0.#} yaw {yawDegrees:0.#}; {who.Count} selected "
            + $"character(s) sent to build "
            + $"it{(who.Count == 0 ? " (nobody is selected: select builders and then 'work <site id>': observe.buildings.own lists the site)" : "")}"
            + $"{(unknown ? " (materials not checked: select the builders a tick earlier)" : "")}"
            + $"{(missing.Count > 0 ? " (materials missing, --anyway)" : "")}";
        return true;
    }

    /// <summary>
    /// The site's pose at x z as build mode places it (tilted to the ground as far as the building allows, a snapping ghost upright, settled onto
    /// a step; on the highest walkable surface level with <paramref name="top"/>) and the placement query that judges it.
    /// </summary>
    PlacementQuery ControlBuildQuery(BuildServices host, BuildingBuildData data, float x, float z, float yawDegrees, bool top,
        out Vector3 position, out Quaternion rotation)
    {
        if (top && player.Picking.SurfaceBelow?.Invoke(new Vector3(x, float.MaxValue, z)) is { } surface
            && surface > player.Ground(x, z) + 1)
        {
            rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDegrees * MathF.PI / 180);
            position = new Vector3(x, surface, z);
            var shot = player.Session.CurrentSnapshot;
            var floor = BuildMode.FloorUnder(shot, position);
            rotation = BuildMode.FloorTurn(shot, position, yawDegrees * MathF.PI / 180) ?? rotation;
            return new PlacementQuery(data, position, rotation, yawDegrees * MathF.PI / 180, 0, host.PartsAt(data.Id, position), [], shot.Characters,
                shot.Buildings, host.Towns(), host.PlayerFactionId(), host.Placement) { Surface = surface, Carrier = floor };
        }

        float yaw = yawDegrees * MathF.PI / 180;
        var footprint = host.Placement.Footprint(data.Id);
        var box = footprint?.Bounds ?? (new Vector2(-4), new Vector2(4));
        var at = new Vector2(x, z);
        var normal = PlacementCheck.SnappingGhost(data) ? Vector3.UnitY : PlacementCheck.GroundNormal(host.Placement.Ground, at, yaw, box);
        float angle = MathF.Acos(Math.Clamp(normal.Y, -1, 1)) * (data.GhostMatchesSlope ? 1 : BuildMode.DefaultTilt);
        if (data.MaxSlope > 0) angle = MathF.Min(angle, data.MaxSlope * MathF.PI / 180);
        var axis = Vector3.Cross(Vector3.UnitY, normal);
        var tilt = axis.LengthSquared() < 1e-10f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle);
        rotation = tilt * Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        position = new Vector3(x, player.Ground(x, z), z);
        var snapshot = player.Session.CurrentSnapshot;
        var query = new PlacementQuery(data, position, rotation, yaw, 0, host.PartsAt(data.Id, position), [], snapshot.Characters, snapshot.Buildings,
            host.Towns(), host.PlayerFactionId(), host.Placement);
        if (PlacementCheck.Settle(query) is { } settled)
        {
            position.Y += settled.Step;
            query = query with { Position = position };
        }
        return query;
    }

    /// <summary>
    /// The <c>build</c> reply: the record, the pose, each material (required and held) and what is missing.
    /// </summary>
    string ControlBuildJson(BuildServices host, BuildingBuildData data, Vector3 position, float yawDegrees, bool anyway,
        IReadOnlyList<CharacterId> who,
        List<(string Item, float Required, int Have)> missing, bool unknown)
    {
        using (var stream = new MemoryStream())
        {
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("record", data.Id);
                w.WriteString("name", data.Name);
                WritePosition(w, "position", position);
                w.WriteNumber("yaw", R1(yawDegrees));
                w.WriteBoolean("placed", missing.Count == 0 || anyway);
                w.WriteStartArray("materials");
                foreach (var m in data.Materials)
                {
                    w.WriteStartObject();
                    w.WriteString("item", host.ItemName(m.Item));
                    w.WriteNumber("required", R1(m.Required));
                    if (!unknown) w.WriteNumber("held", ControlHolds(who, m.Item) ?? 0);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("missing");
                foreach (var (item, req, have) in missing)
                {
                    w.WriteStartObject();
                    w.WriteString("item", item);
                    w.WriteNumber("required", R1(req));
                    w.WriteNumber("held", have);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteNumber("builders", who.Count);
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }

    #endregion

    #region Production

    /// <summary>
    /// The selection operates the machine at <paramref name="site"/> (one of the player's, operable by hand or automatic).
    /// </summary>
    public bool ControlOperate(string site, out string message)
    {
        string id = site.StartsWith("b:", StringComparison.OrdinalIgnoreCase) ? site[2..] : site;
        var snap = player.Session.CurrentSnapshot;
        var machine = snap.Machines.FirstOrDefault(m => m.Site == id);
        if (machine is null)
        {
            message = $"refused: no machine '{site}' (observe.machines lists them: a complete building of yours with a machine)";
            return false;
        }

        if (!machine.Operable && !machine.IsAutomatic)
        {
            message = $"refused: {machine.Record} cannot be operated by hand";
            return false;
        }

        return ControlOrder(w => new OperateOrder(w, id) { Tick = player.Session.CommandTick }, $"operate {machine.Record} {site}", out message);
    }

    /// <summary>
    /// The research state as JSON (<see cref="WriteResearch"/>, at most 40 options).
    /// </summary>
    public string ControlResearchJson()
    {
        var r = player.Session.CurrentSnapshot.Research;
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            WriteResearch(w, r, 40);
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Writes the research state: levels, rate, finished and known counts, the queue, and up to <paramref name="limit"/> options not known or begun.
    /// </summary>
    void WriteResearch(Utf8JsonWriter w, ResearchSnapshot r, int limit)
    {
        w.WriteStartObject();
        w.WriteNumber("techLevel", r.TechLevel);
        w.WriteNumber("benchLevel", r.BenchLevel);
        w.WriteNumber("rate", R2(r.Rate));
        w.WriteNumber("finished", r.Finished);
        w.WriteNumber("knownCount", r.Known.Count);
        w.WriteStartArray("queue");
        foreach (var q in r.Queue)
        {
            w.WriteStartObject();
            w.WriteString("id", q.Id);
            w.WriteString("name", q.Name);
            w.WriteNumber("progress", R2(q.Progress));
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteNumber("availableCount", r.Available.Count);
        w.WriteStartArray("available");
        foreach (var o in r.Available.Where(o => !r.Known.Contains(o.Id) || o.Progress > 0).Take(limit))
        {
            w.WriteStartObject();
            w.WriteString("id", o.Id);
            w.WriteString("name", o.Name);
            w.WriteNumber("level", o.Level);
            w.WriteNumber("hours", R1(o.Hours));
            w.WriteBoolean("affordable", o.Affordable);
            w.WriteBoolean("benchTooLow", o.BenchTooLow);
            w.WriteBoolean("requirementsUnmet", o.RequirementsUnmet);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>
    /// Queues the research <paramref name="query"/> names (an id or name, exact, else contained); refused when it names none or several, the bench is
    /// too low or it is queued.
    /// </summary>
    public bool ControlQueueResearch(string query, out string message)
    {
        var r = player.Session.CurrentSnapshot.Research;
        var hits = r.Available.Where(o => o.Id.Equals(query, StringComparison.OrdinalIgnoreCase)
            || o.Name.Equals(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hits.Count == 0)
            hits = [.. r.Available.Where(o => o.Name.Contains(query, StringComparison.OrdinalIgnoreCase))];
        if (hits.Count != 1)
        {
            message = hits.Count == 0
                ? $"refused: no queueable research '{query}' (research list shows them)"
                : $"refused: '{query}' matches {hits.Count}: {string.Join(", ", hits.Take(6).Select(h => h.Name))}";
            return false;
        }

        var o = hits[0];
        if (o.BenchTooLow)
        {
            message = $"refused: {o.Name} needs a higher research bench level";
            return false;
        }

        if (o.RequirementsUnmet)
        {
            message = $"refused: {o.Name} has unmet requirements";
            return false;
        }

        if (r.Queue.Any(q => q.Id == o.Id))
        {
            message = $"refused: {o.Name} is already queued";
            return false;
        }

        player.Say(new QueueResearch(o.Id) { Tick = player.Session.CommandTick });
        message = $"research queued: {o.Name} ({o.Id}){(o.Paid || o.Affordable ? "" : "; its cost is not held by the benches, so it may not start")}";
        return true;
    }

    /// <summary>
    /// At crafting bench <paramref name="site"/>: lists its recipes as JSON without <paramref name="recipe"/>, else queues <paramref name="count"/>
    /// of the unlocked recipe it names.
    /// </summary>
    public bool ControlCraft(string site, string? recipe, int count, out string message, out string json)
    {
        json = "";
        string id = site.StartsWith("b:", StringComparison.OrdinalIgnoreCase) ? site[2..] : site;
        if (!player.Session.CurrentSnapshot.Crafts.TryGetValue(id, out var published))
        {
            message = $"refused: '{site}' is not one of your crafting benches";
            return false;
        }

        // The rows the ITEMS list shows, the ones the player can click.
        var options = published.Where(o => o.Listed).ToList();

        if (recipe is null)
        {
            json = JsonSerializer.Serialize(new { site = id, recipes = options.Take(60)
                .Select(o => new { key = o.Key, name = o.Name, unlocked = o.Unlocked, hours = R1(o.Hours),
                inputs = o.Inputs.Select(i => new { i.Name, i.PerItem }) }) });
            message = $"{options.Count} recipes";
            return true;
        }
        var hits = options.Where(o => o.Key.Equals(recipe, StringComparison.OrdinalIgnoreCase)
            || o.Name.Equals(recipe, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hits.Count == 0)
            hits = [.. options.Where(o => o.Name.Contains(recipe, StringComparison.OrdinalIgnoreCase))];
        if (hits.Count != 1)
        {
            message = hits.Count == 0
                ? $"refused: no recipe '{recipe}' at {site} (craft {site} lists them)"
                : $"refused: '{recipe}' matches {hits.Count}: {string.Join(", ", hits.Take(6).Select(h => h.Name))}";
            return false;
        }

        if (!hits[0].Unlocked)
        {
            message = $"refused: {hits[0].Name} is not unlocked (research)";
            return false;
        }

        player.Say(new QueueCraft(id, hits[0].Key, count) { Tick = player.Session.CommandTick });
        message = $"craft queued: {count} x {hits[0].Name} at {site} (a smith must work the bench: operate {site})";
        return true;
    }

    #endregion

    #region Observe

    /// <summary>
    /// The hostile characters seen dead, for observe's score.
    /// </summary>
    internal readonly AgentKillCounter Kills = new(player);

    /// <summary>
    /// The stance names set in <paramref name="o"/>, comma-separated.
    /// </summary>
    static string StanceText(CharacterOrders o) => string.Join(',', StanceNames.Where(s => (o & s.Order) != 0).Select(s => s.Name));

    /// <summary>
    /// Writes <paramref name="p"/>'s x and z as an array named <paramref name="name"/>, one decimal.
    /// </summary>
    void WriteXz(Utf8JsonWriter w, string name, Vector3 p)
    {
        w.WriteStartArray(name);
        w.WriteNumberValue(R1(p.X));
        w.WriteNumberValue(R1(p.Z));
        w.WriteEndArray();
    }

    /// <summary>
    /// One squad member for observe: everything the snapshot holds, which is more for a selected character (limbs, inventory, skills) than for the
    /// others.
    /// </summary>
    void WriteSquadMember(Utf8JsonWriter w, CharacterSnapshot c, bool full)
    {
        var at = player.Where(c);
        bool detail = c.Hud is not null || c.HealthParts.Count > 0;
        w.WriteStartObject();
        w.WriteString("id", CharacterKey(c.Id));
        w.WriteString("name", c.Name);
        w.WriteBoolean("selected", c.Selected);
        w.WriteString("state", StateWord(c));
        w.WriteString("detail", detail ? "full" : "basic (select the character for limbs, inventory and skills)");
        WritePosition(w, "position", at);
        WriteMemberHealth(w, c, full);
        w.WriteString("task", c.Task.ToString());
        w.WriteString("order", c.Activity is { Length: > 0 } a ? a : c.Task.ToString());
        w.WriteBoolean("inCombat", c.InCombat);
        w.WriteBoolean("weaponDrawn", c.WeaponDrawn);
        w.WriteString("stance", StanceText(c.Orders));
        WriteMemberInventory(w, c, full);
        WriteMemberSkills(w, c, full);
        w.WriteEndObject();
    }

    /// <summary>
    /// A squad member's health: hp, worst limb, blood, hunger, bleeding and the hurt limbs (every limb with <paramref name="full"/>).
    /// </summary>
    static void WriteMemberHealth(Utf8JsonWriter w, CharacterSnapshot c, bool full)
    {
        if (c.HealthParts.Count > 0)
        {
            float flesh = c.HealthParts.Sum(p => p.Flesh), max = c.HealthParts.Sum(p => p.Maximum);
            w.WriteNumber("hp", R1(flesh));
            w.WriteNumber("hpMax", R1(max));
        }
        else
        {
            w.WriteNull("hp");
            w.WriteNull("hpMax");
        }

        if (c.Body is { } b)
        {
            w.WriteNumber("worstLimb", R2(b.WorstPart));   // fraction of the worst body part's maximum (below 0 means that limb is past its KO point)
            w.WriteNumber("blood", R2(b.Blood));
            w.WriteNumber("hunger", R2(b.Hunger));   // 3 fed .. 0 starving; characters eat food they carry by themselves
            w.WriteBoolean("needsAid", b.NeedsAid);
            if (b.Unconscious) w.WriteNumber("koSeconds", R1(b.KoTimer));
        }
        else
        {
            w.WriteNull("worstLimb");
            w.WriteNull("blood");
            w.WriteNull("hunger");
        }

        if (c.Hud is { } hud) w.WriteNumber("bleeding", R2(hud.Bleeding));
        else w.WriteNull("bleeding");
        if (c.HealthParts.Count > 0)
        {
            w.WriteStartArray("limbs");
            foreach (var p in c.HealthParts)
            {
                if (!full && p.Maximum > 0 && p.Flesh >= p.Maximum * 0.999f) continue;
                w.WriteStartObject();
                w.WriteString("part", p.Name);
                w.WriteNumber("hp", R1(p.Flesh));
                w.WriteNumber("max", R1(p.Maximum));
                if (p.Bandage > 0) w.WriteNumber("bandage", R1(p.Bandage));
                if (p.Limb != Simulation.Bodies.LimbState.Original) w.WriteString("limb", p.Limb.ToString());
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        else w.WriteNull("limbs");
    }

    /// <summary>
    /// A squad member's inventory: weight, capacity and the items (up to 40, or 120 with <paramref name="full"/>).
    /// </summary>
    static void WriteMemberInventory(Utf8JsonWriter w, CharacterSnapshot c, bool full)
    {
        if (c.ItemGrid is { } grid)
        {
            w.WriteStartObject("inventory");
            w.WriteNumber("weightKg", R1(grid.TotalWeight));
            if (grid.CarryCapacity is { } cap) w.WriteNumber("capacityKg", R1(cap));
            else w.WriteNull("capacityKg");
            w.WriteNumber("count", grid.Items.Count);
            w.WriteStartArray("items");
            foreach (var it in grid.Items.Take(full ? 120 : 40))
            {
                w.WriteStartObject();
                w.WriteString("name", it.Name);
                w.WriteString("record", it.Record);
                w.WriteNumber("qty", it.Quantity);
                w.WriteString("slot", it.Section);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        else w.WriteNull("inventory");
    }

    /// <summary>
    /// A squad member's main skills, and with <paramref name="full"/> every stat of its character screen.
    /// </summary>
    static void WriteMemberSkills(Utf8JsonWriter w, CharacterSnapshot c, bool full)
    {
        if (c.Skills is { } s)
        {
            w.WriteStartObject("skills");
            w.WriteNumber("attack", R1(s.Attack));
            w.WriteNumber("defence", R1(s.Defence));
            w.WriteNumber("dodge", R1(s.Dodge));
            w.WriteNumber("toughness", R1(s.Toughness));
            w.WriteNumber("strength", R1(s.Strength));
            w.WriteNumber("athletics", R1(s.Athletics));
            w.WriteEndObject();
        }
        else w.WriteNull("skills");
        if (full && c.Hud is { } h)
        {
            w.WriteStartObject("stats");
            foreach (var line in h.Stats)
            {
                if (line.Text is null) w.WriteNumber(line.Label, R1(line.Value));
            }
            w.WriteEndObject();
        }
    }

    /// <summary>
    /// Writes a nearby character's entry: id, name, faction, distance, position, state and worst limb; a threat's combat state, else whether a downed
    /// one is lootable.
    /// </summary>
    void WriteNearby(Utf8JsonWriter w, CharacterSnapshot c, Vector3 from, bool threat)
    {
        var at = player.Where(c);
        w.WriteStartObject();
        w.WriteString("id", CharacterKey(c.Id));
        w.WriteString("name", c.Name);
        w.WriteString("faction", player.FactionName?.Invoke(c.Faction));
        w.WriteNumber("dist", R1(Vector2.Distance(new Vector2(at.X, at.Z), new Vector2(from.X, from.Z))));
        WriteXz(w, "pos", at);
        w.WriteString("state", StateWord(c));
        if (c.Body is { } b) w.WriteNumber("worstLimb", R2(b.WorstPart));
        else w.WriteNull("worstLimb");
        if (threat)
        {
            w.WriteBoolean("inCombat", c.InCombat);
            w.WriteBoolean("armed", c.WeaponDrawn);
            w.WriteString("task", c.Task.ToString());
        }
        else if (c.Body is { Unconscious: true } or { Dead: true })
            w.WriteBoolean("lootable", c.CanOpenInventory || c.Body is { Dead: true });
        w.WriteEndObject();
    }

    /// <summary>
    /// The values of the last <c>observe --brief</c> (raw JSON per field), for <c>--changed</c>.
    /// </summary>
    Dictionary<string, string>? _lastBrief;

    /// <summary>
    /// The world numbers <c>observe</c> reports besides the snapshot's: the tick, whether it is day, the game hours, the player's money and faction and the
    /// length of a tick.
    /// </summary>
    readonly record struct ObserveFacts(long Tick, bool Daytime, double GameHours, long Money, int Faction, double TickSeconds);

    /// <summary>
    /// The world numbers of <see cref="ObserveFacts"/>: a session with a world gives its own; a replica's (no world) are the snapshot's and the clock's.
    /// </summary>
    ObserveFacts Facts()
    {
        if (player.Session is Host.WorldSession { World: { } world })
            return new(world.Tick, world.Daytime, world.GameHours, world.Player.Money, world.Player.Faction, world.TickSeconds);

        var session = player.Session;
        var viewer = session.CurrentSnapshot.Viewer;
        return new(session.CommandTick, session.Clock.IsDaytime, session.Clock.TotalHours, viewer.Money, viewer.Faction, session.Simulation.TickSeconds);
    }

    /// <summary>
    /// The terse state for polling (<c>observe --brief</c>, about 200 bytes): tick, clock, paused, speed, the lead's id, name, position [x,z], state,
    /// hp fraction, task, order, the squad as "alive/total", the nearest hostile's distance (null: none) and money. With
    /// <paramref name="changedOnly"/> only the fields that differ from the last brief call (always <c>tick</c>); the first call gives all.
    /// </summary>
    public string ControlBriefJson(bool changedOnly)
    {
        var snap = player.Session.CurrentSnapshot;
        var facts = Facts();
        var squad = snap.Characters.Where(c => c.IsPlayer).ToList();
        var lead = squad.FirstOrDefault(c => c.Selected) ?? squad.FirstOrDefault();
        var inv = CultureInfo.InvariantCulture;
        static string Str(string? v) => v is null ? "null" : JsonSerializer.Serialize(v);
        var f = new List<(string Key, string Value)>();
        double hour = player.Session.Clock.HourOfDay;
        f.Add(("tick", facts.Tick.ToString(inv)));
        f.Add(("clock", Str($"{(int)hour:00}:{(int)((hour - Math.Floor(hour)) * 60):00}")));
        f.Add(("paused", player.Session.Simulation.IsPaused ? "true" : "false"));
        f.Add(("speed", player.Session.Simulation.Speed.ToString(inv)));
        if (lead is null) f.Add(("lead", "null"));
        else
        {
            var at = player.Where(lead);
            f.Add(("lead", Str(CharacterKey(lead.Id))));
            f.Add(("name", Str(lead.Name)));
            f.Add(("squadName", Str(snap.PlayerSquads.FirstOrDefault(q => q.Members.Contains(lead.Id))?.Name)));
            f.Add(("pos", $"[{Math.Round(at.X, 1).ToString(inv)},{Math.Round(at.Z, 1).ToString(inv)}]"));
            f.Add(("state", Str(StateWord(lead))));
            double max = lead.HealthParts.Sum(p => (double)p.Maximum);
            f.Add(("hp", max > 0 ? Math.Round(lead.HealthParts.Sum(p => (double)Math.Max(0, p.Flesh)) / max, 2).ToString(inv) : "null"));
            f.Add(("task", Str(lead.Task.ToString())));
            f.Add(("order", Str(lead.Activity is { Length: > 0 } a ? a : lead.Task.ToString())));
            var flat = new Vector2(at.X, at.Z);
            double? threat = null;
            foreach (var c in snap.Characters)
            {
                if (c.IsPlayer || c.Body is { Dead: true } or { Unconscious: true } || !(c.HostileToPlayer || c.FightsPlayer))
                    continue;
                var p = player.Where(c);
                double d = Vector2.Distance(new Vector2(p.X, p.Z), flat);
                if (threat is null || d < threat) threat = d;
            }
            f.Add(("threat", threat is { } t ? Math.Round(t, 1).ToString(inv) : "null"));
            f.Add(("combat", Str(Combat.ControlCombatLine(lead))));
        }
        f.Add(("squad", Str($"{squad.Count(c => c.Body is { Dead: false, Unconscious: false })}/{squad.Count}")));
        f.Add(("money", facts.Money.ToString(inv)));
        var previous = _lastBrief;
        _lastBrief = f.ToDictionary(x => x.Key, x => x.Value);
        var sb = new StringBuilder("{");
        bool first = true;
        foreach (var (key, value) in f)
        {
            if (changedOnly && previous is not null && key != "tick" && previous.TryGetValue(key, out var old) && old == value)
                continue;
            if (!first) sb.Append(',');
            first = false;
            sb.Append('"').Append(key).Append("\":").Append(value);
        }
        return sb.Append('}').ToString();
    }

    /// <summary>
    /// The one JSON for a decision (docs/procedures/agent-play-api.md): time, speed, the squad, what is near (threats, allies, neutrals, animals,
    /// traders, bodies), loose items, buildings, containers, machines, research, resources (null: no cheap listing exists) and a score object. Lists
    /// are cut at a fixed length with the full count beside them.
    /// </summary>
    public string ControlObserveJson(float radius, bool full)
    {
        var snap = player.Session.CurrentSnapshot;
        var facts = Facts();
        var squad = snap.Characters.Where(c => c.IsPlayer).ToList();
        var lead = squad.FirstOrDefault(c => c.Selected) ?? squad.FirstOrDefault();
        var from = lead is null ? player.Session.Camera.Current.Target : player.Where(lead);
        var area = new ObserveArea(from, new Vector2(from.X, from.Z), radius, full);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("tick", facts.Tick);
            WriteObserveTime(w, facts);
            w.WriteBoolean("paused", player.Session.Simulation.IsPaused);
            w.WriteNumber("speed", player.Session.Simulation.Speed);
            WritePosition(w, "origin", from);
            w.WriteNumber("radius", radius);

            // Squad
            w.WriteNumber("squadCount", squad.Count);
            w.WriteStartArray("squad");
            foreach (var c in squad.OrderByDescending(c => c.Selected).Take(full ? 20 : 8))
                WriteSquadMember(w, c, full);
            w.WriteEndArray();
            w.WriteNumber("money", facts.Money);

            WriteObserveNearby(w, snap, lead, area);
            WriteObserveItems(w, snap, area);
            var own = WriteObserveBuildings(w, snap, facts, area);
            WriteObserveContainers(w, snap, area);
            WriteObserveMachines(w, snap, area);

            w.WritePropertyName("research");
            WriteResearch(w, snap.Research, full ? 30 : 8);
            if (ControlResourcesJson(area.Flat) is { } resources)
            {
                w.WritePropertyName("resources");
                w.WriteRawValue(resources);
            }
            else w.WriteNull("resources");   // null until 'prospect' has run in this world

            WriteObserveScore(w, squad, facts, own);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// What <see cref="ControlObserveJson"/> looks at: the place it is seen from (the lead, else the camera's target), its ground plane point, the
    /// radius, and whether the lists are long.
    /// </summary>
    readonly record struct ObserveArea(Vector3 From, Vector2 Flat, float Radius, bool Full)
    {
        /// <summary>
        /// The ground distance of <paramref name="p"/> from the place.
        /// </summary>
        public float D(Vector3 p) => Vector2.Distance(new Vector2(p.X, p.Z), Flat);
    }

    /// <summary>
    /// observe's <c>time</c>: the day, the hour, the clock and whether it is day.
    /// </summary>
    void WriteObserveTime(Utf8JsonWriter w, ObserveFacts facts)
    {
        w.WriteStartObject("time");
        double hour = player.Session.Clock.HourOfDay;
        w.WriteNumber("day", (int)player.Session.Clock.Day);
        w.WriteNumber("hour", R2(hour));
        w.WriteString("clock", $"{(int)hour:00}:{(int)((hour - Math.Floor(hour)) * 60):00}");
        w.WriteBoolean("daytime", facts.Daytime);
        w.WriteNumber("gameHours", R2(facts.GameHours));
        w.WriteEndObject();
    }

    /// <summary>
    /// observe's <c>nearby</c>: the characters within the radius by kind, nearest first.
    /// </summary>
    void WriteObserveNearby(Utf8JsonWriter w, WorldSnapshot snap, CharacterSnapshot? lead, ObserveArea area)
    {
        var (from, radius) = (area.From, area.Radius);
        int listCap = area.Full ? 40 : 12;
        var threats = new List<(float D, CharacterSnapshot C)>();
        var allies = new List<(float D, CharacterSnapshot C)>();
        var neutrals = new List<(float D, CharacterSnapshot C)>();
        var animals = new List<(float D, CharacterSnapshot C)>();
        var traders = new List<(float D, CharacterSnapshot C)>();
        var bodies = new List<(float D, CharacterSnapshot C)>();
        foreach (var c in snap.Characters)
        {
            if (c.IsPlayer) continue;
            float d = area.D(player.Where(c));
            if (d > radius) continue;
            if (c.Body is { Dead: true } or { Unconscious: true } || !c.CarriedBy.IsNone) bodies.Add((d, c));
            // the game's own flags: hostile by faction relation, or fighting the player's characters; animals too (Bonedogs)
            else if (c.HostileToPlayer || c.FightsPlayer) threats.Add((d, c));
            else if (c.Animal) animals.Add((d, c));   // passive wildlife
            else if (c.IsTrader) traders.Add((d, c));
            else if (lead is not null && c.Faction == lead.Faction && c.Faction >= 0) allies.Add((d, c));
            else neutrals.Add((d, c));
        }
        w.WriteStartObject("nearby");
        void List(string name, List<(float D, CharacterSnapshot C)> list, bool threat)
        {
            w.WriteNumber(name + "Count", list.Count);
            w.WriteStartArray(name);
            foreach (var (_, c) in list.OrderBy(i => i.D).Take(listCap)) WriteNearby(w, c, from, threat);
            w.WriteEndArray();
        }
        if (threats.Count > 0) w.WriteNumber("nearestThreat", R1(threats.Min(t => t.D)));
        else w.WriteNull("nearestThreat");
        List("threats", threats, true);
        List("allies", allies, false);
        List("neutrals", neutrals, false);
        List("animals", animals, true);
        List("traders", traders, false);
        List("bodies", bodies, false);
        w.WriteEndObject();
    }

    /// <summary>
    /// observe's <c>groundItems</c>: the loose items within the radius, nearest first.
    /// </summary>
    void WriteObserveItems(Utf8JsonWriter w, WorldSnapshot snap, ObserveArea area)
    {
        var (radius, full) = (area.Radius, area.Full);
        var items = snap.GroundItems.Select(g => (D: area.D(g.Position), G: g)).Where(i => i.D <= radius).OrderBy(i => i.D).ToList();
        w.WriteNumber("groundItemsCount", items.Count);
        w.WriteStartArray("groundItems");
        foreach (var (d, g) in items.Take(full ? 40 : 15))
        {
            w.WriteStartObject();
            w.WriteNumber("id", g.Id);
            w.WriteString("name", g.Name);
            w.WriteNumber("dist", R1(d));
            WriteXz(w, "pos", g.Position);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// observe's <c>buildings</c>: your own sites, and the level's buildings within the radius; returns your own.
    /// </summary>
    List<BuildingSnapshot> WriteObserveBuildings(Utf8JsonWriter w, WorldSnapshot snap, ObserveFacts facts, ObserveArea area)
    {
        var (flat, radius, full) = (area.Flat, area.Radius, area.Full);
        w.WriteStartObject("buildings");
        var own = snap.Buildings.Where(b => b.Owner == facts.Faction && b.LevelPlacement is null).ToList();
        w.WriteNumber("ownCount", own.Count);
        w.WriteStartArray("own");
        foreach (var b in own.OrderBy(b => area.D(b.Position)).Take(full ? 40 : 15))
        {
            w.WriteStartObject();
            w.WriteString("id", "b:" + b.Id);
            w.WriteString("name", player.Build.SiteName(b));
            w.WriteString("record", b.Record);
            WriteXz(w, "pos", b.Position);
            w.WriteNumber("dist", R1(area.D(b.Position)));
            w.WriteBoolean("complete", b.Complete);
            w.WriteNumber("progress", b.Target > 0 ? R2(b.Progress / b.Target) : 1);
            if (b.Destroyed) w.WriteBoolean("destroyed", true);
            if (!b.Complete)
            {
                w.WriteStartArray("materials");
                foreach (var m in b.Materials.Where(m => m.Delivered < m.Required).Take(6))
                {
                    w.WriteStartObject();
                    w.WriteString("item", player.Build.Services?.ItemName(m.Item) ?? m.Item);
                    w.WriteNumber("required", R1(m.Required));
                    w.WriteNumber("delivered", R1(m.Delivered));
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
        var near = new List<(float D, string Id, string Name, Vector3 At)>();
        if (player.Build.Services is { } host)
        {
            foreach (var p in host.Placement.StaticPlacementsAround(flat, radius))
            {
                if (player.LevelEditorPanel.Services?.IsCleared(p.Key) == true) continue;
                float y = p.WorldY ?? player.Ground(p.Position.X, p.Position.Z) + p.Position.Y;
                var at = new Vector3(p.Position.X, y, p.Position.Z);
                float d = area.D(at);
                if (d > radius) continue;
                near.Add((d, "b:" + p.Key, host.WorldInfo(p).Name, at));
            }
        }
        w.WriteNumber("nearCount", near.Count);
        w.WriteStartArray("near");
        foreach (var n in near.OrderBy(n => n.D).Take(full ? 40 : 10))
        {
            w.WriteStartObject();
            w.WriteString("id", n.Id);
            w.WriteString("name", n.Name);
            WriteXz(w, "pos", n.At);
            w.WriteNumber("dist", R1(n.D));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        return own;
    }

    /// <summary>
    /// observe's <c>containers</c>: the containers within the radius (fixture ids, for container-put / building-info).
    /// </summary>
    void WriteObserveContainers(Utf8JsonWriter w, WorldSnapshot snap, ObserveArea area)
    {
        var (radius, full) = (area.Radius, area.Full);
        var boxes = snap.Containers.Select(c => (D: area.D(c.Position), C: c)).Where(i => i.D <= radius).OrderBy(i => i.D).ToList();
        w.WriteNumber("containersCount", boxes.Count);
        w.WriteStartArray("containers");
        foreach (var (d, c) in boxes.Take(full ? 30 : 8))
        {
            w.WriteStartObject();
            w.WriteString("id", c.Id);
            w.WriteString("record", c.Record);
            WriteXz(w, "pos", c.Position);
            w.WriteNumber("dist", R1(d));
            w.WriteBoolean("locked", c.Locked);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// observe's <c>machines</c>: the machines of your complete buildings.
    /// </summary>
    void WriteObserveMachines(Utf8JsonWriter w, WorldSnapshot snap, ObserveArea area)
    {
        bool full = area.Full;
        w.WriteNumber("machinesCount", snap.Machines.Count(m => !m.IsContainer));
        w.WriteStartArray("machines");
        foreach (var m in snap.Machines.Where(m => !m.IsContainer).Take(full ? 40 : 12))
        {
            var bs = snap.Buildings.FirstOrDefault(b => b.Id == m.Site);
            w.WriteStartObject();
            w.WriteString("id", "b:" + m.Site);
            w.WriteString("name", bs is null ? m.Record : player.Build.SiteName(bs));
            w.WriteNumber("status", m.Status);
            w.WriteNumber("operators", m.Operators);
            w.WriteNumber("maxOperators", m.MaxOperators);
            w.WriteBoolean("operable", m.Operable);
            w.WriteBoolean("automatic", m.IsAutomatic);
            if (bs is not null) w.WriteNumber("dist", R1(area.D(bs.Position)));
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// observe's <c>score</c>: the squad alive and its health, the money, your buildings, the kills and the time played.
    /// </summary>
    void WriteObserveScore(Utf8JsonWriter w, List<CharacterSnapshot> squad, ObserveFacts facts, List<BuildingSnapshot> own)
    {
        int alive = squad.Count(c => c.Body is { Dead: false, Unconscious: false });
        var parted = squad.Where(c => c.HealthParts.Count > 0).ToList();
        w.WriteStartObject("score");
        w.WriteNumber("alive", alive);
        w.WriteNumber("squad", squad.Count);
        if (parted.Count > 0)
        {
            w.WriteNumber("hpFraction", R2(parted.Sum(c => c.HealthParts.Sum(p => Math.Max(0, p.Flesh))) / Math.Max(1,
                parted.Sum(c => c.HealthParts.Sum(p => p.Maximum)))));
        }
        else w.WriteNull("hpFraction");
        w.WriteNumber("money", facts.Money);
        w.WriteNumber("buildingsOwned", own.Count);
        w.WriteNumber("buildingsBuilt", own.Count(b => b.Complete));
        w.WriteNumber("kills", Kills.ControlKills());   // hostile characters seen dead since the load
        w.WriteNumber("elapsedGameSeconds", R1(facts.Tick * facts.TickSeconds));
        w.WriteNumber("tick", facts.Tick);
        w.WriteEndObject();
    }

    #endregion

    #region Work, prospecting, equipment and trade

    // More of the agent control channel's play API (docs/procedures/agent-play-api.md): work on a site, prospect (and the last prospecting as
    // observe.resources), equip, carry, trade, and the kill counter.
    // Same rules as the rest of the play API: the game's own commands, to the selection, refused with a reason.
    // ---- work on a site

    /// <summary>
    /// A <see cref="Meitou.Simulation.Construction.BuildOrder"/> on a site of yours (build it, or repair it when it is complete and damaged) for the
    /// selection.
    /// </summary>
    public bool ControlWork(string site, out string message)
    {
        string id = site.StartsWith("b:", StringComparison.OrdinalIgnoreCase) ? site[2..] : site;
        var found = player.Session.CurrentSnapshot.Buildings.FirstOrDefault(b => b.Id == id && b.LevelPlacement is null);
        if (found is null)
        {
            message = $"refused: no site '{site}' of yours (observe.buildings.own lists them)";
            return false;
        }

        if (found.Owner != player.Viewer.Faction)
        {
            message = $"refused: {site} is not yours";
            return false;
        }

        if (found.Dismantling)
        {
            message = $"refused: {site} is being dismantled";
            return false;
        }

        if (found.Complete && !found.NeedsWork)
        {
            message = $"refused: {player.Build.SiteName(found)} is complete and undamaged, nothing to do";
            return false;
        }

        return ControlOrder(w => new BuildOrder(w, id) { Tick = player.Session.CommandTick },
            $"{(found.Complete ? "repair" : "build")} {player.Build.SiteName(found)} b:{id}", out message);
    }

    // ---- prospecting

    /// <summary>
    /// ProspectOrder for the first selected character (the HUD's Prospect button); the result is in observe.resources after about a game second.
    /// </summary>
    public bool ControlProspect(out string message)
    {
        var who = ControlOrderers();
        if (who.Count == 0)
        {
            message = "refused: no character selected (use select first)";
            return false;
        }

        if (ControlCharacter(who[0]) is { } c && c.Task == CharacterTask.Prospect)
        {
            message = $"refused: {c.Name} is already prospecting";
            return false;
        }

        player.Say(new ProspectOrder(who[0]) { Tick = player.Session.CommandTick });
        message = $"prospect issued to {CharacterKey(who[0])}; takes about a game second, then observe.resources holds the result (step 60)";
        return true;
    }

    /// <summary>
    /// The world's newest prospecting or the replica's own report. The side in cells is zero until the map is ready.
    /// </summary>
    string? ControlResourcesJson(Vector2 near)
    {
        var r = player.Session is Host.WorldSession local ? local.World.Prospected : player.Prospecting.Report;
        if (r is null) return null;

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("serial", r.Serial);
            WritePosition(w, "spot", r.Position);
            w.WriteString("prospector", r.Prospector);
            w.WriteString("zone", r.Zone);
            w.WriteNumber("altitude", r.Altitude);
            w.WriteNumber("areaMetres", r.AreaMetres);
            w.WriteNumber("mapSize", r.Map?.Size ?? 0);
            w.WriteStartObject("environment");
            foreach (var l in r.Environment) w.WriteNumber(l.Name, l.Percent);
            w.WriteEndObject();
            w.WriteStartObject("values");
            foreach (var l in r.Resources) w.WriteNumber(l.Name, l.Percent);
            w.WriteEndObject();
            w.WriteStartArray("rocks");
            if (r.Map is { } map)
            {
                for (int i = 0; i < map.Rocks.Count && i < r.Resources.Count; i++)
                {
                    foreach (var rock in map.Rocks[i].OrderBy(k => Vector2.Distance(new Vector2(k.X, k.Z), near)).Take(8))
                    {
                        w.WriteStartObject();
                        w.WriteString("resource", r.Resources[i].Name);
                        w.WriteNumber("x", Math.Round(rock.X, 1));
                        w.WriteNumber("z", Math.Round(rock.Z, 1));
                        w.WriteNumber("value", Math.Round(rock.Value, 2));
                        w.WriteNumber("dist", R1(Vector2.Distance(new Vector2(rock.X, rock.Z), near)));
                        w.WriteEndObject();
                    }
                }
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // ---- equip, carry

    /// <summary>
    /// The right click on an item of the first selected character (<see cref="QuickMoveItem"/>): the item goes to the slot that takes it, a worn one
    /// back to the grid.
    /// </summary>
    public bool ControlEquip(string what, out string message)
    {
        var who = ControlOrderers();
        if (who.Count == 0)
        {
            message = "refused: no character selected (use select first)";
            return false;
        }

        if (ControlCharacter(who[0])?.ItemGrid is not { } grid)
        {
            message = "refused: the inventory is not published yet (step a tick)";
            return false;
        }

        var hits = grid.Items.Where(i => i.Name.Equals(what, StringComparison.OrdinalIgnoreCase)
            || i.Record.Equals(what, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hits.Count == 0)
            hits = [.. grid.Items.Where(i => i.Name.Contains(what, StringComparison.OrdinalIgnoreCase))];
        if (hits.Count == 0)
        {
            message = $"refused: {CharacterKey(who[0])} holds no item '{what}' (observe.squad[].inventory)";
            return false;
        }

        var item = hits[0];
        player.Say(new QuickMoveItem(who[0], InventoryItemToken.Of(item), false, false) { Tick = player.Session.CommandTick });
        message = $"equip (right click) {item.Name} [{item.Section}] "
            + $"of {CharacterKey(who[0])}{(hits.Count > 1 ? $"; {hits.Count - 1} more items match" : "")}";
        return true;
    }

    /// <summary>
    /// Takes a worn item off: <paramref name="what"/> is a slot (head, shirt, armour, legs, boots, back, hip, belt) or an item name; the right click
    /// of a worn item sends it to the grids (the reply cannot know if they had room: observe.squad[].inventory shows).
    /// </summary>
    public bool ControlUnequip(string what, out string message)
    {
        var who = ControlOrderers();
        if (who.Count == 0)
        {
            message = "refused: no character selected (use select first)";
            return false;
        }

        if (ControlCharacter(who[0])?.ItemGrid is not { } grid)
        {
            message = "refused: the inventory is not published yet (step a tick)";
            return false;
        }

        var worn = grid.Items.Where(i => InventoryCommands.IsEquipmentSection(i.Section) && i.Section != "backpack_attach").ToList();
        var item = worn.FirstOrDefault(i => i.Section.Equals(what, StringComparison.OrdinalIgnoreCase))
            ?? worn.FirstOrDefault(i => i.Name.Equals(what, StringComparison.OrdinalIgnoreCase))
            ?? worn.FirstOrDefault(i => i.Name.Contains(what, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            message = $"refused: {CharacterKey(who[0])} wears nothing matching '{what}' (worn "
                + $"slots: {string.Join(", ", worn.Select(i => i.Section))})";
            return false;
        }

        player.Say(new QuickMoveItem(who[0], InventoryItemToken.Of(item), false, false) { Tick = player.Session.CommandTick });
        message = $"unequip (right click) {item.Name} [{item.Section}] of {CharacterKey(who[0])}";
        return true;
    }

    /// <summary>
    /// PickUpOrder: the selection lifts a downed character (carry them, or kidnap a stranger).
    /// </summary>
    public bool ControlCarry(CharacterId target, out string message)
    {
        if (ControlCharacter(target) is not { } t)
        {
            message = $"refused: no character {CharacterKey(target)}";
            return false;
        }

        if (ControlOrderers().Contains(target))
        {
            message = "refused: a character cannot carry itself";
            return false;
        }

        return ControlOrder(w => new Simulation.Carrying.PickUpOrder(w, target) { Tick = player.Session.CommandTick },
            $"carry {t.Name} {CharacterKey(target)}", out message);
    }

    /// <summary>
    /// Puts down what the selection carries.
    /// </summary>
    public bool ControlPutDown(out string message) => ControlOrder(w => new Simulation.Carrying.PutDownOrder(w) { Tick = player.Session.CommandTick },
        "putdown", out message);

    // ---- trade

    /// <summary>
    /// OpenTrade: the first selected character walks to the trader; the window opens in reach (then <c>trade</c> shows it).
    /// </summary>
    public bool ControlTradeOpen(CharacterId trader, out string message)
    {
        var who = ControlOrderers();
        if (who.Count == 0)
        {
            message = "refused: no character selected (use select first)";
            return false;
        }

        if (ControlCharacter(trader) is not { } t)
        {
            message = $"refused: no character {CharacterKey(trader)}";
            return false;
        }

        if (!t.IsTrader)
        {
            message = $"refused: {t.Name} is not a trader (observe.nearby.traders)";
            return false;
        }

        player.Say(new OpenTrade(who[0], trader) { Tick = player.Session.CommandTick });
        message = $"trade open issued: {CharacterKey(who[0])} walks to {t.Name}; step, then 'trade' shows the stock and prices";
        // Whether it answers this customer is published only for the pointed and inspected character, so the reply states the rule.
        if (!t.TradesWithoutTalk && !t.IsPlayer)
            message += " (it trades through its dialogue: a line that leads to no trade opens a talk, and nothing opens when it has no line to say)";
        return true;
    }

    /// <summary>
    /// Closes the open trade; refused when none is open.
    /// </summary>
    public bool ControlTradeClose(out string message)
    {
        if (player.Session.CurrentSnapshot.Trade is null)
        {
            message = "refused: no trade is open";
            return false;
        }

        player.Say(new CloseTrade { Tick = player.Session.CommandTick });
        message = "trade closed";
        return true;
    }

    /// <summary>
    /// The open trade (stock the shop sells, goods of the customer it would buy, both with prices) as JSON; false when none is open.
    /// </summary>
    public bool ControlTradeJson(out string json)
    {
        json = "";
        if (player.Session.CurrentSnapshot.Trade is not { } t) return false;
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            void Items(string name, IReadOnlyList<TradeItemView> list)
            {
                w.WriteNumber(name + "Count", list.Count);
                w.WriteStartArray(name);
                foreach (var i in list.Take(60))
                {
                    w.WriteStartObject();
                    w.WriteString("name", i.Name);
                    w.WriteString("record", i.Record);
                    w.WriteNumber("qty", i.Quantity);
                    w.WriteNumber("price", i.Price);
                    w.WriteNumber("unitPrice", i.UnitPrice);
                    if (i.Stolen) w.WriteBoolean("stolen", true);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteStartObject();
            w.WriteString("customer", CharacterKey(t.Customer));
            w.WriteString("trader", CharacterKey(t.Trader));
            w.WriteString("traderName", t.TraderName);
            w.WriteNumber("shopMoney", t.ShopMoney);
            w.WriteNumber("playerMoney", t.PlayerMoney);
            Items("stock", t.Stock);
            Items("goods", t.Goods);
            w.WriteEndObject();
        }
        json = Encoding.UTF8.GetString(stream.ToArray());
        return true;
    }

    /// <summary>
    /// Buys (<paramref name="buy"/>) or sells <paramref name="count"/> units of the item named <paramref name="what"/> in the open trade.
    /// </summary>
    public bool ControlTradeDeal(bool buy, string what, int count, out string message)
    {
        if (player.Session.CurrentSnapshot.Trade is not { } t)
        {
            message = "refused: no trade is open (trade open <trader>, step, then trade)";
            return false;
        }

        var list = buy ? t.Stock : t.Goods;
        var hits = list.Where(i => i.Name.Equals(what, StringComparison.OrdinalIgnoreCase)
            || i.Record.Equals(what, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hits.Count == 0) hits = [.. list.Where(i => i.Name.Contains(what, StringComparison.OrdinalIgnoreCase))];
        if (hits.Count == 0)
        {
            message = $"refused: the {(buy ? "stock" : "goods")} hold no '{what}' ('trade' lists them)";
            return false;
        }

        var item = hits[0];
        int n = Math.Clamp(count, 1, item.Quantity);
        long cost = item.UnitPrice * n;
        if (buy && cost > t.PlayerMoney)
        {
            message = $"refused: {n} x {item.Name} costs {cost}, you have {t.PlayerMoney}";
            return false;
        }

        if (!buy && cost > t.ShopMoney)
        {
            message = $"refused: the shop pays at most {t.ShopMoney} (this is {cost})";
            return false;
        }

        if (buy)
            player.Say(new BuyItem(item.Token, n) { Tick = player.Session.CommandTick, Equip = false, Into = t.Customer });
        else player.Say(new SellItem(item.Token, n) { Tick = player.Session.CommandTick, From = t.Customer });
        message = $"{(buy ? "buy" : "sell")} {n} x {item.Name} for about {cost} issued";
        return true;
    }

    /// <summary>
    /// One character as observe.nearby lists it (id, name, faction, dist from the lead, pos, state), as JSON; null when it is not in the snapshot.
    /// </summary>
    public string? ControlCharacterJson(CharacterId id)
    {
        if (ControlCharacter(id) is not { } c) return null;
        var lead = player.Selected().FirstOrDefault() ?? player.Session.CurrentSnapshot.Characters.FirstOrDefault(p => p.IsPlayer);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
            WriteNearby(w, c, lead is null ? player.Session.Camera.Current.Target : player.Where(lead), true);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Character ids in the snapshot with how far each is from (x, z), and whether it is down (dead, knocked out or carried): the spawn command's
    /// lookup.
    /// </summary>
    public IEnumerable<(CharacterId Id, float Dist, bool Down, bool Player)> ControlCharactersNear(float x, float z) =>
        player.Session.CurrentSnapshot.Characters.Select(c => (c.Id,
        Vector2.Distance(new Vector2(player.Where(c).X, player.Where(c).Z), new Vector2(x, z)),
        c.Body is { Dead: true } or { Unconscious: true }, c.IsPlayer));

    #endregion
}
