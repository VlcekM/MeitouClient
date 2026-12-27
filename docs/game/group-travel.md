# Group travel (Meitou only)

How the player's characters on one move order stay together. Not in the original, where every character searches for itself
([squads travelling together](pathfinding.md#squads-travelling-together)). Settings: the Fixes page's rows from "Groups keep to one route"
to "Everyone starts and turns alike" (`GroupTravelRows`, `UserConfig.GroupTravel`), held by the world as `World.GroupTravel` (`GroupTravelRules`, copied
on a world swap). None of it runs on a server (`GroupRoutes.Shares`, `MovementSystem.PathAcceleration`), and the rows are not offered there. Ported from the
[Fixed Pathfinding](https://github.com/ExcelRed/Fixed-Pathfinding-Meitou) code mod. Code: `Simulation/Movement/GroupTravel`. 10 units are 1 m.

## Shared routes

- **A group** (`GroupRoutes`, `RouteGroup`): members of one order who start within 200 units of another member and whose goals lie within 80 units.
  Members farther apart form groups of their own. It lasts until its trip ends.
- **The leader** searches the route and extends it with the ordinary long-route rules (`LeadPlan`); the others search only their way onto it and
  off its last turn (`FollowPlan`). The route suits the largest member that has one, the slowest member's water costs (taken again after a change
  of 10 %, looked at every 2 s) and the buildings closed to the group's animals (`GroupNeeds`, `RouteNeeds`). It goes through a building a member
  may not enter only when there is no other way, and that member then goes as far as it can.
- **A blocked member** gets a route from where it stands and the whole group moves onto it, at most once in 10 s (`RouteAnswers`). A member with no
  way onto the route goes its own way and tries to get back every 5 s, up to every 20 s after failures, sooner when the map or a door changed.
  A spot that stopped a member is kept unless only another character stood in the way there (`RouteRequests.Bumped`).
- **Loyalty** (`RouteLoyalty`): when nothing blocks the route, another one is taken only if it saves 5 % of the way left and at least 200 units.

What a search is told beyond the map (closed crossings, tested ground, how much road to plan) goes through `NavAgent.Guide` (`RouteGuide`); without
one a search is unchanged.

## Checking ahead

`RouteCheck` walks the largest member's body along the front member's path with the walkers' own step rules (`Ghost`): one out to "Distance checked
ahead", the others evenly between it and the front. The distance grows to half a second's way at the front's speed and the game speed when that is
farther. Where a body is stopped, the group is led round before anyone gets
there, if there is a way round. The zones along the way ahead are asked for early (`ZonesAhead`, `NavmeshWalkability.GroupZones`), at least 4000 units of it.
F10's Overlays row "Group route checks" draws the bodies as rings (Vulkan only, as "Walk paths").

## Dead ends

The long-range search runs on the 192-unit terrain grid (`CoarseRoute`), which knows no walls. `WayMemory` closes, for the rest of the trip, the grid's
steps between ground the group reaches and ground it does not, and those the loaded navmesh shows a wall across, for the size they were found
with and larger. When no other way is left, the grid search crosses one again.

With "Remember dead ends" they are kept in the world and its save (`DeadEnds`, [file](../formats/save.md#dead-ends)). A closed door alone is
never kept. A kept one is not trusted: when a route would cross it, its zones are loaded and it is tested again, and dropped if it is open.

## Pace

In Group speed (`SpeedMode.Group`) `GroupPace` caps each member by the gap to the one behind it, measured along the route:

- The last member goes at its full speed. One whose gap is over "Slow down from a gap of" goes slower than the one behind, from 1 % less evenly down to
  the lowest speed ("Largest slowdown" under the slowest member's top speed) at "Largest slowdown at a gap of".
- Once its gap is under "Full speed again at a gap of" it goes at the slowest member's top speed.
- A group ahead of another of the same order goes at most 5 % slower than that one's slowest member.
- Nobody waits for a member in another speed mode, fighting, down, carried, or stuck (three failed searches in a row).

It needs shared routes: with "Groups keep to one route" off nobody is slowed. Run and the other speed modes are unchanged.

## Acceleration

"Everyone starts and turns alike" gives every walking character, NPCs and animals too, a human's acceleration, which also sets how fast they turn
(`MovementSystem.PathAcceleration`). Top speeds are unchanged. In the original it is the race's: a Garru takes far longer to reach its speed.
