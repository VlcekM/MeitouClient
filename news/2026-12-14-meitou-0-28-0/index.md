---
title: Meitou 0.28.0
date: 2026-12-14
author: VlcekM
image: banner.jpg
---

Hey hey everyone,

0.28.0 is a massive one. This release brings two of the biggest milestones Meitou has hit yet: **experimental multiplayer** and the **native GPU Meitou UI overhaul** 😎

# Experimental Multiplayer (Co-op, clans and dedicated Servers)

Yes, it is finally here for you to try. Multiplayer is still **experimental** and in active development (expect rough edges and bugs), so please keep sending feedback reports when something breaks.
But it's very playable, and very smooth.

You can host or join directly from the title screen without restarting the game, over **Steam P2P** (with Steam lobbies, Rich Presence, friends' invites and `meitou://join` links) or direct UDP/TCP. Joining automatically checks mod parity and syncs workshop mods for you.

Two modes are available:

- **Co-op**: play together in one shared player faction.
- **Clans**: each player or group runs their own faction in the same world, with invites, squad control delegation, alliances, war/peace treaties, optional Mutual War, and PvP zones (Bast by default).

Clans servers also pack a full set of multiplayer systems:

- **Trade, shops and real estate**: player-to-player barter, configurable player shop counters with catalog buy orders, a Market tab, house sales, and house renting
- **Chat, map and clock**: Global, local (with speech bubbles) and faction chat channels, `@name` pings, shared map pins, a players window (`O`), speed voting (slowest voter wins, with 1x auto-releasing out of combat), and `/unstuck`.
- **Dedicated servers**: run headless with `--server`, `meitou.server.json`, or our new Ubuntu Docker image (`meitou-server` on GHCR). Includes Source RCON, and admin dashboard with a live player map and character history, F10 admin tools, moderation (kick/ban/mute/allowlist), and configurable server rules for daily shop restocks, boss/vendor/nest/loot/unique respawns, offline protection, and lost blueprint recovery.

# Native Meitou UI overhaul and HUD edit Mode

The Meitou UI has gotten a complete redesign and overhaul 😎 - it looks like vanilla Kenshi, but is prettier, more performant, dark mode by default, and juicier to use

- **HUD Editor**: we have a HUD editor in interface settings - it's very customizable. You can snap, scale and toggle HUD widgets
- **Quality of life**: drag to reorder jobs with stuck job tooltips, idle portrait highlights, and a merged load/save/import screen with screenshots and folders

# Custom starts, build gizmo and level editor

- **Custom Starts**: you can build your own starting squad - and save it to use later
- **Build mode & 3D gizmo**: completely overhauled build mode in Meitou UI with a 3D rotate/move gizmo, grid snap, Ctrl-Z and Ctrl-Y, and moving placed furniture
- **Level Editor**: making a return from Shift-F12 menu in vanilla Kenshi, you can now move existing buildings with it for aesthetics

# Gameplay parity, graphics and modding

- **Parity & fixes**: hundreds of fixes across combat, stealth KO, slavery, raids, navmesh, saves, and translations
- **New options**: adding a shift/alt/ctrl in front of a key for keybinds, `Healing rate` and `Highlight range` sliders, main menu scene based on last save, new fixes switches, debug spawn window, and `Big head mode`.
- **Graphics & performance**: sharper terrain normals, faster lamp culling and character posing, cheaper modded ticks, and a `Near tree fade` slider.
- **Modding (API v9)**: multiplayer mod commands and snapshots, `PostTexture` shaders, town building damage hooks, mod window tabs/slots, and tick-stepped KenshiLua.

Welcome to **teppuM** joining the core team, and huge thanks to everyone who contributed to 0.28: **Bazouz660**, **Damage**, **PZA**, **deseven**, **Matt Warren**, **David Orlando**, **alexnidhogg**, **depressoexpressomusic-star**, **TheIvoryDisaster**, **aaallleeeccc**, and everyone sending feedback!

And as usual folks, a whole lot more!

The full list is in the [release notes](https://github.com/VlcekM/MeitouClient/releases/tag/v0.28.0).
