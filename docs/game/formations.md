# Formations (Meitou only)

Two Advanced settings, both off by default: **Formation drag** (`UserConfig.FormationDrag`) and, under it, **Advanced
squad formations** (`UserConfig.SquadFormations`). Neither is in the original game. The world keeps both as `World.FormationDrag` and
`World.SquadFormations` (copied on a world swap). Code: `Game/Formations` (input, figures, Squads tab controls), `Simulation/Movement/Formations`
(layout maths). Ported from the Formations code mod (Meitou-Modding-Ecosystem/Formations); idea from the Meitou Discord.

## Formation drag

With two or more characters selected, hold the right mouse button (the one the Command action is bound to) on open ground (nothing else took the press) and drag sideways: the dragged
line is the formation's front, and the characters walk to stand along it. A longer drag spaces them further apart. Shift queues it as it queues
a move. Off while Instant move is on. The drag takes the right press in place of steering (the move order that follows the pointer while the
button is held, `PlayerInterface.Steer`): with Formation drag on, two or more characters no longer steer, one still does
(`FormationDrag.MinCharacters`).

- Released within 12 screen pixels of the press (`FormationDrag.DragPixels`), it is the game's plain move to the press point, marker included.
- Past 12 pixels it is a drag from the ground under the press to the ground under the pointer; released off the ground, the last line seen is
  ordered.
- A left click while the right button is held cancels it (`FormationInput.CancelPress`): no order, no spacing kept, the selection stays.
- While held, each place is marked by Build mode's green usage-node figure (`nodemarker.mesh`, `FormationMarkers`), turned the way the
  character will face and scaled by its body radius over a person's 4; after the order the figures shrink away over a second.
- The release gives one move order holding every character with its own point (`MoveOrder.Points`: one speed group, as a right click) and
  facing (`MoveOrder.Facings`): each turns to the front on arrival.
- The formation faces the drag's screen direction turned a quarter counterclockwise (dragged left to right it faces away from the camera),
  taken as the dragged line's normal whose screen image points that way (`FormationDrag.Facing`).

### Layout

`FormationLayout` (world units, ground plane). Each character takes its body's room: its race's `pathfind footprint radius` times its drawn
`Scale` (`FormationInput.RadiusOf`, as `CombatSteering.Radius`). Neighbours stand body to body at least; the spare length goes into equal gaps,
at most 32 (people: spacing 8 to 40). A line too short for everyone takes as many as fit; the rest stand in ranks behind (rank gap at most 8).
The characters nearest the front fill the front rank, each rank keeping their order along the line so paths don't cross.

### Spacing and following

A drag also sets the gap each squad keeps while it follows its leader (`SquadSpacing.Of`: the median gap from each body to its nearest neighbour
in the squad's places, 0 to 32; `SquadShapeCommand.Gap`). Followers of a spaced squad stand in a line abreast behind whoever they follow at that
gap (`FollowSlots`, `Squad.ShapeSlots`), in the engine's formation frame turned with the leader's heading. A squad no drag has spaced follows in
the AI tab's Formation as before. Only the player's squads.

## Advanced squad formations

Adds to each squad box of the overview's Squads tab (`SquadShapeControls`) a `FORMATION: <SHAPE>` button, drawn as the box's DELETE (skin
`Kenshi_Button1Skin`, painted font, its text colours), between the name box and the size count. A click opens the list of shapes over the
portraits (the squad's own in the checked colour); a pick sets it and closes the list, as do a second click and leaving the tab. A tick box
beside it (`Kenshi_TickBoxSkin`) puts the leader alone in front. Both are `SquadShapeCommand`s, applied while paused. A new squad is a Line.
In the Meitou UI's Squads tab (`OverviewSquadsTab`) the list is a row of shape chips between the name and the button; the name and the
drag handle narrow to end left of it, since the last widget drawn under a press takes it.

The squad's shape is used for its drags (with several squads selected, each takes its own and they stand side by side along the drag,
`FormationShapes.ArrangeSquads`) and while it follows (`FollowSlots`, bodies 4 apart, or the drag's gap). A Line squad with no gap and the
leader box clear keeps the AI tab's Formation.

- **Line**: the layout above.
- **Box**: about square; at most the square root of the count in front, ranks behind as far apart as the characters in a rank.
- **Circle**: a ring about the drag's middle, the drag its diameter, everyone facing out; it grows when the bodies need room.
- **Wedge**: the nearest character at the drag's middle, the rest down two arms at 45°, the longer arm ending level with the drag's end.
- **Column**: two files up to 6 characters, three for more, running back from the drag's middle.

With the leader box ticked, whoever is followed walks alone in front and the shape of the others follows one gap behind
(`FollowSlots.Of(..., ahead: true)`).

## Following another squad

With Formation drag on, a player squad's members following a character of another squad (Follow or Bodyguard; when split, the target most of them
follow, breaking ties by the leader's target) march behind that character's squad in the squad's own shape and spacing
(`MovementSystem.OutsideHeadOf`, `FollowSlots.Behind`, `Squad.OutsideSlots`): the front of its shape one gap behind the farthest back of the
followed squad's followers in their places, or behind the followed character alone when no squad follows it in shape. With the leader box ticked
its leader walks alone between them. The original gives a follower of a character outside its squad no place: each keeps its own distance round
the target, so a bodyguard squad crowds round it.

## Saving

The shape, leader box and gap are kept on the squad's platoon ([save](../formats/save.md#player-platoons-meitou-mapping), `FormationSave`).
Followers' stations are not saved: they are laid again each time the formation refreshes.
