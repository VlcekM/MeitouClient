using System.Diagnostics;
using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// A single immediate move, planned against the replica's streamed meshes. Only exit numbers go to the server.
/// </summary>
sealed class MovePrediction
{
    /// <summary>
    /// The proposed exits by character.
    /// </summary>
    public Dictionary<CharacterId, byte[]> Routes { get; } = [];

    /// <summary>
    /// Local waypoints and the position they started at.
    /// </summary>
    readonly Dictionary<CharacterId, (Vector3 Start, List<Vector3> Path)> _paths = [];

    /// <summary>
    /// Shares four milliseconds of search time across the formation. Unplanned members still receive the same order.
    /// </summary>
    public static MovePrediction? Plan(MoveOrder move, WorldSnapshot latest, WorldSnapshot shown, SeatEcho echo, IWalkability walk)
    {
        if (NavmeshWalkability.Of(walk) is not { } nav) return null;

        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 250;
        var own = latest.Characters.Where(c => c.IsPlayer && c.Faction == latest.Viewer.Faction).ToDictionary(c => c.Id);

        // The server swaps a carried member for its carrier before it reverses an implicit move's selection (OrderGiver.ToCarriers).
        IReadOnlyList<CharacterId> who = move.Characters.Count == 0
            ? [.. Enumerable.Reverse(PlayerInterface.Takers([.. Enumerable.Reverse(echo.OrderedSelection(shown, own))], own.GetValueOrDefault))]
            : PlayerInterface.Takers(move.Characters, own.GetValueOrDefault);
        if (who.Count == 0) return null;

        var kept = who.Select(id => move.Points?.ContainsKey(id) == true).ToArray();
        var spread = Formation.Scatter(who.Count, new Vector2(move.Target.X, move.Target.Z), kept);
        var prediction = new MovePrediction();
        int remaining = MoveRoutes.MaxBytes;
        for (int i = 0; i < who.Count && prediction.Routes.Count < MoveRoutes.MaxCharacters; i++)
        {
            if (Stopwatch.GetTimestamp() >= deadline) break;
            if (!own.TryGetValue(who[i], out var c) || c.Down || prediction.Routes.ContainsKey(c.Id)) continue;

            var goal = kept[i] ? move.Points![c.Id] : new Vector3(spread[i].X, move.Target.Y, spread[i].Y);
            if (!float.IsFinite(goal.X) || !float.IsFinite(goal.Y) || !float.IsFinite(goal.Z)) continue;
            if (walk.TryStand(goal.X, goal.Z, goal.Y, out float y)) goal.Y = y;

            var route = ClientCorridor.Plan(nav, c.Position, goal, deadline, out var path);
            if (route is null || route.Length > remaining) continue;

            prediction.Routes.Add(c.Id, route);
            prediction._paths.Add(c.Id, (c.Position, path));
            remaining -= route.Length;
        }

        return prediction.Routes.Count == 0 ? null : prediction;
    }

    /// <summary>
    /// Previews the route until the server moves the character. Moving only the current interpolation endpoint would replay the step each frame pair.
    /// </summary>
    public WorldSnapshot Show(WorldSnapshot snapshot)
    {
        CharacterSnapshot[]? shown = null;
        for (int i = 0; i < snapshot.Characters.Count; i++)
        {
            var c = snapshot.Characters[i];
            if (!_paths.TryGetValue(c.Id, out var plan) || c.Down || c.Position != plan.Start || plan.Path.Count == 0) continue;

            shown ??= [.. snapshot.Characters];
            var copy = c.Copy();
            copy.Path = plan.Path;
            copy.PathExact = int.MaxValue;

            shown[i] = copy;
        }

        return shown is null ? snapshot : snapshot with { Characters = shown };
    }
}
