# Restore lab defenders when loot returns

Proposal for [#4793](https://github.com/VlcekM/MeitouClient/issues/4793). Should dedicated servers be able to tie a lab's container refill to the return of its defenders?

**Observed** in #4793 and reported at the Ancient Labs east of Shark, players can clear a lab once and camp there for repeated uncontested loot.
**Verified** in [town recovery](../docs/simulation.md#town-recovery) and [loot respawn](../docs/simulation.md#loot-respawn-meitou-only), container refills work after a wipe and town recovery skips animal defenders.

## Proposed server rule

Add an opt-in `guardLabLoot` (`--guard-lab-loot`), off by default. Use the existing `lootRespawn` timer. With loot respawn disabled, do nothing.

- Start with Ancient Labs, Swamped Lab and Infested Lab. Use town and squad records so translated names work.
- When a refill is due, wait until all players leave the site. Camping delays both rewards and defenders. Keep the refill due across unloads and restarts.
- Before exposing fresh loot, restore missing non-unique spiders from the original resident plan, even after a full wipe. Count living spiders, including unconscious ones. Never add a second squad for another container.
- If defenders cannot be restored, defer the refill. Respect ownership changes, destroyed buildings and world-state overrides. Leave unrelated animals, bosses, shops and other sites alone.

## Review scenario

Clear the lab east of Shark and wait inside past the refill time. Containers should stay depleted. Leave and return to find one defending roster and fresh loot.
Repeat with one surviving spider and a server restart while the refill is pending. The survivor should remain and the roster should fill only once.
