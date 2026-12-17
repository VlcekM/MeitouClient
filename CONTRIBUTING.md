# Contributing to MeitouClient

Thanks for wanting to help. Meitou started as a hobby project and I'd like
to keep it feeling like one, so there are a few rules on *what* gets
contributed and *how*. Code conventions, testing and commit rules are in
[AGENTS.md](AGENTS.md); current design choices in [DECISIONS.md](DECISIONS.md).

This is to keep the project fun for me, to make sure we reach the finish line and beyond 😉

Code is cheap today; sharing the vision, short/medium/long-term goals, and reviewing is unfortunately a bottleneck nowadays.

## Who decides what

- Final say on what lands in `master` is VlcekM's.
- **Core team:** VlcekM (`_sashkaa`), pupumer (Bazouz660), DemitriX and teppuM.
  The core team owns the core gameplay systems:
  simulation, AI, combat, economy, dialogue and the overall vision.

## What's welcome right now

The project is in a deliberately slower phase. I'm taking on **small
contributions** and not accepting **large features or new systems** for
the foreseeable future.

Always welcome, no need to ask first:

- Bug fixes, parity fixes against the original game, crash reports with repros
- Tests, tooling, docs, translations
- Platform specific bugs or features - stuff like making Vulkan-only features available on the Metal renderer

Ask first (ping/DM `_sashkaa` on Discord), and expect
a "not now" to be possible:

- Anything new in gameplay, simulation or the UI
- Optional extras and mode toggles (postfx, bloom-style effects, UI skins).
  These are welcome if they're self-contained: own files, off by default,
  no changes to core systems.
- A new code hook for mods - if proposing one, please do explain why it shouldn't be done thru harmony patching. Hate to be a killjoy, but each code hook
  adds more API surface and complexity - the enemy of any long-running project.

Not accepted at the moment:

- Large features or systems. I am really sorry, but I don't have the bandwidth to
  review and fit them into the overall design right now 🙁. Keep them on
  your fork and we can revisit later.
- Larger refactors - Meitou is a huge project and Kenshi is one hell of a beast, keeping track of everything is already a daunting task.
- General performance work. Making things run fast is the most fun part of the puzzle for me, and having someone else do the fun parts would kill the motivation for me unfortunately.
  But we do accept contributions for stuff like Linux or macOS/Metal specific performance.

## Before you start

1. Check open issues and PRs so you don't build what someone else is already building.
2. For anything beyond bugfixing, DM VlcekM first. I am sorry, but again, code is cheap, mental bandwidth is in short supply 😓
3. If it's a PR for a code hook, consider how practical it would be to do with a regular harmony patch instead

## Code hooks

A new code hook for mods, or a change to an existing one, should meet all of these:

1. Check first. Make sure nothing in the game already does this. If an existing hook is close, widen it instead of adding a new one.
2. Make it general. Build it so lots of different mods can use it, not just the one you're making right now.
3. Cover every case. If something can happen in five different ways, the hook catches all five, not just the one you noticed.
4. Mods must get along. Several mods can use the same hook at once without breaking each other, and one mod can't quietly undo what another did.
5. One broken mod can't break the game. If a mod crashes inside the hook, that mod gets switched off and the game keeps going.
6. Unmodded play stays exactly the same. If no mod uses the hook, the game plays, saves and runs at the same speed as before.
7. Keep it fast. Measure the speed, don't guess, especially for anything that runs every frame or for every character.
8. Don't break existing mods. Mods built for the old version keep working.
9. Test it for real. Check it in the game before it goes up, not just on paper.

## Sending a pull request

- Bundle bugfixes/related changes into one larger PR, sensibly
- Build, run the full test suite and follow [AGENTS.md](AGENTS.md).
- Explain *why* in the description, not only what.
- If applicable, compare to base game Kenshi behavior so we can compare faithfulness (and bugfixes of original behavior should be kept behind a "fixes" settings page toggle)
- Reviews happen in batches, usually at weekends. A slow reply is not a no.
- Please do include screenshots of your changes - especially if making a UI change

## Credit

Everyone who lands code is in the contributors graphic in the README and
on the credits page. If I merge or adapt work from your fork or branch,
your commits are kept or you're added as co-author. You will always be attributed for your work, I promise 😊

## Licence

MeitouClient is GPL-3.0-or-later with a [licence exception](LICENSE-EXCEPTION.md).
By contributing you agree your work is licensed the same way. No original
game assets, proprietary SDKs or decompiled code may be contributed.
