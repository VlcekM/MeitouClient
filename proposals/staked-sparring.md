# Proposal: optional Cats wagers for cross-clan sparring

Add an optional Cats wager to the existing consensual sparring match. Both players would confirm the amounts before fighting, and the winner would receive both stakes. Ordinary sparring would remain available without a wager. This is a discussion proposal following `_sashkaa`'s positive reply on Discord; it changes no gameplay.

The first implementation would support Cats only. Item stakes, including rare weapons, would be a later extension after settlement and recovery are proven.

## Existing behavior in the official code

The following claims are **Verified by source inspection** of the official repository at `6e0410d`:

- **Verified:** `SparCommand` sends an invitation, accepts or declines it, or cancels an active match (`Accept == false && Expires == 0`). `Sparring.Handle` uses `CarryOffers.LifeTicks`, whose `LifeSeconds` is 120 game seconds; `CarryOfferBanner` displays both pending offers and active sparring matches (with a Cancel action) to the participating clans (`src/Meitou.Simulation/Combat/Sparring.cs`, `src/Meitou.Simulation/Carrying/CarryOffers.cs`, `src/Meitou.Game/Ui/CarryOfferBanner.cs`).
- **Verified:** Acceptance starts two focused sparring attack orders. Active matches persist across movement or stop orders via `Sparring.ResumeIfIdle` once a fighter's order queue empties. `Sparring.FinishInterrupted` ends a pair only when `Valid` fails (such as knockout, hostility, imprisonment or carrying), and `Sparring.Handle` ends it on explicit cancellation; neither records a winner or draw. Active pairs live in the private `_active` list, and `Sparring` declares no save or reload method (`src/Meitou.Simulation/Combat/Sparring.cs`).
- **Verified:** Cats are held in `PlayerFaction.Money`. The server exposes `--no-sparring` and `--sparring-xp` (`src/Meitou.Simulation/Player/PlayerFaction.cs`, `src/Meitou.Game/Host/ServerConfigFile.cs`).

## Proposed player flow

1. The challenger chooses one fighter and a Cats amount from their clan purse. The recipient chooses an amount from theirs.
2. Both players see the same final terms and confirm. Either may decline before both confirm; no Cats move before that point.
3. The server rechecks control of both fighters, balances, sparring eligibility and confirmations. It reserves both amounts atomically, then starts the existing one-on-one sparring fight.
4. A knockout caused by the opponent awards both amounts to the winner. Unilateral cancellation or disconnect past a grace timeout forfeits both amounts to the opponent. A simultaneous knockout, third-party intervention, mutual cancel or other neutral interruption refunds each clan. Unstaked sparring keeps its current behavior.
5. A saved wager is settled or refunded exactly once after a server restart.

## Scope and safeguards

- Allow wagers only where cross-clan sparring is already valid. Keep them disabled by default behind a server option with a configurable Cats limit.
- Allow at most one pending or active wager per fighter. Prevent unilateral refunds after a wager starts: replacement orders follow persistent sparring and do not cancel the match, unilateral cancellation forfeits the stake (refunds require mutual agreement), and disconnects forfeit after a grace timeout.
- Keep the existing `SparCommand` and unstaked invitations compatible. The server owns the terms, outcome and transfers; clients request and display them only to the participating clans.
- Add item stakes in a separate change after durable Cats escrow and recovery work. That change would define item eligibility and delivery before accepting items.

## Implementation impact

The proposed touchpoints are `Sparring` for match outcome, `CommandTable`/`CommandGuards` for authorized requests, `SeatView` for private terms, `ContextMenuWindow`/`CarryOfferBanner` for the UI, `ServerConfigFile` for opt-in, and clan saving for escrow. The current `Sparring` class has no persisted match state, so settlement and recovery need explicit saved state.
