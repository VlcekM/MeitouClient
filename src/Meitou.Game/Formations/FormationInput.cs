using System.Diagnostics;
using System.Numerics;
using Meitou.Game.Host.Input;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement.Formations;

namespace Meitou.Game.Formations;

/// <summary>
/// The formation drag (docs/game/formations.md; Advanced setting Formation drag): a right press on open ground with two or more characters selected
/// is followed to its release. A click stays the game's move; a drag previews each character's place and orders the formation on the release,
/// each squad in its own shape with Advanced squad formations on (else a line), and each squad keeps the drag's spacing while it follows. A left
/// press while the right button is held cancels it: nothing is ordered and the selection stays. Host thread.
/// </summary>
sealed class FormationInput(PlayerInterface player)
{
    /// <summary>
    /// The RACE field holding the body's radius.
    /// </summary>
    const string FootprintField = "pathfind footprint radius";

    /// <summary>
    /// The drag being followed.
    /// </summary>
    readonly FormationDrag _drag = new();
    /// <summary>
    /// The figures showing the places.
    /// </summary>
    readonly FormationMarkers _markers = new();
    /// <summary>
    /// The real time between frames, for the figures' shrink.
    /// </summary>
    readonly Stopwatch _clock = Stopwatch.StartNew();
    /// <summary>
    /// The press being followed is an attack move's (<see cref="MoveOrder.Attack"/>): its move or formation attacks on arrival.
    /// </summary>
    bool _attack;

    /// <summary>
    /// Whether a right press is being followed.
    /// </summary>
    public bool Active => _drag.Active;

    /// <summary>
    /// A right press on open ground (nothing else took it): taken when Formation drag is on and at least two characters are selected, each squad of
    /// them in its shape; <paramref name="attack"/>: an attack move's.
    /// </summary>
    public bool Press(Vector2 pixel, bool queued, bool attack)
    {
        if (!player.FormationDrag || player.InstantMove) return false;

        _attack = attack;
        var takers = player.OrderTakers().Select(c => c.Id).ToArray();

        return _drag.PressSquads(pixel, queued, Squads(takers, player.Session.CurrentSnapshot, player.SquadFormations));
    }

    /// <summary>
    /// A left press: while a right press is followed it is the cancel (true: the press is taken, the selection stays).
    /// </summary>
    public bool CancelPress()
    {
        if (!_drag.Active) return false;

        Cancel();
        return true;
    }

    /// <summary>
    /// Drops the press and its figures (a cancel, the world gone, the setting turned off).
    /// </summary>
    public void Cancel()
    {
        _drag.Cancel();
        _markers.Clear();
    }

    /// <summary>
    /// Once a frame: follows the press and does what it asks (the figures, the plain move, the formation's orders).
    /// </summary>
    public void Update()
    {
        _markers.Advance(_clock.Elapsed.TotalSeconds);
        _clock.Restart();
        if (!_drag.Active) return;

        var shown = player.Session.CurrentSnapshot.Characters;
        bool held = player.GameHotkeys.ClickKeyHeld(MouseButton.Right) || player.Session.Input.IsClickHeld(player.Session.Bindings, MouseButton.Right);
        var step = _drag.Update(held, player.Mouse, Ground,
            id => shown.FirstOrDefault(c => c.Id == id)?.Position, player.Project, id => RadiusOf(shown.FirstOrDefault(c => c.Id == id)));
        Act(step);
    }

    /// <summary>
    /// Draws this frame's figures.
    /// </summary>
    internal void Draw(ModMeshHost meshes) => _markers.Draw(meshes);

    /// <summary>
    /// Does what a frame of the drag asks.
    /// </summary>
    void Act(FormationStep step)
    {
        switch (step.Kind)
        {
            case FormationStepKind.Preview:
                _markers.Show([.. step.Places.Select(p => OnGround(p.Place))], step.Facing, step.Radii, step.Facings);
                break;
            case FormationStepKind.Move:
                _markers.Clear();
                player.Move(step.Target, step.Queued, _attack);
                player.MoveMarker.PlaceMarker(step.Target, _attack);
                break;
            case FormationStepKind.Formation:
                _markers.Show([.. step.Places.Select(p => OnGround(p.Place))], step.Facing, step.Radii, step.Facings);
                _markers.Fade();
                player.Say(Order(step, player.Session.CommandTick) with { Attack = _attack });
                foreach (var (squad, gap) in Spacing(step, SquadOf(player.Session.CurrentSnapshot)))
                    player.Say(new SquadShapeCommand(squad, Gap: gap) { Tick = player.Session.CommandTick });
                break;
        }
    }

    /// <summary>
    /// The ground under a pixel, as a right click's move takes it.
    /// </summary>
    Vector3? Ground(Vector2 pixel) => player.Ray(pixel) is { } ray ? player.Picking.MoveHit(ray.Origin, ray.Direction) : null;

    /// <summary>
    /// A place lifted onto the ground where the dragged line runs under it (the line's own height stands on a floor or over a dip).
    /// </summary>
    Vector3 OnGround(Vector3 place) =>
        place with { Y = MathF.Max(place.Y, player.Session.Walkability.GroundHeight(place.X, place.Z, place.Y)) };

    /// <summary>
    /// The one move order of an ended drag (docs/game/formations.md "Orders"): every character with its own point (<see cref="MoveOrder.Points"/>),
    /// one speed group as a right click, each turning to its place's facing on arrival (<see cref="MoveOrder.Facings"/>).
    /// </summary>
    internal static MoveOrder Order(FormationStep step, long tick)
    {
        var yaws = new Dictionary<CharacterId, float>();
        for (int i = 0; i < step.Places.Count; i++)
            if (step.FacingAt(i) is { } way && way.LengthSquared() > 1e-8f) yaws[step.Places[i].Who] = Yaw(way);

        return new MoveOrder([.. step.Places.Select(p => p.Who)], step.Target)
        {
            Tick = tick,
            Queued = step.Queued,
            Points = step.Places.ToDictionary(p => p.Who, p => p.Place),
            Facings = yaws.Count > 0 ? yaws : null,
        };
    }

    /// <summary>
    /// The yaw (radians, the characters' <c>atan2(x, z)</c>) of a direction on the ground plane (X, Z).
    /// </summary>
    internal static float Yaw(Vector2 direction) => MathF.Atan2(direction.X, direction.Y);

    /// <summary>
    /// The gap of each squad in a formation's places (<paramref name="squadOf"/> names a character's squad, -1 for none): the squads with at least
    /// two characters placed (<see cref="SquadSpacing.Of"/>).
    /// </summary>
    internal static Dictionary<int, float> Spacing(FormationStep step, Func<CharacterId, int> squadOf)
    {
        var result = new Dictionary<int, float>();
        var groups = step.Places
            .Select((p, i) => (Squad: squadOf(p.Who), Place: new Vector2(p.Place.X, p.Place.Z), Radius: step.RadiusAt(i)))
            .Where(p => p.Squad >= 0)
            .GroupBy(p => p.Squad);
        foreach (var g in groups)
            if (SquadSpacing.Of([.. g.Select(p => p.Place)], [.. g.Select(p => p.Radius)]) is { } gap) result[g.Key] = gap;
        return result;
    }

    /// <summary>
    /// A character's squad in the snapshot, -1 for none.
    /// </summary>
    static Func<CharacterId, int> SquadOf(WorldSnapshot snapshot)
    {
        var squads = snapshot.Characters.Where(c => c.SquadId >= 0).ToDictionary(c => c.Id, c => c.SquadId);
        return id => squads.GetValueOrDefault(id, -1);
    }

    /// <summary>
    /// <paramref name="selected"/> split by squad in the order the selection names them, each with its shape (<paramref name="shaped"/>: the
    /// squad's own, else a line); characters in none of the player's squads together as a line.
    /// </summary>
    internal static IReadOnlyList<(IReadOnlyList<CharacterId> Who, FormationShape Shape)> Squads(IReadOnlyList<CharacterId> selected,
        WorldSnapshot snapshot, bool shaped)
    {
        var squadOf = SquadOf(snapshot);
        var shapes = snapshot.PlayerSquads.ToDictionary(s => s.Id, s => s.Shape);
        return [.. selected
            .GroupBy(squadOf)
            .Select(g => ((IReadOnlyList<CharacterId>)[.. g],
                shaped && g.Key >= 0 && shapes.TryGetValue(g.Key, out var shape) ? shape : FormationShape.Line))];
    }

    /// <summary>
    /// The body radius of a shown character: its race's footprint times the size it is drawn at, as <see cref="CombatSteering.Radius"/> has it; a
    /// person's when its race is not known.
    /// </summary>
    internal static float RadiusOf(CharacterSnapshot? character)
    {
        if (character is null) return FormationLayout.HumanRadius;

        float footprint = character.Appearance?.Race.GetFloat(FootprintField) ?? 0;
        float radius = footprint > 0 ? footprint : FormationLayout.HumanRadius;
        return radius * (character.Scale > 0 ? character.Scale : 1);
    }
}
