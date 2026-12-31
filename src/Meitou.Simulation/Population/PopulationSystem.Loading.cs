using System.Numerics;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Population;

/// <summary>
/// The population behind the loading screen: the builds taken at once and the towns loaded without overrides.
/// </summary>
public sealed partial class PopulationSystem
{
    /// <summary>
    /// Whether the population is being prepared behind the loading screen (<see cref="PrepareLoading"/>), where the original's <c>Loading...</c>
    /// panel shows throughout: <c>SaveManager::loadGame</c> shows it, and the zone cycle's end that hides it waits for the load queues while the
    /// loading screen is up (docs/game/game-loop.md "Loading pause"). A platoon marked to be made afresh comes in as it is then
    /// (<see cref="Activate"/>).
    /// </summary>
    bool _preparingLoad;

    /// <summary>
    /// Queues nearby population and applies completed builds during loading, without moving squads or advancing their timers.
    /// </summary>
    internal bool PrepareLoading(World world, Vector3 cameraFocus)
    {
        _preparingLoad = true;
        try
        {
            return PrepareLoadingStep(world, cameraFocus);
        }
        finally
        {
            _preparingLoad = false;
        }
    }

    /// <summary>
    /// One step of <see cref="PrepareLoading"/>: whether the nearby population is all in.
    /// </summary>
    bool PrepareLoadingStep(World world, Vector3 cameraFocus)
    {
        _focus = cameraFocus;
        world.Uniques.SeedPrisoners(_data.Db);
        RefreshStates(world);
        world.SystemOf<Production.ProductionSystem>()?.WarmForPlay(world);

        // Behind the loading screen the builds are all taken (the original's load thread, not the per-frame queue).
        _drainAll = true;
        try
        {
            Inputs(world, []);
        }
        finally
        {
            _drainAll = false;
        }

        // Towns loaded behind the loading screen keep their TOWN, as the original checks no override then (its ZoneManager +8 byte): the whole step
        // counts (BehindLoadingScreen), the input pass above too.
        RefreshZones(world);

        // A copy, as the tick's own loop: activating can change the registry (a town's squad that lost too many is made afresh as a new platoon).
        // One held with only its dead (Platoon.AwaitsLeave) stays out, as in the tick: activated again it came back held each frame, so a save
        // with one in the loaded area never left the loading screen.
        foreach (var platoon in world.Platoons.All.ToList())
        {
            if (platoon.State == PlatoonState.Unloaded && !platoon.Unmade && !platoon.AwaitsLeave && !WithheldResidents.AllOut(platoon)
                && WantedAtLoad(world, platoon) && ReadyAtLoad(world, platoon))
                Activate(world, platoon);
        }

        foreach (var site in _data.Sites)
        {
            if (!_active.Contains(site.Zone)) continue;
            if (!world.Maps.Patches.Clear.IsEmpty && world.Maps.Patches.ClearsBuildings(site.Zone)) continue;
            if (_states[site.Index].Status != SiteStatus.Loaded) return false;
        }

        foreach (var zone in _active)
        {
            if (_wildByZone.TryGetValue(zone, out var sites))
            {
                foreach (int site in sites)
                {
                    if (_wildStates[site].Status != SiteStatus.Loaded) return false;
                }
            }
        }

        if (world.Platoons.All.Any(p => p.State == PlatoonState.Activating && WantedAtLoad(world, p))) return false;

        // A save's never-made squads that come in at load are made last, once everything else is, so that they take no squad id or character slot that
        // another squad would have had (made at once from the template, they leave nothing activating).
        foreach (var platoon in world.Platoons.All.ToList())
        {
            if (platoon.State == PlatoonState.Unloaded && platoon.Unmade && Wanted(world, platoon) && Ready(world, platoon) && ActivatesAtLoad(platoon, _boxZones))
                Activate(world, platoon);
        }

        return !world.Platoons.All.Any(p => p.State == PlatoonState.Activating && WantedAtLoad(world, p));
    }

    /// <summary>
    /// Loading restores the kept roamer that <see cref="MemberDownInZone"/> held before saving, even with its leader outside the active zones.
    /// </summary>
    bool WantedAtLoad(World world, Platoon p) => Wanted(world, p) || DownAtLoad(world, p) is not null;

    /// <summary>
    /// Whether the population makes <paramref name="p"/> when it can: behind the loading screen what loading makes (<see cref="WantedAtLoad"/>), in
    /// play what the tick's activation makes (<see cref="Wanted"/>).
    /// </summary>
    bool MakesNow(World world, Platoon p) => BehindLoadingScreen(world) ? WantedAtLoad(world, p) : Wanted(world, p);

    /// <summary>
    /// A squad brought in for a nearby wounded member waits for that member's navigation zone, not its distant leader's.
    /// </summary>
    bool ReadyAtLoad(World world, Platoon p)
    {
        if (Wanted(world, p)) return Ready(world, p);

        return DownAtLoad(world, p) is { } at && (ZoneGate is not { } gate || gate(WorldLayout.ZoneOf(at.X, at.Z)));
    }

    /// <summary>
    /// A free, living, unconscious member whose saved place holds a Meitou-kept roamer in the loaded zones. Captives follow their cage or carrier;
    /// this does not move the squad's anchor or apply to the original's persistent squads.
    /// </summary>
    Vector3? DownAtLoad(World world, Platoon p)
    {
        if (p.Pinned || p.Saved is not { StoredTick: < 0 } saved || !Kept(world, p) || OriginalKeeps(p)) return null;

        foreach (var member in saved.Members)
        {
            if (member.Gone || member.IsDead || !member.Unconscious) continue;

            var state = member.Source.GameState;
            if (!saved.Rehomed && HeldSave.StateOf(state) == HeldState.Imprisoned) continue;
            if (state is not null && !state.Bools.GetValueOrDefault("carrying") && !Hand.Read(state, "carrying").IsNull) continue;

            var at = member.Source.Position;
            if (!OutOfZone(at)) return at;
        }

        return null;
    }

    /// <summary>
    /// Whether a wanted platoon comes in behind the loading screen. Every one does except a save's never-made town squad
    /// (<see cref="Platoon.Unmade"/>) outside the zones of the player's box: that one waits its 5 s dwell (<see cref="Platoon.DwellLeft"/>), as the
    /// original's (<b>Observed</b> on one save, a new game saved at once: such squads in the player's zone at once, in the camera block's other zones
    /// 4 to 6 simulated s after load). A never-made wild one comes in at load wherever it is wanted, as the original's 12 desert squads round
    /// Sho-Battai stood at their saved places at the first checkpoint, up to 8 500 away (<b>Observed</b>, one save). <see cref="Platoon.Position"/> is
    /// X and Z.
    /// </summary>
    internal static bool ActivatesAtLoad(Platoon p, IReadOnlySet<ZoneCoordinate> playerBox) =>
        !p.Unmade || p.Origin < 0 || playerBox.Contains(WorldLayout.ZoneOf(p.Position.X, p.Position.Y));
}
