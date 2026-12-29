# Status effects across mods

How code mods' status effects stay compatible when many mods add them: the engine's contract, the tags and priority mods share, and the
rules a mod (or an agent writing one) follows. Code: `StatusEffect`, `StatusEffects`, `ActiveStatusEffects` (`src/Meitou.Simulation/Bodies`),
`ModContext.AddStatusEffect`. Tests: `StatusEffectTagsTests`. The registration surface itself: [modding](modding.md) "Status effects".

## What the engine already keeps apart

- **One registry.** Every effect has its own id; a second effect with an id already taken (case-insensitive) is refused at registration.
- **No overwrites between mods.** An effect's `Modifiers` and `Terms` sit under its own key (`effect:<id>`), so applying or removing one
  effect never touches another's amounts.
- **Order-independent sums.** The modifier set combines every term the same whichever mod set it first: `Set` (highest priority), then the
  `Scale`s summed, then the `Multiply`s multiplied, then the `Add`s summed, then `Cap` and `Floor` ([modding](modding.md) "Modifiers").
- **Timers and saves.** Durations count in ticks while the character is in the world; effects save with the character's STATS record and
  survive squad moves, recruiting and loads. An effect of a mod that is not running is kept, not shown, and adds nothing.

## Tags

`Tags` (lower-case words, `ImmutableArray<string>`) let one mod find another's effects by kind instead of by a list of ids. The game does
nothing with them. A tag is 1 to 32 lower-case letters, digits, `_`, `.` or `-`, none twice; anything else is refused at registration. Use
a tag below when it fits; a new one is a plain English word.

| Tag | Meaning |
| --- | --- |
| `derived` | Mirrors a value its own mod keeps (dependence, a meter) and puts back on every update. Removing it gives relief only until then. |
| `no-cure` | Cures leave it alone (a story state, a curse that needs its own remedy). |
| `intoxicant` | Drink or drugs. |
| `fatigue` | Tiredness or exhaustion. |
| `rest` | Rested or refreshed. |
| `illness` | Sickness or withdrawal. |
| `poison` | Poison or venom. |

A cure picks what it removes by tone and tags, for example every `Bad` effect without `no-cure`:

```csharp
var cured = StatusEffects.All.Where(e => e.Tone == StatusEffectTone.Bad && !e.Tags.Contains("no-cure"));
```

## Priority

The HUD's State line names one effect and counts the rest ("Drunk +2"); its tooltip lists them all. `Priority` (default 0) picks that one:
the highest first, then registration order. Leave it at 0 for an ordinary effect; raise it only for a state the player must notice (a
collapse warning, withdrawal), so a mod loaded early does not hide it.

## Rules for mods

1. **Ids are `<mod id>.<effect>`** (`bathhouse.soothed`). Names are short plain words, no numbers.
2. **Terms only.** Put amounts in `Terms` with an explicit operation. A flat bonus or penalty is a `ModifierOp.Add` term, applied after
   every `Multiply`, so no mod's multiplier scales another mod's flat amount. `Modifiers` add to the stored value before the set runs, so
   other mods' multipliers scale them.
3. **Penalties that combine.** A penalty that should add up with others is `Scale` (summed: two -20% make -40%); one that compounds is
   `Multiply` (two x0.8 make x0.64). Add a `Floor` where a stat must not drop below a level.
4. **Timed or derived.** A timed effect (a drink, a bath) starts and ends on its own timer. A derived effect mirrors the mod's own value: tag
   it `derived` and apply it again on every update with a duration a little longer than the update interval, so it lapses when the mod is
   switched off. A lasting cure changes the owner's value (a rest that raises a meter), not only its effect.
5. **Tiers and opposites.** One effect per tier family with stacks = tier (`Remove`, then `Apply(…, stacks: tier)`). Opposite states
   (rested, exhausted) are two effects the mod keeps from being on together.
6. **Reacting to another mod.** Read its effect by id with `StatusEffects.Find(id)?.On(world, character)`, or by tag over
   `StatusEffects.All`. Skip missing definitions. No assembly reference to the other mod is needed.
   An [effect observer](modding.md#status-effect-observers) distinguishes expiry from explicit removal, including a tier change.
   A repeated application can be a refresh. Count doses in the item handler.
7. **Removing.** `Remove` only effects the mod owns or a cure the player turned on picks by tags; `StatusEffects.Forget` only the mod's own
   ids or orphans.
8. **The mod's own clock.** A meter or dependence counts world ticks, skips characters not in the world (as effect timers do), runs in sorted
   lasting-id order, saves through `IModSaveData` keyed by `LastingId`, and enters the state hash.

## Checklist for an agent adding an effect

- Id prefixed with the mod id; name 32 characters at most; `Tone` set.
- Amounts in `Terms`: flat amounts `Add`, combining penalties `Scale` or `Multiply` chosen on purpose.
- `Tags` from the table where they fit; `derived` when the mod re-applies it from its own value.
- `Priority` 0 unless the player must see it first.
- Stacking: `Refresh` for a repeatable dose, `Extend` to add time, `Stack` for tiers.
- Effects of other mods are found by id or tag, never by a reference to their assembly.
