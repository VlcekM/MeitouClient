# Proposal: optional wagers for cross-clan sparring

The existing consensual sparring match could optionally let each player stake Cats, one inventory item, or both. The winner would receive both stakes. This would make rare weapons worth challenging for without making their holders permanently hostile. Ordinary sparring would keep working without a wager.

This is a discussion proposal following `_sashkaa`'s positive reply on Discord. It changes no gameplay yet.

## Existing behavior in the official code

- `SparCommand` in `src/Meitou.Simulation/Combat/Sparring.cs` invites one fighter and accepts or declines an invitation. `CarryOffers` gives the invitation 120 game seconds, and both HUDs show it through `CarryOfferBanner`.
- Acceptance starts two focused melee attack orders. `Sparring.FinishInterrupted` ends the pair on knockout or any interruption; it does not record a winner or distinguish a draw. The attack orders are runtime-only and are not saved.
- Cats belong to the player's clan purse (`PlayerFaction.Money`). The server already controls sparring with `--no-sparring` and `--sparring-xp`.

## Proposed player flow

1. The challenger selects one fighter, an optional Cats amount from their clan purse, and/or one unequipped, transferable item from that fighter's inventory.
2. The recipient selects their own optional stake. Both players then see both stakes and confirm the same final terms. Either may decline before both confirm; no assets move before that point.
3. The server checks ownership, balances, eligibility, inventory space and both confirmations again. It reserves both stakes atomically, then starts the existing one-on-one sparring fight.
4. A knockout caused by the opponent awards both stakes to the winner. A simultaneous knockout, third-party intervention, or other interruption voids the wager and returns each stake to its original owner. Ordinary sparring's existing interruption behavior stays as it is.
5. If the server stops after the stakes are reserved, the saved wager is settled or refunded exactly once on reload. A full recipient inventory leaves the award claimable in saved escrow rather than on the ground.

## Scope and safeguards

- Offer this only where cross-clan sparring is already valid. Keep it off by default behind a server option with configurable Cats and item limits.
- Allow at most one active or pending wager per fighter. Reject nested containers, non-transferable items and items reserved by another transaction.
- Treat disconnects and replacement orders as interruptions that refund both stakes, rather than automatic forfeits. The server decides outcomes and asset transfers; the clients only request and display them.
- Keep the existing `SparCommand` and unstaked invitation compatible. A staked offer needs its own terms and confirmation state, replicated only to the two participating clans.

## Implementation impact for discussion

The likely touchpoints are `Sparring` for match state and outcome, `CommandTable`/`CommandGuards` for seat-authorized commands, `SeatView` for private terms, `ContextMenuWindow`/`CarryOfferBanner` for the UI, `ServerConfigFile` for opt-in, and clan saving for escrow. The current runtime-only sparring pair cannot safely hold wagered assets across a save or restart.

Would a Cats-only first step make review easier, with item stakes following after the settlement and recovery path is proven?
