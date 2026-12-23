using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Objects;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Game.Title;

/// <summary>
/// Extra presentation-only actors staged for specific title spots (<see cref="TitleSpots.Spot"/>): the interior bar's NPCs and opened interior view
/// (Deadlands) and distant Leviathans (Leviathan Coast).
/// </summary>
sealed class TitleActors
{
    #region State

    /// <summary>
    /// One staged actor: its look, world position, yaw, animation clip, play rate, looping flag, scale, draw distance multiplier and IK mode.
    /// </summary>
    readonly record struct StagedActor(
        CharacterAppearance Appearance,
        Vector3 Position,
        float Yaw,
        string Clip,
        float Rate,
        bool Loop,
        float ClipLength,
        float Scale,
        float DrawDistanceScale,
        CharacterIkMode Ik,
        float PhaseOffset);

    /// <summary>
    /// The draw-key base for <see cref="TitleActors"/>, clear of gameplay characters, the title wanderer and the editor bar's crowd.
    /// </summary>
    const long KeyBase = long.MinValue + (2L << 40);

    /// <summary>
    /// Record ids for the Black Desert City bar's town, residents and Leviathan animal.
    /// </summary>
    const string BlackDesertTownId = "52210-Newwworld.mod", BlackDesertBarResidentsId = "56158-rebirth.mod", LeviathanRecordId = "3967-gamedata.base";

    /// <summary>
    /// Minimum horizontal clearance between staged bar NPCs (world units).
    /// </summary>
    const float FigureClearance = 9;

    /// <summary>
    /// Minimum distance from the camera eye to any staged bar NPC so nobody clips into the lens.
    /// </summary>
    const float CameraClearance = 26;

    /// <summary>
    /// Idle stances held by standing bar patrons.
    /// </summary>
    static readonly string[] Stances = ["idle_stand_relax", "idle_stand_normal", "idle_stand_confident", "idle_stand_timid", "idle_stand_stiff"];

    /// <summary>
    /// Staged actors drawn for the current title spot.
    /// </summary>
    readonly StagedActor[] _actors;

    /// <summary>
    /// The building opened in the interior view with all floors shown (walls, roof and interior furniture visible while keeping the exterior outside
    /// open windows); null for outdoor title spots.
    /// </summary>
    internal IReadOnlyDictionary<string, int>? InteriorView { get; }

    /// <summary>
    /// Whether this scene has any staged actors or interior view.
    /// </summary>
    internal bool Any => _actors.Length > 0 || InteriorView is not null;

    /// <summary>
    /// Creates a container for <paramref name="actors"/> and optional <paramref name="interiorView"/>.
    /// </summary>
    TitleActors(StagedActor[] actors, IReadOnlyDictionary<string, int>? interiorView) => (_actors, InteriorView) = (actors, interiorView);

    #endregion

    #region Building

    /// <summary>
    /// Builds the staged actors and interior view for <paramref name="spot"/> (null when the spot needs none).
    /// </summary>
    internal static TitleActors? Create(TitleSpots.Spot? spot, GameDatabase db, WorldObjects? objects, PopulationData? pop,
        AnimationLibrary? library, AnimationLengths? lengths, Func<float, float, float> ground)
    {
        if (spot is null || (spot.InteriorBuilding is null && !spot.Leviathans)) return null;

        var view = new WorldCamera();
        TitleComposition.Place(view);
        var actors = new List<StagedActor>();
        Dictionary<string, int>? interior = null;

        if (spot.InteriorBuilding is { } key)
        {
            interior = new Dictionary<string, int>(StringComparer.Ordinal) { [key] = FloorSurfaces.AllFloors };
            if (objects is not null && pop?.Appearances is { } appearances)
                AddBarCrowd(actors, key, db, objects, appearances, library, lengths, view.Eye, ground);
        }

        if (spot.Leviathans && pop?.Appearances is { } animalLooks)
            AddLeviathans(actors, db, animalLooks, library, lengths, view, ground);

        return new([.. actors], interior);
    }

    /// <summary>
    /// Appends every staged actor to <paramref name="list"/> at <paramref name="seconds"/> of real time.
    /// </summary>
    internal void Fill(CharacterDrawList list, double seconds)
    {
        float now = (float)seconds;
        for (int i = 0; i < _actors.Length; i++)
        {
            var a = _actors[i];
            float t = (now + a.PhaseOffset) * a.Rate;
            float clipTime = a.Loop ? t : Math.Clamp(t, 0, a.ClipLength * 0.999f);
            IReadOnlyList<CharacterPose> poses = a.Clip.Length > 0 ? [new CharacterPose(a.Clip, clipTime, 1)] : [];
            list.Add(new CharacterInstance(KeyBase + i, a.Appearance, a.Position, a.Yaw, poses)
            {
                Scale = a.Scale,
                DrawDistanceScale = a.DrawDistanceScale,
                FullRateAnimation = a.Loop && a.Rate > 0,
                Ik = a.Ik,
            });
        }
    }

    /// <summary>
    /// Populates the bar's barman, guard and patrons on the real layout spots of <paramref name="buildingKey"/>.
    /// </summary>
    static void AddBarCrowd(List<StagedActor> actors, string buildingKey, GameDatabase db, WorldObjects objects,
        IAppearanceSource appearances, AnimationLibrary? library, AnimationLengths? lengths, Vector3 eye, Func<float, float, float> ground)
    {
        var bar = objects.Levels.Buildings().FirstOrDefault(b => string.Equals(b.Key, buildingKey, StringComparison.Ordinal));
        if (bar is null || db.Find(bar.BuildingId) is not { } record) return;

        var state = bar.StateIn(objects.Levels);
        string layout = bar.LayoutName(state, exterior: false);
        if (layout.Length == 0) return;

        float y = bar.WorldY ?? ground(bar.Position.X, bar.Position.Z) + bar.Position.Y;
        var origin = new Vector3(bar.Position.X, y, bar.Position.Z);
        var resolved = new ResolvedBuilding(bar with { InteriorLayout = layout }, record, origin, Destroyed: false);
        var allSpots = TownBuildings.InteriorSpots(db, objects.Layouts, resolved);
        if (allSpots.Count == 0) return;

        float groundFloorY = allSpots.Min(s => s.Position.Y);
        var floorSpots = allSpots.Where(s => s.Position.Y < groundFloorY + 20 && Vector3.Distance(s.Position, eye) >= CameraClearance).ToList();
        var taken = new List<Vector3>();

        AddBarResidents(actors, db, appearances, library, lengths, floorSpots, taken);
        AddBarPatrons(actors, db, appearances, library, lengths, floorSpots, taken);
    }

    /// <summary>
    /// Places the bar's barman at a shopkeeper spot and its guard at a guard spot.
    /// </summary>
    static void AddBarResidents(List<StagedActor> actors, GameDatabase db, IAppearanceSource appearances, AnimationLibrary? library,
        AnimationLengths? lengths, List<HomeSpot> spots, List<Vector3> taken)
    {
        if (db.Find(BlackDesertBarResidentsId) is not { } residentRecord) return;

        var residents = SquadTemplate.From(residentRecord);
        if (residents.Leader is { } barman && NextClear(spots.Where(s => s.Kind == HomeSpotKind.Shopkeeper), taken) is { } counter)
        {
            TryAddPerson(actors, appearances, library, lengths, barman.Id, residents.Faction, counter.Position, counter.Yaw,
                "idle_stand_confident", seated: false, seed: 101);
            taken.Add(counter.Position);
        }

        if (residents.Squad.FirstOrDefault() is { Id: { Length: > 0 } guardId }
            && NextClear(spots.Where(s => s.Kind == HomeSpotKind.Guard), taken) is { } post)
        {
            TryAddPerson(actors, appearances, library, lengths, guardId, residents.Faction, post.Position, post.Yaw,
                "idle_stand_guard", seated: false, seed: 102);
            taken.Add(post.Position);
        }
    }

    /// <summary>
    /// Places seated and standing patrons from Black Desert City's bar squads on clear stools and floor nodes.
    /// </summary>
    static void AddBarPatrons(List<StagedActor> actors, GameDatabase db, IAppearanceSource appearances, AnimationLibrary? library,
        AnimationLengths? lengths, List<HomeSpot> spots, List<Vector3> taken)
    {
        var patrons = BarPatrons(db);
        if (patrons.Count == 0) return;

        var random = new Random(217);
        int next = 0;
        (string Id, string? Faction) Pick() => patrons[(next++ * 5 + random.Next(patrons.Count)) % patrons.Count];

        foreach (var seat in spots.Where(s => s.Kind is HomeSpotKind.Chair or HomeSpotKind.ThroneSeat && s.SitClip is not null))
        {
            if (taken.Count >= 8) break;
            if (!IsClear(seat.Position, taken)) continue;

            var (id, faction) = Pick();
            TryAddPerson(actors, appearances, library, lengths, id, faction, seat.Position, seat.Yaw, seat.SitClip!, seated: true, seed: 200 + next);
            taken.Add(seat.Position);
        }

        int standing = 0;
        foreach (var node in spots.Where(s => s.Kind == HomeSpotKind.General))
        {
            if (standing >= 3) break;
            if (!IsClear(node.Position, taken)) continue;

            var (id, faction) = Pick();
            string stance = Stances[random.Next(Stances.Length)];
            TryAddPerson(actors, appearances, library, lengths, id, faction, node.Position, node.Yaw, stance, seated: false, seed: 300 + next);
            taken.Add(node.Position);
            standing++;
        }
    }

    /// <summary>
    /// Adds one human/skeleton NPC to <paramref name="actors"/> when its appearance resolves.
    /// </summary>
    static void TryAddPerson(List<StagedActor> actors, IAppearanceSource appearances, AnimationLibrary? library, AnimationLengths? lengths,
        string recordId, string? faction, Vector3 position, float yaw, string clip, bool seated, int seed)
    {
        if (appearances.Create(recordId, faction, seed) is not { } look) return;

        var (rate, loop, length) = ResolveClip(clip, seated, library, lengths);
        actors.Add(new(look, position, yaw, clip, rate, loop, length, Scale: 1, DrawDistanceScale: 1,
            seated ? CharacterIkMode.None : CharacterIkMode.Full, PhaseOffset: seed * 1.7f));
    }

    /// <summary>
    /// Stages two Leviathans off in the distance on the bottom right of the frame.
    /// </summary>
    static void AddLeviathans(List<StagedActor> actors, GameDatabase db, IAppearanceSource appearances, AnimationLibrary? library,
        AnimationLengths? lengths, WorldCamera view, Func<float, float, float> ground)
    {
        if (db.Find(LeviathanRecordId) is not { Type: FcsRecordType.AnimalCharacter }) return;

        var (clip, rate, loop, length) = ResolveAnimalClip(LeviathanRecordId, library, lengths);
        var right = Vector3.Normalize(Vector3.Cross(view.Forward, Vector3.UnitY) with { Y = 0 });
        var ahead = Vector3.Normalize(view.Forward with { Y = 0 });
        var heading1 = Vector3.Normalize(ahead * 0.45f - right * 0.89f);
        var heading2 = Vector3.Normalize(ahead * 0.30f - right * 0.95f);

        (Vector2 Screen, Vector3 Heading, float Scale, int Seed)[] pair =
        [
            (new(0.73f, 0.72f), heading1, 1.05f, 401),
            (new(0.84f, 0.77f), heading2, 0.82f, 402),
        ];

        foreach (var (screen, heading, scale, seed) in pair)
        {
            if (appearances.Create(LeviathanRecordId, null, seed) is not { } look) continue;

            var at = TitleComposition.GroundUnder(view, screen, ground);
            float yaw = MathF.Atan2(heading.X, heading.Z);
            float distance = Vector3.Distance(view.Eye, at);
            float drawScale = MathF.Max(7f, distance / 1200f);
            actors.Add(new(look, at, yaw, clip, rate, loop, length, scale, drawScale, CharacterIkMode.None, seed * 2.3f));
        }
    }

    /// <summary>
    /// Characters from Black Desert City's <c>bar squads</c> references, with their squad faction.
    /// </summary>
    static List<(string Id, string? Faction)> BarPatrons(GameDatabase db)
    {
        var patrons = new List<(string Id, string? Faction)>();
        if (db.Find(BlackDesertTownId) is not { } town) return patrons;

        foreach (var link in town.GetReferences("bar squads"))
        {
            if (db.Find(link.TargetStringId) is not { } record) continue;

            var squad = SquadTemplate.From(record);
            var members = (squad.Leader is { } leader ? [leader] : Array.Empty<RecordLink>())
                .Concat(squad.Squad)
                .Concat(squad.Squad2)
                .Concat(squad.ChooseFrom);
            foreach (var m in members)
            {
                if (db.Find(m.Id)?.Type == FcsRecordType.Character && !patrons.Exists(p => p.Id == m.Id))
                    patrons.Add((m.Id, squad.Faction));
            }
        }

        return patrons;
    }

    /// <summary>
    /// Play rate, loop flag and length of a human/skeleton clip (matching <see cref="Editor.EditorBarScene.EditorClipTime"/>).
    /// </summary>
    static (float Rate, bool Loop, float Length) ResolveClip(string clip, bool seated, AnimationLibrary? library, AnimationLengths? lengths)
    {
        if (library?.IndexOf(clip) is not (>= 0 and int index)) return (1, true, 1);

        var def = library.Definitions[index];
        float rate = (def.PlaySpeed > 0 ? def.PlaySpeed : 1) * (seated ? AnimationSystem.OperateRateUnskilled : 1);
        return (rate, def.Loop, lengths?.Of(def.Clip) ?? 1);
    }

    /// <summary>
    /// Picks a Leviathan's slow idle (or walk) clip from <paramref name="library"/>.
    /// </summary>
    static (string Clip, float Rate, bool Loop, float Length) ResolveAnimalClip(string recordId, AnimationLibrary? library, AnimationLengths? lengths)
    {
        if (library is null || lengths is null || library.Animal(recordId) is not { } animal) return ("", 0, true, 1);

        var plan = new AnimalPlans(library, lengths).Of(animal);
        int clipIndex = plan.Idles.Count > 0 ? plan.Idles[0].Index : plan.Movement.Length > 0 ? plan.Movement[0] : -1;
        if (clipIndex < 0) return ("", 0, true, 1);

        var def = library.Definitions[clipIndex];
        float rate = def.PlaySpeed > 0 ? def.PlaySpeed : 1;
        return (def.Clip, rate, true, plan.Lengths.Of(def.Clip));
    }

    /// <summary>
    /// First spot in <paramref name="spots"/> clear of <paramref name="taken"/>.
    /// </summary>
    static HomeSpot? NextClear(IEnumerable<HomeSpot> spots, List<Vector3> taken)
    {
        foreach (var spot in spots)
            if (IsClear(spot.Position, taken)) return spot;
        return null;
    }

    /// <summary>
    /// Whether <paramref name="at"/> keeps at least <see cref="FigureClearance"/> from every point in <paramref name="taken"/>.
    /// </summary>
    static bool IsClear(Vector3 at, List<Vector3> taken) =>
        taken.TrueForAll(t => Vector2.Distance(new(at.X, at.Z), new(t.X, t.Z)) >= FigureClearance);

    #endregion
}
