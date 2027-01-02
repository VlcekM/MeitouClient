# Launch options and environment variables

Every command-line option and environment variable read by the project's executables. The parsing files named in each section are the source of truth.

### How Meitou finds settings and your Kenshi install

- User settings are saved in `meitou.user.json` in Meitou's data folder (`MEITOU_DATA_DIR`, default `%LocalAppData%\Meitou`,
  `~/.local/share/Meitou`, or `~/Library/Application Support/Meitou`; an existing file in the working directory or next to the executable is
  migrated there on first run). A dedicated server's options can also be kept in `meitou.server.json`
  ([server config](dedicated-server.md#server-config)).
- Meitou looks for your Kenshi installation in this order:
  1. The `KENSHI_PATH` environment variable.
  2. `meitou.local.json` in the current working directory, the executable's directory, or any parent directory.
  3. On Linux and macOS, `XDG_CONFIG_HOME/meitou/config.json` (`kenshiPath`).
  4. Automatic Steam/platform detection.
  If none of these work, the game prompts you and saves your choice to `meitou.local.json` (`src/Meitou.Core/Content/GameInstall.cs`, `GameInstallSources.cs`).
- Passing a flag that belongs to a different executable exits with code `2`.

## Game (`meitou`, `MeitouClient.exe`)

Parsed in `src/Meitou.Game/Host/GameOptions.cs` and `Program.cs`. Any flags not handled here fall through to [Shared world options](#shared-world-options). Run with `-h` or `--help` for usage.

### Start and session

| Option | Value | Default | What it does |
|---|---|---|---|
| `--new-game [start]` | start name | `Wanderer` | Jumps straight into a new game with your squad at its starting town. |
| `--replay <file.mrep>` | file path | | Opens a saved `.mrep` replay directly in the standalone replay viewer ([replay](replay.md)). |
| `--world-setting <key>=<value>` | `key=number\|bool` | defaults | With `--new-game`: sets a per-world advanced difficulty option by its key (`ht`, `cod`, `gdm`, `ps`, `rs`, `bs`, `nnm`, `bl`, `ep`); repeatable. |
| `--list-starts` | | | Lists all available game starts and exits. |
| `--mods-cfg <file>` | file path | `data/mods.cfg` | Loads enabled mods, load order, language, and code mods from a custom file instead of `data/mods.cfg` (relative paths resolve from the working directory; exits with code `2` if missing). Overrides `MEITOU_MODS_CFG`. Read-only: the launcher still writes `data/mods.cfg`. A client that must change its mods to join a server starts itself again with `--mods-cfg <data folder>/mp-session/mods.cfg` ([replication](replication.md#mod-parity)). |
| `--share-mods <names>` | comma-separated mod names | none | With `--server`, allow [direct downloads](dedicated-server.md#server-config) of named data mods after Workshop. Use exact names without `.mod`. |
| `--plugins-dir <dir\|off>` | directory path or `off` | `<data>/plugins` | With `--server`: folder of standalone [server-only code plugins](modding.md#server-only-plugins) (exits with code `2` if an explicit directory is missing; `off` disables scanning the default `<data>/plugins` folder). |
| `--server` | | off | The world scales as a dedicated server's for many players ([server scaling](simulation.md#server-scaling)), and the loading pause is off; a single player's game never sets it. Enables [server PGO](#server-pgo). |
| `--listen <port>` | port | off | With `--server --no-gpu`: accepts replica clients on this port, over UDP unless `--transport tcp` ([replication](replication.md#transport-and-fan-out), [UDP transport](replication.md#udp-transport); a UDP server needs its UDP port reachable, a TCP one its TCP port): each whose mods are the server's ([mod parity](replication.md#mod-parity)) is seated, sends commands and its view, and gets the world's state in frames; a client with other mods is refused with the server's manifest. The game logs the hub's figures every 10 s. |
| `--listen-bind <address>` | IP address | every address | With `--listen` over UDP (an IPv4 address) or TCP (either), not `--transport steam`: the address the listener binds to; `0.0.0.0` or `::` is every address. `127.0.0.1` keeps the server to this machine, so a local test opens nothing to the network and Windows Firewall does not ask to allow it ([UDP transport](replication.md#udp-transport)). |
| `--stop-with-host` | | off | With `--listen` and `MEITOU_HOST_TOKEN`: the server ends when its host's connection has been gone 8 s, or when no host came within 3 minutes (the title's Host page starts its servers so; [host and join](replication.md#host-and-join)). |
| `--max-players <n>` | 0-500 dedicated UDP/TCP, 0-200 hosted or Steam | `0` (no limit) | With `--listen`, caps seated players including the host. Higher values clamp to the maximum. At capacity, newcomers [queue](replication.md#transport-and-fan-out) or are refused. Reconnects keep their seat. |
| `--join-rate <n>` | 0-50 | `6` (dedicated), `0` (host) | With `--listen`: max players admitted from the login queue per second (slowed to at most 2/s while the server is overloaded; `0` disables pacing). Host and admin connections bypass the queue. |
| `--max-queue <n>` | 0-500 | `500` (dedicated), `0` (host) | With `--listen`: max proven clients allowed to wait in the login queue when full or pacing (`0` rejects immediately once `--max-players` is reached). |
| `--public` | | off | With `--listen` over UDP (not `tcp` or `steam`): the server asks Meitou's service to put it on the public server list, under the address its request came from, and stays listed while it runs ([server list](replication.md#server-list)). Its IP address becomes public. The Host window's *List publicly* switch passes it. |
| `--server-name <text>` | text, up to 48 characters | `Meitou server` | With `--listen`: the name the server gives to anyone who asks on its UDP port, shown in the server browser; control and invisible characters are dropped. The Host window's *Server name* box passes it (empty: the player's name and "'s game"). |
| `--public-host <name>` | DNS name without port | public IPv4 | With `--public`, advertise a hostname resolving to the announcing IPv4 ([server list](replication.md#server-list)). |
| `--public-port <port>` | 1-65535 | the `--listen` port | With `--public`: the UDP port players reach the server on from the internet, when it differs (a container's published port, a router's forwarded one). |
| `--admin-pause-key <on\|off>` | `on`, `off` | `off` on dedicated servers | With `--listen`: allow admins to toggle pause with Space or its replacement binding. HUD buttons still work. |
| `--pause-when-empty` | | off | With `--listen`: the clock stops while no player is connected (every remote seat away) and runs again when one joins, in either mode ([clock](replication.md#replica-session)). |
| `--slowshift <on\|off\|always>` | `on`, `off`, `always` | `on` | Dedicated server with `--listen`. Switch between 30, 15 and 10 Hz [under load](dedicated-server.md#server-config) (`on`), keep 30 ticks per game second (`off`) or keep 15 (`always`). |
| `--release-normal-speed <on\|off>` | `on`, `off` | `off` | With `--listen`: withdraws a seat's non-forced 1x speed vote after 30 unpaused seconds by default while its faction is not in combat ([clock](replication.md#replica-session)). |
| `--release-normal-seconds <s>` | `1`-`3600` | `30` | With `--listen` and `--release-normal-speed on`: unpaused seconds out of combat before a seat's non-forced 1x speed vote is withdrawn ([clock](replication.md#replica-session)). |
| `--combat-data` | | off | Dedicated server with `--listen`: record anonymous fights, knockouts, deaths and goods taken between players ([combat data](dedicated-server.md#combat-data)). |
| `--admin-port <port>` | 1-65535 | off | Dedicated [web administration](dedicated-server.md#web-administration) with `MEITOU_ADMIN_PASSWORD` (or `adminPassword` in `meitou.server.json`). |
| `--admin-bind <address>` | IP address | `127.0.0.1` | HTTP bind address for `--admin-port`. |
| `--rcon-port <port>` | 1-65535 | off | With `--listen` and `MEITOU_RCON_PASSWORD` (or `rconPassword` in `meitou.server.json`): opens a Source RCON TCP listener on this port ([RCON](dedicated-server.md#rcon)). |
| `--rcon-bind <address>` | IP address | `127.0.0.1` | With `--rcon-port`: the IP address the Source RCON listener binds to ([RCON](dedicated-server.md#rcon)). |
| `--freeze-offline` | | off | Suspend offline factions' characters and bases, including in loaded zones. See [server rules](replication.md#server-rules). |
| `--local-raid-spawns [on\|off]` | `on`, `off` | on in clans, off in co-op | [Spawn hostile raids outside player outposts after the countdown](replication.md#server-rules). |
| `--clan-progression <on/off>` | switch value | `off` | [Clans progression](dedicated-server.md#clans-progression) master switch. |
| `--admin-hub-tier <on/off>` | switch value | `off` | Allow admins to change the active Hub restoration tier from F10. |
| `--hub-restoration <on/off>` | switch value | `on` | Allow Hub projects when progression is enabled. |
| `--chat-titles <on/off>` | switch value | `on` | Allow faction badge rentals when progression is enabled. |
| `--hub-costs <json>` | object | [tier bills](dedicated-server.md#clans-progression) | Replace selected bills. The flag replaces the file's entire `hubCosts` object. |
| `--raid-scaling <mode>` | `outposts`, `tier`, `off` | `outposts` | Clans only. [Scale raid size by the clan's outpost count or the target's tier](replication.md#server-rules). |
| `--adaptive-patrol-spawns` | `on`, `off` | on | Allow closer [wild patrol spawns](dedicated-server.md#server-config) away from cameras on crowded servers. |
| `--local-patrols` | `on`, `off` | on | [Wild patrols](dedicated-server.md#server-config) favour destinations within two sectors of their spawn. |
| `--raid-budget` | `<n>` | 20 | Server-wide limit on marching and assaulting player raids. Zero holds new starts. |
| `--no-offline-raids` | `[on\|off]` | on | Block hostile campaigns against offline factions and recall active raids. |
| `--no-offline-break-ins [on\|off]` | `on`, `off` | on | Stop NPCs from bashing doors, gates or walls, or picking/cutting locks, to enter an offline faction's base ([server rules](replication.md#server-rules)). |
| `--no-offline-war` | | off | With `--server`: block war declarations and unprovoked attacks against offline human factions ([war and peace](simulation.md#war-and-peace)). |
| `--offline-cages-open` | | off | With `--server`: an offline clan's locked cages, poles and peelers do not hold other clans' player characters ([offline cages](simulation.md#server-scaling)). |
| `--no-camera-leash` | | off in Clans, on in Co-op | Let clients' cameras leave their own faction; in Clans only admins' may by default ([server rules](replication.md#server-rules)). |
| `--force-camera-leash` | | on in Clans, off in Co-op | Keep clients' cameras but admins' near their own faction regardless of local settings; turns a `--no-camera-leash` before it off. |
| `--free-building-moves` | | off | With `--server`: each client's build gizmo follows its own *Limit building move distance* setting; without it a dedicated server holds every client's gizmo moves to half the building's size ([server rules](replication.md#server-rules)). |
| `--local-hidden-slots` | | off | Only the wearer's faction sees gear as hidden. With both switches off, other factions see the full outfit when hostile or when the wearer is inside a PvP zone. |
| `--shared-hidden-slots` | | off | Honour hidden slots for everyone, even in PvP. The last visibility switch wins. |
| `--dye-all-gear <mode>` | `off`, `per-item`, `on` | `per-item` in Clans, `off` in Co-op | With `--server`: overrides clients' *Dye all colourable player gear* setting (`WorldRules.DyeAllGear`, protocol 80): `off` honours `dont colorise`, `per-item` allows dyeing extra colourable player gear when enabled per item, `on` dyes it by default. |
| `--no-player-shops` | | off | Disable multiplayer counter purchases and orders. Faction barter remains available. |
| `--hide-speed-voters` | | off | Clans only, with `--listen`. Only admins see who votes for which speed; everyone else sees how many do and which vote is their own ([clock](replication.md#replica-session)). |
| `--no-feedback-saves` | | off | With `--listen`: refuse players' [feedback saves](feedback.md), so a feedback report sent from this server never carries its save. |
| `--player-quicksaves` | | off | With `--listen`: any seated player may quicksave and quickload the server with the `/quicksave` and `/quickload` chat commands (in Clans: admins only), in the players' own save slot, each at most once a minute ([Chat](replication.md#chat)). |
| `--player-chat-channels` | | off | With `--listen`: let non-admins create and manage custom chat channels ([Chat](replication.md#chat)). |
| `--global-chat-opt-out` | | off | With `--listen`: let players opt out of Global chat; announcements still arrive ([Chat](replication.md#chat)). |
| `--mutual-war` | | off | With `--listen`: each world starts with [mutual war](simulation.md#mutual-war) on (a war needs both factions to declare it; factions not at war cannot attack or rob each other); the host menu can turn it off. |
| `--max-coalition-factions <n>` | 0-64 | `0` (unlimited) | With `--server`: maximum human factions allowed in one [coalition](simulation.md#coalitions-and-n-to-n-wars) (`0`: no cap). |
| `--boss-loot-claim-seconds <s>` | 0-600 | `120` | With `--server`: exclusive loot/carry claim window on a downed unique boss for the solo faction or coalition that dealt strictly more than 50% of its damage received (`0`: disabled; [boss loot claim](simulation.md#boss-loot-claim)). |
| `--logout-near-enemies <s>` | 0-3600 | `0` (no limit) | With `--server`: how many game seconds an enemy that only stands near keeps a character in the world after its player left ([logging off](simulation.md#logging-off)). |
| `--max-ko-minutes <minutes>` | 0-1440 | `15` in Clans, `0` in Co-op | With `--server`: caps knock-out timers at this many minutes at 1x speed for all characters (`0`: uncapped). Recovery coma and blood-loss KO keep their normal healing rules. |
| `--allow-non-latin-names` | | off | Allow any script in new faction and building names. By default servers accept Latin letters, digits, spaces and punctuation. Existing names stay. Faction names need at least three characters including a letter or digit either way. |
| `--no-sparring` | | off | In Clans, disable sparring. Otherwise select one fighter and right-click another clan’s fighter to invite them to fight until KO. |
| `--sparring-xp <x>` | 0-10 | `0.5` | In Clans, multiplier on combat XP gained while sparring (0: none, 1: normal). |
| `--war-open-reinforcements` | | off | With `--server`: allows factions joining an active [N-to-N war](simulation.md#coalitions-and-n-to-n-wars) mid-war with only the joined side's war leader approving instead of both war leaders. |
| `--pvp-zone` | `<names>` | `Bast` (Clans only) | With `--listen` in Clans: the biome groups (comma-separated names or string ids) of the [PvP zone](simulation.md#pvp-zone), where human factions attack and rob each other without a war and start none; `off`: no zone. Inactive in Co-op. |
| `--learn-in-place` | | off | Blueprints and map items are read where they lie, for the reader's faction, and never move ([Learn in place](game/loot-recovery.md#learn-in-place)). |
| `--daily-restock` | | off | With `--server`: NPC traders restock goods and livestock at midnight each game day. The goods window shows the time left ([daily restock](simulation.md#daily-restock-meitou-only)). |
| `--daily-npc-wages` | | off | With `--server`: top up ordinary NPC squads to their starting wages on their first shopping attempt each game day ([NPC shopping](simulation.md#npc-shopping)). |
| `--npc-shopping-allowance <cats>` | 0 or more | `2000` in Clans, `0` in Co-op | With `--server`: fallback daily cash top-up for unwaged NPC shopping squads ([NPC shopping](simulation.md#npc-shopping)). |
| `--npc-consume-purchases` | | off | With `--server`: NPC buyers consume purchases immediately, even from player shops ([NPC shopping](simulation.md#npc-shopping)). |
| `--npc-price-ceiling <percent>` | 0-10000 | `0` (off; proposed `150`) | With `--server`: reject NPC purchases at player counters priced above this percentage of normal item price ([NPC shopping](simulation.md#npc-shopping)). |
| `--market-order-expiry <days>` | 0-3650 | `0` (off; proposed `7`) | With `--server`: expire inactive player shop buy orders after that many real days, preserving goods and funds ([player market cleanup](simulation.md#player-market-cleanup)). |
| `--hide-unfunded-buy-orders` | | off | With `--server`: hide unfunded player shop buy orders and cap advertised quantities to affordable units ([player market cleanup](simulation.md#player-market-cleanup)). |
| `--suspend-abandoned-shops` | | off | With `--server`: suspend player shops of inactive or dissolved factions using `--abandoned-house-reclaim` days, resuming on return ([player market cleanup](simulation.md#player-market-cleanup)). |
| `--town-house-buyback <percent>` | 0-100 | `75` in Clans, `0` in Co-op | With `--server`, share of the current city price paid for [house returns](simulation.md#property-upkeep). |
| `--outpost-upkeep <t0,t1,t2,t3>` | Four non-negative integers or `0` to disable | `500,1000,2000,4000` in Clans, otherwise `0` | With `--server`, [daily tier prices](simulation.md#property-upkeep). Clans adds expansion and founding fees. Zero disables all three. |
| `--town-property-upkeep <percent>` | 0-100 | `2` in Clans, `0` in Co-op | With `--server`: daily percentage upkeep per in-game day on player-owned NPC-town real estate from reference value ([property upkeep](simulation.md#property-upkeep)). |
| `--offline-upkeep` | | off | With `--server`: charge NPC-town property and outpost upkeep at midnight even when the faction has no online member ([property upkeep](simulation.md#property-upkeep)). |
| `--no-offline-rent` | | off | With `--server`: skip recurring house lease and inn rental charges when the tenant has no online member ([renting](simulation.md#renting)). |
| `--rent-grace-hours <hours>` | 0-2400 | `24` (0 immediate) | With `--server`: game hours an overdue house lease or inn rental rent is retried before ending ([renting](simulation.md#renting)). |
| `--real-day-billing` | | off | With `--server`: bill NPC-town property upkeep, outpost upkeep, house leases and inn rentals per real UTC day (24 real hours) instead of per in-game day ([property upkeep](simulation.md#property-upkeep), [renting](simulation.md#renting)). |
| `--per-player-vendor-cats` | | off | With `--server`: each player faction trades with its own share of a trader's purse; without it all share one, as in the game ([per-player vendor cats](simulation.md#per-player-vendor-cats-meitou-only)). |
| `--vendor-stock-mult <x>` | 0.1-10 | `1` | With `--server`: multiplier on the item count rolled when stocking or restocking NPC vendor shops. Above 1 a shop gets its normal stock first, then the added goods in the room its containers have left. |
| `--vendor-leash <metres>` | 0-500 | `30` in Clans, `0` in Co-op | With `--server`, [shop squads](simulation.md#shop-pursuit-meitou-only) limit combat and aid to the shop and a radius around it. Guards use the full radius, vendors 1/3 and other staff 2/3. Zero disables it. |
| `--vendor-respawn [hours]` | 0-2400 | `0` (off; bare flag / `true`: `12`) | With `--server`: a town shop (a slave shop too) whose vendor is dead, caged or carried off for that many game hours gets a new one, and the old one trades no more ([vendor respawn](simulation.md#vendor-respawn-meitou-only)). |
| `--boss-attack-slots <n>` | 0-5 | `1` in Clans, `0` in Co-op | With `--server`, maximum simultaneous melee attackers per NPC boss (`0`: use normal game and race attack slots). A swinging or staggered boss still has one slot. |
| `--boss-respawn <hours>` | 0-2400 | `0` (never) | With `--server`: a unique character dead, imprisoned or unconscious for that many game hours is made again in its town squad, and its old body is a unique no more ([boss respawn](simulation.md#boss-respawn-meitou-only)). |
| `--boss-leash <metres>` | 0-500 | `500` in Clans, `0` in Co-op | With `--server`, [bosses and guards](simulation.md#boss-pursuit-meitou-only) chase within this radius of home. 0 disables the limit. |
| `--boss-guards <factor>` | 1-10 | `1` | With `--server`: the guard squads of a living unique character at home are brought to this many times their template's most members ([boss guards](simulation.md#boss-guards-meitou-only)). |
| `--boss-guard-respawn <hours>` | 0-2400 | `0` (never) | With `--server` and `--boss-guards` above 1: boss guards under that size for that many game hours are made again up to it. |
| `--nest-respawn <hours>` | 0-2400 | `0` (never) | With `--server`: a nest wiped out for that many game hours stands again as a new nest ([nest respawn](simulation.md#nest-respawn-meitou-only)). |
| `--relocate-nests` | | off | With `--server --nest-respawn <hours>`, move freely placed nests to a new spot in their zone when they respawn ([rules](simulation.md#nest-respawn-meitou-only)). |
| `--loot-respawn <hours>` | 0-2400 | `0` (never) | With `--server`: a nest's or camp's laid items that are gone are laid again that many game hours after one was first missed, and a town building's containers are filled again (what lies in them cleared) that many game hours after a player first opened one ([loot respawn](simulation.md#loot-respawn-meitou-only)). |
| `--guard-lab-loot` | | off | With `--server --loot-respawn <hours>`: wait for all players to leave Ancient Labs, Swamped Lab and Infested Lab and restore missing non-unique spider defenders before refilling lab containers ([loot respawn](simulation.md#loot-respawn-meitou-only)). |
| `--unique-respawn <hours>` | 0-2400 | `0` (never) | With `--server`: a town's artifacts and its homes' special items that are gone from its containers are put back that many game hours after one was first missed ([unique respawn](simulation.md#unique-respawn-meitou-only)). |
| `--bar-recruit-respawn <hours>` | 0-2400 | `24` in Clans, `0` in Co-op | With `--server`: depleted non-unique bar recruit squads in living non-player towns are replenished that many game hours after first found short ([bar recruit respawn](simulation.md#bar-recruit-respawn-meitou-only)). |
| `--bar-recruit-despawn <hours>` | 0-2400 | `48` in Clans, `0` in Co-op | With `--server`: unhired non-unique bar recruits in living non-player towns despawn after that many game hours to free their slot for replenishment ([bar recruit respawn](simulation.md#bar-recruit-respawn-meitou-only)). |
| `--npc-redress <hours>` | 0-2400 | `24` in Clans, `0` in Co-op | With `--server`: an NPC whose worn clothes, armour or weapons a player took gets new ones in the emptied slots that many game hours after a player last took from it or gave to it, unless it is away from its squad ([NPC redress](simulation.md#npc-redress-meitou-only)). |
| `--boss-regear <hours>` | 0-2400 | `72` in Clans, `0` in Co-op | With `--server`: a looted or partially looted unique boss re-gears emptied slots that many game hours after a player last took from it or gave to it unless kidnapped or away from its squad ([NPC redress](simulation.md#npc-redress-meitou-only)). |
| `--town-guard-respawn <hours>` | 0-2400 | `72` in Clans, `0` in Co-op | With `--server`: replace missing town guards ([town recovery](simulation.md#town-recovery)). |
| `--police-respawn <hours>` | 0-2400 | `48` in Clans, `0` in Co-op | With `--server`: replace police chiefs and bounty collectors ([town recovery](simulation.md#town-recovery)). |
| `--civilian-respawn <hours>` | 0-2400 | `8` in Clans, `0` in Co-op | With `--server`: restore one missing civilian per eligible town each interval ([town recovery](simulation.md#town-recovery)). |
| `--npc-prosthetics <hours>` | 0-2400 | `72` in Clans, `0` in Co-op | With `--server`: fit prosthetics to NPCs with missing limbs ([town recovery](simulation.md#town-recovery)). |
| `--npc-return-home <hours>` | 0-2400 | `24` in Clans, `0` in Co-op | With `--server`: return stranded town residents after inactivity ([town recovery](simulation.md#town-recovery)). |
| `--prisoner-decay <hours>` | 0-2400 | `12` in Clans, `0` in Co-op | With `--server`: remove dead NPC prisoners from cages ([town recovery](simulation.md#town-recovery)). |
| `--free-orphaned-slaves <on/off>` | on, off | `on` in Clans, `off` in Co-op | With `--server`: free NPC slaves when their entire captor squad dies ([town recovery](simulation.md#town-recovery)). |
| `--npc-gate-repair <hours>` | 0-2400 | `24` in Clans, `0` in Co-op | With `--server`: automatically repair broken or damaged NPC town gates after that many game hours ([infrastructure maintenance](simulation.md#infrastructure-maintenance)). |
| `--npc-door-repair <on\|off>` | `on`, `off` | `on` in Clans, `off` in Co-op | With `--server`: repair destroyed or damaged non-gate NPC doors overnight at 03:00 game time ([infrastructure maintenance](simulation.md#infrastructure-maintenance)). |
| `--npc-building-repair <hours>` | 0-2400 | `24` in Clans, `0` in Co-op | With `--server`: gradually repair damaged NPC buildings while out of combat, in game hours from empty to full ([infrastructure maintenance](simulation.md#infrastructure-maintenance)). |
| `--npc-turret-repair <hours>` | 0-2400 | `48` in Clans, `0` in Co-op | With `--server`: repair broken NPC turret sites after that many game hours ([infrastructure maintenance](simulation.md#infrastructure-maintenance)). |
| `--abandoned-house-reclaim <days>` | 0-3650 | `14` in Clans, `0` in Co-op | With `--server`: reclaim player-owned city houses after that many real days of clan inactivity ([infrastructure maintenance](simulation.md#infrastructure-maintenance)). |
| `--abandoned-building-dismantle <days>` | 0-3650 | `7` in Clans, `0` in Co-op | With `--server`: dismantle player-built buildings of solo, unallied factions after that many real days of inactivity, placing refunded ingredients in the faction's claimable stash ([infrastructure maintenance](simulation.md#infrastructure-maintenance)). |
| `--remove-empty-outposts <on\|off>` | `on`, `off` | `on` in Clans, `off` in Co-op | With `--server`: remove player outposts once no meaningful structures remain ([infrastructure maintenance](simulation.md#infrastructure-maintenance)). |
| `--blueprint-recovery <days>` | 0, 1-60 | `0` (never) | With `--server`: an ordinary blueprint from a one-time loot site comes back once in its container that many game days after its last copy anywhere was destroyed ([recovery](game/loot-recovery.md#recovery)). |
| `--no-meitou-chat-highlight` | | off | With `--listen`: disables highlighting the chat names of players carrying a Meitou-grade weapon in yellow with an explanatory tooltip ([chat](replication.md#chat)); on by default. |
| `--no-takeovers` | | off | With `--server`: no town changes to one of its override versions, whatever the world states say ([no takeovers](simulation.md#no-takeovers-meitou-only)). |
| `--npc-relations-change` | | off (Clans) | With `--server` in Clans: deeds, witnessed crimes and dialogue change the relations between NPC factions as in the original; without it they stay as they are in Clans ([fixed NPC relations](simulation.md#fixed-npc-relations-meitou-only)). Always on in Co-op. |
| `--npc-ally-town-fights` | | off (Clans) | With `--server` in Clans: resident NPCs (such as Shinobi Thieves) defend allied players against the host town's guards as in the original; off by default so one player's crime in a city does not pull resident NPCs and town guards into a prolonged brawl ([resident NPCs stay out of town guard fights](simulation.md#resident-npcs-stay-out-of-town-guard-fights-meitou-only)). Always on in Co-op. |
| `--no-boss-assassination` | | off | With `--server`: a unique character no player plays is never knocked out from behind or kidnapped in its sleep ([no boss assassination](simulation.md#no-boss-assassination-meitou-only)). |
| `--reclaim-notice <hours>` | 0-2400 | `24` | With `--server`: the notice a reclaim by [eminent domain](simulation.md#eminent-domain) gives a house's holder, and a landlord a tenant, in game hours (0: at once). |
| `--max-houses-per-town <n>` | 0-1000 | `1` (Clans only) | With `--server` in Clans: the most houses one human faction may own or rent in one town ([house cap](simulation.md#house-cap)); 0: no cap. Inactive in Co-op and single player. |
| `--characters-per-player <n>` | 1-2048 | `10` | With `--server`: in Clans mode, characters each human player adds to their faction's character cap ([server rules](replication.md#server-rules)). |
| `--coop-faction-size <n>` | 1-2048 | `30` | With `--server`: in Co-op mode, total character limit of the shared faction ([server rules](replication.md#server-rules)). |
| `--coop-squad-size <n>` | 1-2048 | `20` | With `--server`: in Clans and Co-op modes, maximum members in one squad ([server rules](replication.md#server-rules)). |
| `--coop-max-squads <n>` | 1-2048 | `10` | With `--server`: in Clans and Co-op modes, maximum squads a human faction may create ([server rules](replication.md#server-rules)). |
| `--chat-local-radius <units>` | 1-100000 | `2250` | With `--listen`: how far a Local chat message carries from the speaker, X/Z world units ([chat](replication.md#chat)); the default is the camera leash's radius. |
| `--no-voice` | | off | With `--listen`: disables proximity voice chat on this server ([proximity voice chat](replication.md#proximity-voice-chat)); on by default. |
| `--voice-radius <units>` | 1-100000 | same as `--chat-local-radius` (`2250`) | With `--listen`: how far proximity voice chat carries from the speaker, in world units ([proximity voice chat](replication.md#proximity-voice-chat)). |
| `--chat-translation <service>` | `off`, `libretranslate`, `google`, `azure` | `off` | With `--listen`: machine-translate chat between the players' languages ([chat translation](replication.md#chat-translation)); the key goes in `chatTranslationKey` or `MEITOU_CHAT_TRANSLATION_KEY`. |
| `--chat-translation-url <url>` | http(s) address | LibreTranslate `http://localhost:5000`, Azure's global endpoint | With `--listen`: the LibreTranslate server or the Azure endpoint. |
| `--chat-translation-region <region>` | text | none | With `--listen`: the Azure Translator resource's region. |
| `--chat-translation-daily-chars <n>` | 0-100000000 | `16000` | With `--listen`: the most characters sent to the service a UTC day; 0 no limit. |
| `--chat-translation-channels <names>` | `global`, `local`, `faction`, `coalition`, `custom` | `global,local` | With `--listen`: the channels whose lines are translated, comma-separated. |
| `--spawn-towns` | list | none | With `--server`, offer additional [starting towns](dedicated-server.md#server-config) at character creation, e.g. `--spawn-towns "Heft,Shark"`. |
| `--start-stats <n\|n-n>` | 1-100, or a range of them | the game start's | With `--server`: every stat of a new player's characters starts at that level (`15`), or each is rolled in the range (`10-20`) ([server config](dedicated-server.md#server-config)). |
| `--no-landlords` | | off (Clans only) | With `--server` in Clans: no landlords: houses of outposts are not sold, given or traded on their own and nobody reclaims a house by [eminent domain](simulation.md#eminent-domain) (pending reclaims are called off), and nothing is [rented out](simulation.md#renting) (leases end). Town-house sales stay. Inactive in Co-op and single player. |
| `--no-road-building` | | off | With `--server`: blocks placing or moving exterior buildings within 25 m (250 world units) beyond any road's half-width ([server rules](replication.md#server-rules)); interior furniture and non-obstacle camp items stay allowed. |
| `--interaction-time <x>` | 0.01-100 | `1` | With `--server`: picking a lock and cutting a lock or shackles with a tool take x times the game's time (0.5: half as long; [server rules](replication.md#server-rules)). |
| `--motd <text>` | text | empty | Greet the joining player in a message box they close with Ok. |
| `--discord-url <url>` | Discord invite URL (`https://discord.gg/…` or `https://discord.com/invite/…`) | off | Optional Discord invite button shown in the MOTD window (protocol 165). |
| `--kofi-url <url>` | Ko-fi URL (`https://ko-fi.com/…`) | off | Optional Ko-fi link button shown in the MOTD window (protocol 165). |
| `--ticket-webhook <url>` | Discord webhook | off | Dedicated [ticket notifications](dedicated-server.md#admin-tickets-and-discord). Prefer `ticketWebhook` in the server config. |
| `--moderation-webhook <url or outbox>` | Discord webhook or `outbox` | off | Dedicated [ban and warning notices](dedicated-server.md#admin-tickets-and-discord). Prefer `moderationWebhook` in the server config. |
| `--send-rate <n>` | integer | `15` | With `--listen`, target updates per real second at every game speed (`ServerScaling.SendRate`). |
| `--adaptive-send-rate <on\|off>` | `on`, `off` | `on` | Dedicated server with `--listen`. Under pressure on the 15 TPS budget, send twice every three ticks ([server config](dedicated-server.md#server-config)). |
| `--player-mode <mode>` | `coop`, `clans` | as the world is | With `--listen`: puts the seats' mode before the first client joins (`coop`: every seat plays the player faction; `clans`: each gets a clan of its own). A world already in clans stays in clans. |
| `--connect <address>` | `host:port`, `udp://host:port`, `tcp://host:port` | | Without `--bots`: plays as a client of a server (`--server --listen`): no world of its own, saving, loading and the level editor are the server's, and the debug menu's cheats are an admin's ([replication](replication.md#replica-session), [admin](replication.md#host-and-join)); conflicts with `--server`, `--new-game`, `--load`, `--continue`, `--sandbox`, `--duel` and `--battle`; `--no-gpu` works. The hello carries the hash of this run's mods; when the server refuses them, the differences are logged (`mods` lines) and the run exits with `3` under `--no-gpu`, else starts on the title with a prompt that offers to sync them ([mod parity](replication.md#mod-parity)). With `--bots`: the hub the bots connect to. |
| `--transport <name>` | `udp`, `tcp`, `steam` | `udp` | With `--listen` or `--connect`: the links: UDP ([replication](replication.md#udp-transport)) or TCP, which a server listens on one of and a client uses the same of (a `--connect` address may say it, `udp://host:port`, `tcp://host:port`, and must not contradict `--transport`). `steam`: peer to peer over Steam Datagram Relay, `--listen <virtual port>` and `--connect <steamid64>[:<port>]`; needs the Steam client and Kenshi's Steam App ID ([replication](replication.md#steam)). |
| `+connect <target>` | `lobby:<id>`, `ip:<host>:<port>` | | Joins a game as `--connect` does (what Steam's Join Game starts the game with); also `+connect_lobby <id>` and a `meitou://join/...` link as an argument. A malformed one exits with 2. When the game cannot join, or its link ends for good, it shows the title with the reason; without a window (`--headless`, `--no-gpu`) or with `--screenshot` it exits with 3. |
| `--no-steam-online` | | off | Does not connect to the Steam client for lobbies, Rich Presence, Join Game and `--transport steam`. |
| `--title-notice <text>` | text | | Shows the text in a message box when the title opens (a game the Multiplayer window started that could not connect explains itself there). |
| `--player-id <id>` | text | saved name, else prompt (required headless) | The name a `--connect` client plays as, which the other players see; its seat is its key's (docs/replication.md "Identity"). A Steam invite's game plays as the window's name too. |
| `--net-delay <ms>` | milliseconds | `0` | With `--connect` (no `--bots`): a test aid, adds `ms` to the replica link's round trip, half to each direction, in the transport (`DelayedConnection`; the link stays reliable and ordered). Pings measure it (`rttMs` of the control channel's `latency net`). See [responsiveness](replication.md#responsiveness). |
| `--net-jitter <ms>` | milliseconds | `0` | With `--connect`: each message's delay moves by up to `ms` either way, per direction (a message never passes one sent before it). |
| `--net-loss <percent>` | percent, up to 90 | `0` | With `--connect`: that share of the messages is held back by a retransmission timeout (the larger of 200 ms and 1.5 round trips), as a reliable link does after a loss; none is dropped. |
| `--bots <n>` | integer | `0` | With `--connect`: runs `n` bot clients in this process instead of the game (no world, window or sound; the install and its mods are loaded for the game data), until `--quit-after` or a signal. Each joins as player `bot-0000`, `bot-0001`, ... (a restart takes the same seats), keeps its view on its characters and now and then selects and moves them. |
| `--bot-order <seconds>` | number | `6` | With `--bots`: the mean time between a bot's orders. |
| `--nav-prebake <set>` | `none`, `towns`, `all` | `towns` | With `--server`: the zones whose navmesh is loaded from the cache or built in the background from boot, behind the zones the players need: `towns` the zones of the level's towns, `all` every zone with land too (about 3,000 zones, 2.5 MB each: ~7.5 GB), `none` only on demand. Pre-baking stops at the [low-water mark](simulation.md#server-scaling) of the navmesh zone budget. A server the Host game window started (`--stop-with-host`) defaults to `none`. |
| `--nav-zone-budget <n>` | integer 1 to 2147483646 | auto | Dedicated servers start evicting unused navmesh zones above this many loaded zones. Defaults to a third of available memory at 3 MiB per zone. |
| `--nav-background-rebuild <on\|off>` | on/off | `on` | Dedicated servers keep compatible cached zones playable during a [gradual refresh](dedicated-server.md#server-config). Off requires a current mesh on first load. |
| `--nav-prebake-radius <n>` | integer | `0` | With `--nav-prebake towns`: also the land zones within `n` zones of a town's zones (`1`: ~1,900 zones instead of ~390). |
| `--ragdoll-proxy <on\|off>` | `on`, `off` | `on` | With `--server`: a whole-body ragdoll is a single root body on the server and a replica runs the articulated ragdolls itself; `off`: the server simulates every ragdoll as a single player's game does ([ragdolls](simulation.md#ragdolls), [on a replica](replication.md#ragdolls-on-a-replica)). |
| `--animation-proxy <on\|off>` | `on`, `off` | `on` | With `--server`: the server runs only gameplay-coupled animation steps (drawn facing, combat strafing, relocating root motion, movement-disabling holds and posture timers) and publishes compact `AnimationIntent` instead of blended layers; a replica runs `AnimationSystem` locally ([animations on a replica](replication.md#animations-on-a-replica)). |
| `--sim-threads <n>` | `>= 1` | auto | With `--server`: fixed simulation thread count (default: physical P-core count on pinned hybrid CPUs, else `cores - 2` up to 16). |
| `--pin-cores <on\|off>` | `on`, `off` | `on` | Dedicated Linux servers reserve a physical core for ticks on AMD and hybrid CPUs. See [CPU pinning](dedicated-server.md#server-config). |
| `--huge-pages <on\|off>` | `on`, `off` | `on` | With `--server` (dedicated servers on Linux): runs a paced background `MADV_COLLAPSE` thread to promote anonymous heap mappings to 2 MiB pages. |
| `--utf8-names` | | off | File and mod names as UTF-8 on Windows too, as on Linux and macOS ([name encoding](formats/overview.md#name-encoding)): for multiplayer sessions across systems; a `mods.cfg` with non-ASCII names written in the Windows code page is then misread. |
| `--data-check` | | | Scans the active load order for data and level file errors (missing mods, changed record types, etc.) and exits (`0` = clean, `1` = problems found). |
| `--load <folder>` | save folder | none | Loads a Meitou or vanilla Kenshi save directly. Works with `--screenshot`. |
| `--continue` | | off | Loads the newest save across all save folders (`SaveModList.Roots`) without verifying that its mods match the current load order. Cannot be combined with `--load`; exits with code `1` if no save exists. |
| `--seed <n>` | integer | `0` | Sets the world RNG seed. Persists if you start a new game from the main menu. |
| `--no-population` | | off | Disables NPC spawning and movement. |
| `--move-to <x> <z>` | two numbers | none | With `--new-game`: selects the starting squad and orders it to walk to `(x, z)` (useful for scripted screenshots). |
| `--ticks <n>` | integer | `0` | With `--screenshot`: runs `n` simulation ticks before capturing. |
| `--quit-after <s>` | seconds | none | Exits automatically after `s` seconds and prints the frame rate (smoke test). |
| `--no-precompile` | | off | Disables background JIT precompilation; methods compile on first use instead. |
| `--play-bench <dir>` | folder | none | Runs a scripted benchmark, logs every frame to `frames.csv` and `summary.md`, and exits. Forces unlimited FPS and vsync off (a later `--vsync` turns vsync back on). Works with `--load` or `--new-game` on Vulkan and Metal. Reads `meitou.user.json` but never writes it ([bench](bench.md#play-benchmark)). |
| `--play-sweep <file>` | sweep file (JSON) | none | With `--play-bench`: measures the file's quality tiers at its camera views, each settled first, and attributes its switches, instead of the script; also writes `sweep.csv` and `attribution.csv`. A malformed file exits 2, a sweep the run cannot do (unknown switch, other weather) or did not finish exits 1 ([bench](bench.md#sweep)). |
| `--benchmark <tier>` | `potato`, `low`, `medium`, `high`, `ultra`, `extreme` | none | Runs the launcher benchmark at the given quality tier using default settings (ignores and doesn't touch `meitou.user.json`). Requires `--benchmark-out`. On macOS runs on Vulkan or, with `--renderer metal`, in a full-screen Space with a fixed 1920x1080 scene. Exit codes: `0` ok, `5` GPU lacks ray queries required by tier, `6` wrong save for scenario, `7` unknown scenario ([bench](bench.md#launcher-benchmark)). |
| `--benchmark-scenario <id>` | `bases`, `shark-flyby`, `stress-base`, `hub-spin` | `bases` | Selects the benchmark scenario. `bases` and `stress-base` require `--load` with their saves; `shark-flyby` and [`hub-spin`](bench.md#hub-spin) start a new game and forbid `--load`. |
| `--benchmark-out <dir>` | folder | none | Output directory for `--benchmark` (`frames.csv`, `summary.md`, `result.json`). |
| `--benchmark-list <file>` | file path | | Writes benchmark version, the renderers it runs on and available scenarios as JSON and exits. Must be the only arguments. |
| `--benchmark-probe <file> [--renderer metal]` | file path | | Probes hardware via a headless Vulkan device (with `--renderer metal` the Mac's Metal device), writes a JSON report, and exits. Must be the only arguments. |
| `--settings-schema <file>` | file path | | Writes the launcher's settings schema and exits. Must be the only two arguments; creates no log or window. |
| `--recommend-preset <file>` | file path | | Writes the recommended graphics preset for this hardware (`HardwareProbe`, [launcher](launcher.md#graphics)) as JSON and exits. Must be the only two arguments; creates no log or window. |
| `--wiki-export <dir>` | folder | | Exports game data (zones, towns, factions, squads, NPCs, items, buildings, shops, characters, research, animals, spawns, including active mods) as JSON for agent playtesting and exits ([agent playtest](agent-playtest.md)). |
| `--facts-only` | | off | With `--wiki-export`: strips description text and exports only names, IDs, numbers, coordinates, conditions, and relations. |

### Server PGO

`--server` enables tiered compilation and dynamic PGO and collects garbage at 32 MB a heap ([engine](engine.md) "GC"), including the Host menu's server process. The client keeps its original defaults.
The runtime reads these settings before startup. A direct launch with one missing restarts once (on Windows the parent waits for the
child). Set `DOTNET_TieredCompilation=1`, `DOTNET_TieredPGO=1` and `DOTNET_GCgen0MaxBudget=0x2000000` before launch to skip this step, or give them
other values (tiering `0`, `0x1000000` for the client's 16 MB) to opt out.

### Agent channel (debug)

Used by automated playtesting ([agent playtest](agent-playtest.md)); not intended for normal play or benchmarks.

| Option | Value | Default | What it does |
|---|---|---|---|
| `--control-port <port>` | 0-65535 | `MEITOU_CONTROL_PORT` | [Agent TCP socket](agent-playtest.md#4-the-control-channel) on 127.0.0.1. Zero selects a free port. Ignored on dedicated servers. |
| `--exec "<cmd; cmd>"` | console commands | none | Runs console commands in order once the world loads and settles. If a command fails, prints `setup failed: ...`, skips the rest, and exits with code `3`. Alias: `--setup`. |
| `--screenshot-after <s>` | seconds | none | Waits `s` seconds after setup, saves a screenshot, and exits (`0` ok, `3` setup failed, `4` screenshot failed). |
| `--screenshot-out <png>` | file path | `./meitou-shot.png` | Output file for `--screenshot-after`. |

### Without a GPU

`--no-gpu` (or `MEITOU_NO_GPU=1`) runs the whole game with no graphics device, window or sound (`HeadlessGameLoop`); `--renderer` is ignored.
No native Vulkan, Metal, GLFW, OpenAL, FreeType or Steam library is loaded (**Verified**: `/proc/<pid>/maps` of a Linux `--no-gpu --new-game`
run lists none; only their managed wrapper assemblies are mapped).

- Each frame steps what the drawn loops step besides drawing: the world's ticks, saves, loads, a new game and the main menu, the camera rig, the
  interface's screens and control-tick actions, the code mods' frames (the Lua mods run in the world's tick), the interior view, the weather
  scheduler and the hazards the simulation reads, the effect groups (weather effects, map placers, building effects) and the control channel. Frames
  run at `--fps-limit` (default 30, `0` uncapped; `--play-bench` uncapped).
- Buildings: the zones within one zone width (4608 units) of the camera's target and of each player character are laid out on workers as the
  object renderer lays them out, and kept for their indoor volumes; a runtime building lays its zone out again (once a frame, not for ground
  items). The interior view, the picks on building floors, the floor ground types and the interiors shown to the simulation are asked of them.
  The interior view opens the buildings a drawn run opens (**Verified**: in a `--headless` new game `interior-view 0` over 40 of The Hub's
  buildings opens one Small Shack; in a `--no-gpu` one that shack, the leader ordered into it, a building placed with `place-building` and the
  same after a quicksave and quickload all show in `state`'s `interior.views`, and none after `clear-building`).
- Scene changes have no sky arrival and no loading cover wait.
- No pictures: `--screenshot` and `--benchmark` are refused (exit `2`); the channel's `screenshot` and `--screenshot-after` fail with
  `--no-gpu draws no picture`; a feedback report is taken without one. `--play-bench` writes its summary with the GPU columns at 0.
- The pointer moves only through the control channel (`mouse`, `click`, `press`, `release`). The run never writes `meitou.user.json`.
- A server with a hub (`--listen`) arranges the interface's controls only on frames something may read them: while the agent's orders can run
  (`--control-port`, `--exec`, the console), the play benchmark runs, a pointer step waits or a screen is open. On other frames the interface only
  follows the world (`PlayerInterface.SyncUi`: the screens that open and close with it, the town panel), and code mods' interface factories are not
  called. On those frames the interior view is made and handed on as always (the buildings shown to the simulation, which its dialogue reads,
  `ModFrame.ShownFloors` and `ViewedFloor`, the camera's floors), but marks no character or ground item hidden (`InteriorView.HiddenIndoors`,
  `GroundItemSync.HiddenGround`: only the draw, the picks, the interface and the agent's reports read them). A save's ground item poses are the
  shown items' and do not depend on it.

### Graphics and UI

| Option | Value | Default | What it does |
|---|---|---|---|
| `--fps-limit <n>` | integer | `150` (`meitou.user.json`) | Caps frame rate when vsync is off (`0` = unlimited). |
| `--vsync` / `--no-vsync` | | `meitou.user.json` (off) | Overrides vsync for this session. |
| `--hdr` / `--no-hdr` | | `meitou.user.json` (off) | Enables or disables HDR10 output for this session ([post](render-post.md#hdr-output)). |
| `--renderer <vulkan\|metal>` | `vulkan` or `metal` | `metal` in the Mac's ARM build, else `vulkan` | Chooses the graphics backend. Metal is macOS only. |
| `--metal-gpu-budget <MB>` | MB (> 0) | `MEITOU_METAL_GPU_BUDGET_MB`, or 1/3 of Mac RAM (`5120` to `10240`) | Sets Metal's GPU memory guard ceiling for this session. Overrides the environment variable. |
| `--pbr-masks` | | off | Opts every loaded material into MEWA 4-channel PBR masks (`R` metallic, `G` emissive, `B` wildcard, `A` baked AO; [runtime materials](formats/runtime-materials.md#unified-pbr-materials-zero-config-sidecars-and-generic-channel-manifests)); without it, standard PBR sidecars (`_orm`/`_arm`/`_rma`/`_mra` or separate `_ao`/`_roughness`/`_metallic`) auto-detect and custom packings opt in via `meitou.materials.json` or FCS fields. |
| `--ui <faithful\|meitou>` | `faithful` or `meitou` | `meitou.user.json` (`meitou`) | Switches UI style independently of graphics settings. |
| `--ui-showcase` | | off | With `--screenshot`: captures HUD, inventory, stats, map, menus, trade, and dialogue in the active UI style. |
| `--ui-panel <name>` | panel name | none | With `--screenshot`: opens a specific UI panel (`hud`, `hud-expanded`, `inventory`, `stats`, `overview`, `menu`, `title`, ...). |
| `--settings-showcase` | | off | With `--screenshot`: captures screenshots of the Settings Graphics page (tabs, presets, Save As, Low quality, Faithful). |
| `--title-preview` | | off | With `--screenshot`: renders the staged Meitou title screen (forces Meitou UI and main menu style). |

### Sandbox, scenes, duel, and battle

| Option | Value | Default | What it does |
|---|---|---|---|
| `--sandbox [n]` | `1` to `1000` | off (`1` if no number given) | Launches an animation sandbox on a flat wireframe floor. `n = 2` places two characters facing each other; extras stand idle in rings around them. |
| `--sandbox-character <name>` | `CHARACTER` or `ANIMAL_CHARACTER` name or ID | first character of default start | Picks which character spawns in the sandbox. |
| `--sandbox-mode <list>` | comma list: `walk`, `run`, `free`, speed in u/s, `patrol`, `fight` | idle | Initial behavior for the sandbox character (e.g. `run,patrol`). |
| `--sandbox-races` | | off | Spawns one character of every humanoid race in rings around the center pair. |
| `--sandbox-animals` | | off | Spawns one animal of every race used by `ANIMAL_CHARACTER` records (first record per race). |
| `--terrain-sandbox [cliffs] [x,z]` | | flattest spot `(38376,-8280)`; cliffs `(92164,123124)` | Loads an empty world displaying a test grid of terrain texture tiles (`cliffs` shows cliff textures on a steep slope). |
| `--graphics-studio [mode]` | `cornell`, `pbr`, `asset`, `dynamic`, `stress` | `cornell` | Launches an isolated Cornell Box GI & PBR test studio (`cornell`: static red/green/white room with tall & short boxes; `pbr`: 5×2 metallic/gloss calibration spheres + AO and emissive reference blocks; `asset`: inspects external `.mesh` + PBR textures on a pedestal; `dynamic`: animated moving occluders, sliding cyan colour-bounce baffle, orbiting light and sudden 3-second ceiling light cuts/colour flips to test GI ghosting; `stress`: 4×3 grid of 12 duplicated rooms with distinct wall palettes, 16 moving objects, 12 phase-switching ceiling spotlights and 6 orbiting point lights). Works interactively (free camera) or with `--headless --screenshot`. |
| `--studio-time <seconds>` | number | live clock | With `--graphics-studio dynamic` or `stress`: targets a specific timestamp in the 12-second dynamic GI cycle (omitted under `--screenshot`, captures a 4-phase ghosting sequence automatically). |
| `--studio-mesh <paths>` | `;`-separated `.mesh` paths | none | With `--graphics-studio asset` (implied): external Ogre `.mesh` file(s) to place on the studio pedestal. |
| `--studio-diffuse <path>` | texture path | none | External albedo+gloss diffuse texture for `--graphics-studio asset`. |
| `--studio-normal <path>` | texture path | none | External normal+opacity texture for `--graphics-studio asset`. |
| `--studio-mask <path>` | texture path | none | External PBR mask texture (MEWA, ORM or RMA according to `--studio-layout`) for `--graphics-studio asset`. |
| `--studio-orm <path>` | texture path | none | External standard ORM texture (`R` AO, `G` roughness, `B` metallic) for `--graphics-studio asset` (implies `--studio-layout orm`). |
| `--studio-emissive <path>` | texture path | none | External RGB emissive texture for `--graphics-studio asset`. |
| `--studio-layout <mode>` | `orm`, `arm`, `rma`, `mra`, `mewa`, `unity` | `orm` with `--studio-orm`, `mewa` with `--studio-mask`, else auto-sidecar | Selects PBR channel packing for `--graphics-studio asset`. An explicit mask wins over sidecars. A layout alone can use matching sidecars. |
| `--studio-compare` | | off | With `--graphics-studio asset`: places the asset side-by-side (left Vanilla, right PBR). |
| `--duel [x,z]` | | dune crest | Plays a looping, scripted two-Samurai duel at sunset. Locks time to `22:00` and clear weather unless `--time` or `--weather` is passed. |
| `--battle <n> <unit> <m> <unit> [rows]` | counts >= 1; `CHARACTER` or `ANIMAL_CHARACTER` name or ID | rows of `25` | Spawns two opposing NPC formations to fight each other. Press Backspace to restart. Incompatible with `--new-game`, `--load`, `--no-population`, `--duel`, and `--sandbox`. |
| `--battle-map <map>` | `plateau`, `mesa`, `fog`, `sandbox`, or `x,z` | `plateau` | Battle arena location (`mesa` = duel spot, `fog` = Fog Islands plateau, `sandbox` = flat wireframe floor). |
| `--battle-width <a>[,<b>]` | counts | `rows` value | Fighters per row for each side (a single number applies to both). |
| `--battle-no-fear` | | off | Prevents fighters from fleeing during a battle. |
| `--scene <name>` | `fight`, `turret`, `bed`, `acid`, `menu` | none | With `--screenshot` and `--load`: stages a test scenario and saves a sequence of frames. |
| `--scene-frames <n>` | `1` to `200` | `8` | Number of frames to capture in `--scene`. |
| `--scene-every <n>` | >= 1 | `30` | Simulation ticks between captured frames. |
| `--scene-npc <record>` | `CHARACTER` name or ID | `Bandit` | Enemy type spawned in the `fight` and `turret` scenes. |
| `--scene-town <name>` | partial town name | nearest turret | Town to move the squad to before running the `turret` scene. |

## Viewer (`meitou-viewer`)

Parsed in `tools/Meitou.ModelViewer/Program.cs`, `WorldApp.cs`, `WorldApp.FieldTour.cs`, `ImpostorApp.cs`, and `WorldCommandLine.cs`. Running with no arguments opens `--world --town "The Hub"`.

Mode dispatch: `--world`, `--view`, and `--bench-compare` launch the world viewer; `--impostor-preview` and `--impostor-bake-all` launch the impostor tool; anything else prints usage and exits with code `2`.

### World viewer (`--world`)

| Option | Value | Default | What it does |
|---|---|---|---|
| `--world` | | | Opens the world viewer. Accepts any [Shared world option](#shared-world-options). |
| `--view <name>` | `swamp`, `swamp-rain`, `swamp-low`, `dust`, `hub` | none | Loads a named camera, location, and weather preset (`NamedViews.cs`). Later flags override the preset. |
| `--quit-after <s>` | seconds | none | Exits after `s` seconds and prints total frames and average FPS. |
| `--terrain-sandbox [cliffs] [x,z]` | | flattest spot (`cliffs` sets yaw `180`) | Opens an empty world with a terrain texture grid; displays the tile name under the camera in the top-left corner. |
| `--field-tour <dir>` | folder | none | With `--terrain-sandbox`: renders a screenshot of every terrain tile and generates an `index.html` gallery. |
| `--tour-distance <u>` | units | `120` | Camera distance during `--field-tour`. |
| `--tour-pitch <deg>` | degrees | `30` | Camera pitch during `--field-tour`. |
| `--relief <Name=value>` | repeatable | default values | Overrides a `GroundRelief` or `RockSmoothing` parameter for the run (e.g. `TargetSlope=0.3`). |
| `--sequence <n>` | frames | `0` | With `--screenshot`: saves `n` additional consecutive frames (`name-01.png`, ...) after the main image. |
| `--zoom-step <f>` | fraction | `0` | With `--screenshot`: multiplies camera boom distance by `1 + f` each frame (negative zooms in). |
| `--pan-frames <n>` | frames | `0` | With `--screenshot`: stops camera motion (orbit, zoom, and pan) after sequence frame `n` (`0` = never stops). |
| `--pan-step <x>,<z>` | world X,Z | `0,0` | With `--screenshot`: world-space camera pan delta applied each frame. |

### Impostor tool (`--impostor-preview`, `--impostor-bake-all`)

| Option | Value | Default | What it does |
|---|---|---|---|
| `--impostor-preview <mesh>` | mesh name | none | Bakes and previews the distant impostor for a single mesh. |
| `--impostor-bake-all` | | off | Bakes impostors for all meshes. |
| `--rebake` | | off | Forces re-baking even if cached impostors already exist. |
| `--class <name>` | class name | none | Filters by impostor class (see `ImpostorApp.cs`). |
| `--out <dir>` | folder | `C:\Temp\meitou-impostors` | Output folder for previews and baked files. |
| `--size <W>x<H>` | pixels | `1600x900` | Preview image size. |
| `--debug <n>` | integer | `0` | Debug output verbosity level. |

## Shared world options

Parsed in `src/Meitou.Game/Rendering/Frame/WorldCommandLine.cs`, `src/Meitou.Game/Rendering/Post/PostProcessOptions.cs`, and `Enhancements.cs`. Supported by both the game and the viewer.

When an option maps to a settings row, it overrides that setting for the current session only without reading or overwriting `meitou.user.json` (`RunOnlySettings.Keys`). Startup-only settings (like water grid and ocean FFT resolution) are read before loading the world; all others can change live.

### Location, camera, and window

| Option | Value | Default | What it does |
|---|---|---|---|
| `--at <x>,<z>` | world X,Z | world center | Points the camera at `(x, z)`. |
| `--zone <i>,<j>` | zone coordinates | | Centers on zone `(i, j)` (`i` along `+X`, `j` along `+Z`). |
| `--town <name>` | partial town name | `The Hub` (game) | Starts at the first town whose name matches. |
| `--camera-code <hex>` | camera code or report string | | Jumps to a camera code copied from the viewer (`Ctrl+C`) or a feedback report location (`target x, y, z; ...; yaw a, pitch b, boom d`). |
| `--radius <zones>` | zones | `1.5` | Half-width of the loaded zone square (`4608` world units per zone). |
| `--yaw <deg>` / `--pitch <deg>` | degrees | `30` / `35` | Starting camera heading and pitch above the horizon. |
| `--distance <u>` | units | matches radius | Camera boom distance. |
| `--fly-to <x>,<z>` | world X,Z | | With `--screenshot`: moves the camera to `(x, z)` before capturing. |
| `--windowed` | | off (fullscreen) | Opens a bordered window (at `--size`, else the Resolution setting, else maximized). |
| `--background` | | off | Shows the window behind the others without taking the focus; it comes forward when the user brings it there (taskbar, Dock icon, Alt/Cmd+Tab), and full screen (or maximising) waits until then. On Linux the window manager may still focus it. On macOS without it, the game takes the focus once at start, and a window the user left while it loads is shown behind the others the same way. |
| `--hidden-window` | | off | Creates an invisible window (implies `--windowed`) for unattended runs like `--play-bench`. Renders and presents normally. |
| `--headless` | | off | Renders offscreen without audio at `--size` (default `1920x1080`). The 30 FPS default or `--fps-limit` applies after [loading](engine.md#host-and-loading). Vulkan needs no window or swapchain. Metal keeps its [window hidden](metal-backend.md#headless). Also enabled by `MEITOU_HEADLESS=1`. |
| `--no-gpu` | | off | Game only: runs without any graphics device ([Without a GPU](#without-a-gpu)). Implies `--headless` and `--no-audio`. Also enabled by `MEITOU_NO_GPU=1`. |
| `--gpu <n or name>` | number in log.txt's `gpu` list, or a part of the name | the Graphics card setting | Draws on that Vulkan device for this run; a missing or unusable one falls back to the best ([native renderer](renderer-native.md#which-gpu)). |
| `--monitor <n>` | 1-based index | the Monitor setting | Starts the window and its full screen on monitor `n` (GLFW's order) for this run; a missing one is automatic ([viewer](viewer.md), Alt+Enter). |
| `--show-keys` | | off | Opens the F10 key list on startup. |
| `--play-shots` | | off | Continuously flies through saved camera bookmarks in a loop. |
| `--crowd <n>` | count | `0` | Spawns `n` generated test characters in the starting town. |

### Output, resolution, and debugging

| Option | Value | Default | What it does |
|---|---|---|---|
| `--screenshot <out.png>` | file path | none | Renders offscreen to a PNG file and exits. |
| `--size <W>x<H>` | pixels | `1280x960` (`1280x720` for bench/A/B) | Render resolution. |
| `--no-vsync` | | vsync on (viewer) | Starts with vsync off. (In the game, handled under Graphics and UI.) |
| `--log-spikes` | | off | Logs frame spikes where GPU time or render-thread time (> 20 ms) exceeds 1.5x the median, plus a `simprof` breakdown every 5 seconds. |
| `--sway-step <s>` | seconds | | Advances grass sway by `s` seconds per frame (for motion checks with screenshots or benchmarks). |
| `--orbit-step <deg>` | degrees | | With `--screenshot`: orbits the camera by `deg` each frame to test upscaler motion vectors. |
| `--wireframe` | | off | Renders geometry in wireframe mode. |
| `--action-log <who>` | `off`, `squad`, or `everyone` | `everyone` | Logs character task changes and reasons to `log_actions.txt` next to `log.txt` ([simulation](simulation.md), "Action log"): `everyone` every character's, `squad` the player's characters' with each decision's trace; can also be toggled in the F10 menu. |
| `--debug <n>` | `1` or `2` | off | Terrain debug visualization: `1` = blend-map slot weights, `2` = layer weights. |
| `--debug-shadows <n>` | `1` to `4` | off | Shadow debug view: `1` = four cascade maps, `2` = shadow factor by cascade, `3` = shadow factor multiplied on scene, `4` = ray-traced sun view (blue cascades, green lit, red shadowed) with trace reason logs. |
| `--help` / `-h` | | | Prints command-line usage. |

### Time, weather, audio, and rendering

| Option | Value | Default | What it does |
|---|---|---|---|
| `--time <hour>` | hours | `13` | Sets the sun's time of day. |
| `--time-speed <h/min>` | game hours per real minute | `0` (paused) | Sets how fast the world clock advances. |
| `--day <n>` | game day | `0` | Starting day for the weather schedule. |
| `--weather <name\|auto>` | `auto` or `WEATHER` name | `auto` | Runs the weather scheduler (`auto`) or locks a specific weather record. |
| `--clouds <0..1>` | density | from weather | Overrides cloud cover density. |
| `--no-particles` | | off | Disables weather particles. |
| `--particle-prewarm <s>` | seconds | longest particle life | Simulates particles for `s` seconds before the first frame (`0` starts empty). |
| `--particle-density <x>` | `0.1` to `1` | `1` | Scales weather particle emission rate (effects placed on the map and on buildings keep theirs). |
| `--no-audio` | | off | Disables all audio. |
| `--audio-gain <dB>` | dB | `0` | Adjusts overall audio mix volume (`0` = default game level). |
| `--no-objects` | | off | Hides buildings and map features. |
| `--no-foliage` | | off | Hides trees, bushes, rocks, and grass. |
| `--grass-density <x>` | `0.1` to `2` | `1` | Scales grass blade density. |
| `--no-water` | | off | Disables water rendering. |
| `--water-grid <n>` | `64` to `1024` | `512` | Water mesh grid segments around the camera (Graphics > World > Water, steps of 64, startup only; the quality tiers set 256 at Medium, 512 at High and 1024 from Ultra). |
| `--water-waves <n>` | `128` or `256` | `256` | Wave resolution of the Meitou water: the texels a side of each of its four wave maps (Graphics > Water: Water wave resolution, startup only). `--water-ocean <n>`, its old name, is still taken (`64` runs `128`). |
| `--water-reflection <0..4>` | `0` to `4` | `4` | Water reflection detail (`0` = sky only, `4` = includes trees and rocks). |
| `--reflection-samples <n>` | samples | `4` | Samples per texel for half-res reflections (Reflection samples: off, 2x, 4x, 8x, live). |
| `--texture-quality <0..4>` | `0` to `4` | `0` | Drops `n` top mip levels from compressed textures (`0` = full resolution). Applies to this run only (not saved). |
| `--character-texture-quality <0..4>` | `0` to `4` | `--texture-quality` | Overrides texture mip drop for character textures only. Applies to this run only (not saved). |
| `--terrain-texture-quality <0..4>` | `0` to `4` | `--texture-quality` | Overrides texture mip drop for terrain textures only. Applies to this run only (not saved). |
| `--object-texture-quality <0..4>` | `0` to `4` | `--texture-quality` | Overrides texture mip drop for building and object textures only. Applies to this run only (not saved). |
| `--anisotropy <n>` | `1` to `16` | `16` | Maximum anisotropic texture filtering. |
| `--shadow-quality <0\|1\|2>` | `0`, `1`, or `2` | `2` | Shadow map resolution: `1024`, `2048`, or `4096`. |
| `--shadow-range <u>` | units (`0` = off) | `5000` (`10000` with Meitou shadows) | Shadow draw distance, clamped to `1000..9000` (or `1000..15000` with Meitou shadows). |
| `--shadow-filter <0\|1\|2>` | `0` to `2` | `2` | Meitou shadow filter quality (`0` and `1` are cheaper for low-end GPUs). |
| `--no-gi` | | GI on if ray queries supported | Disables ray-traced probe global illumination. |
| `--gi-debug <0..3>` | `0` to `3` | `0` | GI debug overlay: `1` = hit distance, `2` = one-bounce light, `3` = normals. |
| `--gi-hybrid <parts>` | comma list: `relocate`, `clouds`, `cache` | off | Enables `gihybrid` with only the listed sub-features ([render-gi](render-gi.md)). Maps to Lighting > Indirect light rows (live). |
| `--fog <u>` | units | `250000` | Distance where atmospheric haze reaches 100% (Sky & weather > Haze, `10000..1000000`, live). |
| `--material-distance <u>` | units | `30000` | Distance beyond which terrain switches to biome ground colour (World > Draw distances, `2000..100000`, live). |
| `--terrain-error <px>` | pixels | `16` (Meitou), `10` (Faithful) | Maximum allowed terrain LOD pixel error near the camera. |
| `--object-distance <u>` | units | `20000` (Meitou), `12000` (Faithful) | Full-detail draw distance for placed objects. |
| `--range-large <u>` | units | `50000` | Draw range for large foliage. |
| `--distant-range <zones>` | zones | `10` | How far distant towns render (`0` disables them). |
| `--impostor-budget <MB>` | MB | 8% VRAM (5% integrated), `48` to `1024` | VRAM cap for resident impostor atlases (World > Far impostors, `0..2048` MB in 16 MB steps; `0` = auto, live). |
| `--no-load-cache` | | off | Skips reading and writing load caches (foliage layouts, character LODs, world colour map, terrain colour tiles). |
| `--cache-root <dir>` | folder | the data folder (`MEITOU_DATA_DIR`) | Moves all derived caches (LODs, impostors, shaders, pipelines, terrain tiles, navmesh, audio codebooks, item icons) into this directory. Settings, saves, and photo presets stay put. Individual `MEITOU_*_CACHE` variables still take precedence. |
| `--low-end` | | off | Low-end PC preset, the Potato quality tier: short draw distances, no GI/shadows/reflections/AO/relief/light shafts/AA, `0.75` render scale, sparse grass and particles, simple terrain shading, and Faithful UI/main menu (leaves saved settings untouched). Flags placed after it override graphics options. |
| `--benchmark-baseline` | | off | Locked Vulkan benchmark configuration: `1920x1080` window (implies `--windowed`, later `--size` overrides), Medium tier, no GI (no ray queries), no ground parallax or tessellation, no upscaler, SMAA at native scale. Ignores and preserves saved settings. Later graphics flags are ignored in the game (honored in the viewer). Vulkan only (Metal applies saved settings over it). |

### Post-processing and upscaling (`PostProcessOptions.cs`)

| Option | Value | Default | What it does |
|---|---|---|---|
| `--post <meitou\|kenshi\|off>` | preset | `meitou` | Selects the post-processing chain preset (applied before the options below). |
| `--upscaler <off\|taa\|fsr\|dlss\|metalfx>` | upscaler | `taa` (Meitou), `off` (Faithful) | Chooses temporal upscaling. FSR and DLSS require vendor libraries; FSR runs FSR 4 or 3.1 by the FSR version setting; MetalFX is macOS Metal only (falls back to TAA). |
| `--render-scale <0.25..1 or name>` | `0.25..1` or `native`, `ultra-quality`, `quality`, `balanced`, `performance`, `ultra` | `0.67` (Quality) with Meitou upscaler, else `1` | Internal render resolution multiplier per axis. |
| `--no-fxaa` | | FXAA on | Disables FXAA when no temporal upscaler is active. |
| `--smaa` | | off | Uses SMAA instead of FXAA when no temporal upscaler is active. |
| `--no-heat-haze` | | on | Disables heat haze distortion. |
| `--bloom <x>` | `0` to `0.25` | from preset | Bloom intensity (`0` disables bloom). |
| `--particle-divisor <0\|1\|2\|4>` | divisor | `0` | Renders weather particles at `1/n` resolution (`0` picks per sprite). Rain and fire stay full resolution. |
| `--gtao-quality <0\|1\|2>` | `0`, `1`, or `2` | `1` | Ambient occlusion quality. For `gtao`: `0` = half-res 2x4, `1` = half-res 3x6, `2` = full-res 3x6 ([post](render-post.md), "GTAO"). For SSAO: 8, 12, or 20 taps. |

### Meitou and Faithful switches

| Option | Value | Default | What it does |
|---|---|---|---|
| `--meitou <ids>` | comma list or `all` | `all` | Enables the listed Meitou visual enhancements. |
| `--faithful <ids>` | comma list or `all` | | Disables the listed enhancements to match original Kenshi's look. |

Available switch IDs (`Enhancements.cs`): `ao`, `contact` (off by default, not enabled by `--meitou all`), `dither`, `haze`, `aa`, `shadows`, `range`, `impostors`, `reach`, `water`, `particles`, `lod`, `gi`, `tonemap`, `shafts`, `heathaze`, `night`, `planetshine`, `stars`, `nightgrade`, `clouds`, `cloudshadows`, `cloudfog`, `interiorgi`, `charlod`, `skin`, `interiorlamps`, `dayfires`, `closedinteriors`, `icons`, `blood`, `bloodsurfaces`, `footprints`, `parallax`, `displace`, `weld`, `tracers`, `dustlight`, `fog`, `movers`, `gihybrid`, `chars2` (off by default), `trails`, `contactfoam`, `objmetal` (off by default, not enabled by `--meitou all`), `gearblood` (off by default; enabled by `--meitou all`), `sway` (off by default, not enabled by `--meitou all`), `grazesun` (off by default; enabled by `--meitou all`), `dof` (off by default, not enabled by `--meitou all`), `vignette` (off by default, not enabled by `--meitou all`), `grain` (off by default, not enabled by `--meitou all`), `letterbox` (off by default, not enabled by `--meitou all`), `gtao` (off by default; requires `ao`; enabled by `--meitou all`), `lampshadows` (off by default, not in any preset), `ssr` (off by default), `traced` (off by default; enabled by `--meitou all`), `lampwarmth`, `glass`, `exposure`, `previewsun`, `editorbar`, `pbrspec`, `groundblend`, `linear`, `grasslight`, `highclouds` (off by default, not enabled by `--meitou all`), `ik`, `volhaze` (off by default, not enabled by `--meitou all`). Each switch's strength can also be adjusted from the Tab overlay.

The switches these flags set are this run's alone (`RunOnlySettings.Keys`): neither read from nor written to `meitou.user.json`,
nor the technique choice standing for one (`ao`/`gtao`: ambient occlusion type, `shadows`/`traced`: sun shadows, `gi`/`gihybrid`: global
illumination). The run reads every other switch as saved, and keeps the saved quality preset and look: `--meitou` / `--faithful` skip applying
the preset, and neither flag writes it or the look back.

### Offscreen benchmarks and A/B comparisons (`--screenshot`)

| Option | Value | Default | What it does |
|---|---|---|---|
| `--ab <id>` | switch ID | | Alternates between Meitou (A) and Faithful (B) for one enhancement switch. |
| `--ab-period <k>` | frames | `1` | Frames shown per side during `--ab`. |
| `--bench-frames <n>` | frames | off | Renders `n` offscreen frames after warmup and writes per-pass timings to JSON. |
| `--bench-out <file>` | file path | temp folder | Destination path for benchmark JSON output. |
| `--bench-motion <m>` | `still`, `orbit`, `fly`, `turn` | `still` | Camera movement mode during benchmarking. |
| `--bench-orbit <px>` | pixels/frame | | Orbit speed when `--bench-motion orbit` is used. |
| `--bench-serial` | | off | Waits for GPU completion every frame (measures CPU + GPU together). |
| `--bench-tris` | | off | With `--bench-frames`: counts triangles rendered per pass. |
| `--bench-shader-stats` | | off | With `--bench-frames`: writes `VK_KHR_pipeline_executable_properties` metrics to `<bench-out>.shaders.json` (bypasses `pipeline-cache.bin`; no fingerprint impact). |
| `--bench-compare <a.json> <b.json>` | two JSON files | | Prints a side-by-side comparison of two benchmark JSON files and exits. |
| `--no-gpu-lock` | | off | Skips waiting on `%TEMP%\meitou-gpu.lock`. |
| `--fly-benchmark <frames>` | frames | off | Flies the camera in a circle offscreen and prints frame-time percentiles. |
| `--fly-radius <u>` | units | `12000` | Flight circle radius. |
| `--fly-speed <u/frame>` | units/frame | `150` | Flight speed. |
| `--fly-pipelined` | | off | Keeps two frames in flight without stalling the GPU every frame. |
| `--fly-csv <file>` | file path | off | Writes per-frame timings and VRAM usage to CSV, plus allocator breakdowns every 30 frames in `<file>.owners.csv`. |

## Meitou.Tools (`meitou-tools`)

Parsed in `tools/Meitou.Tools/Program.cs`, `NavmeshOptions.cs`, `WeatherTool.cs`, and `AudioTool.cs`. Every subcommand except `image-diff` and `bench-import` reads your Kenshi installation (`fcs` only falls back to it if the given path does not exist locally).

| Subcommand | Arguments | What it does |
|---|---|---|
| `formats` | | Counts file types inside the install's `data` folder. |
| `fcs <file>` | path or name in `data` | Summarizes a `.mod` or `.base` file. |
| `load` | | Applies the active load order and summarizes merged game data. |
| `armour <name>` | armour name | Lists matching `ARMOUR` records after load-order merging alongside quicksave copies. |
| `meshes` / `skeletons` / `materials` | | Parses and reports on every mesh, skeleton, or material script. |
| `fcs-types` | | Maps numeric FCS record types to `fcs.def` names. |
| `fcs-records <N>` | type number | Prints fields for the first records of type `N`. |
| `record <name> [...]` | record name | Prints every field and reference list of all records matching `<name>` (any type). |
| `biomes` | | Lists every `BIOMES` record's five footstep ground types and layer textures. |
| `items` | | Resolves materials of worn `ARMOUR` and carried `CONTAINER` items and reports missing specs or textures. |
| `specs` | | Compares paint factors of `MATERIAL_SPECS_CLOTHING` records (base game vs. mods). |
| `characters [...]` | | Builds looks for every `ANIMAL_CHARACTER` and one character per humanoid race and reports missing meshes, skeletons, or textures. |
| `world` | | Cross-checks the heightmap, zone files, and `features.dat`. |
| `particles [effects]` | optional `effects` | Surveys particle scripts (`effects` also lists `EFFECT` records). |
| `particles weathers` | | Lists all fog volumes and `WEATHER` records with their effects, fog, and lights. |
| `particles warmup [weather...]` | weather names | Measures the cost of transitioning into the named weathers. |
| `navmesh [...]` | see below | Builds and inspects zone navmeshes and writes debug exports. |
| `weather [...]` | see below | Simulates season and weather timelines for a region. |
| `audio [bank] [...]` | see below | Surveys Wwise sound banks, dumps bank info, or decodes WAVs. |
| `image-diff <a.png> <b.png> [diff.png]` | | Reports mean pixel difference and percentage of pixels differing by more than 12/255. |
| `mod-check <save folder> [...]` | `[--ticks n] [--threads n] [--mod <dir>]...` | Runs headless single-thread vs. multi-thread determinism checks with code mods enabled (defaults: 600 ticks, 4 threads). |
| `probe <save folder> <mode> [...]` | `[args] [--ticks n] [--nav]` | Loads a save headless and inspects state (e.g. `near`, `watch`, `slaves`, `cages`, `talk`, `storage`, `resave`; with `--nav`: `heights`, `path`, `places`; run `meitou-tools probe` alone for the full list). |
| `objects <x> <z> <radius>` | world X, Z, radius | Lists towns, foliage meshes, and level buildings near a point under the active load order. |
| `icons <folder> [...]` | `[--enhanced] [--mods]` | Exports every item's inventory icon PNG and `icons.json` to `<folder>`. |
| `world-map <png> [step]` | `step` (default `16`) | Generates a top-down world map PNG. |
| `bench-import [...]` | `[--commit c] (--url <url> --token <tok> \| --dry)` | Imports legacy benchmark sessions from git history into the reports service (or prints them with `--dry`). |

### `navmesh` options

- **Target area:** `--zone x,z`, `--town name`, `--around n` (include `n` surrounding zones), `--box x0,z0,x1,z1`, `--base` (base-game records and levels only, ignoring enabled mods).
- **Exports & output:** `--geometry`, `--obj f.obj`, `--png f.png`, `--scale u`, `--repeat n`, `--fingerprint` (SHA-256 of cache files), `--verbose` (extra details on failed paths and interior faces).
- **Path & collision checks:** `--path x0,z0,x1,z1` (with `--from-y y`, `--to-y y`, `--closed`), `--route x0,z0,x1,z1` (long-range route with building footprints and map features), `--near x,z,radius` (buildings, features, carvers, and solids near a point), `--probe x,z[;x,z...]` (vertical column breakdown: triangles, solids, and both navmeshes), `--probe x,z,radius,step` (walkable-ground agreement map), `--feature-tops` (walkable tops per map feature), `--regions` (compares regions, extra islands, and overrun bridges within `--box`), `--ragdoll` (zone ragdoll collision triangles), `--compare x,z ...`.
- **Interiors:** `--no-interiors`, `--interior key` (parts, components, and coverage for one building), `--own-only` (building's own shapes without furniture or neighbors), `--compare-interiors x,z ... | towns` (compares interior coverage and street connectivity against original tiles, flagging `SEALED` rooms and buildings under 90%), `--survey-interiors zones|towns` (area comparison summed by building type, with `--name text`, `--png dir`, `--section x,z`, and `--border`).
- **Build settings (`NavBuildSettings`):** `--cell u`, `--cell-height u`, `--climb u`, `--tile n` (cells per tile), `--min-region n`, `--merge-region n`, `--simplify e` (contour error in cells), `--edge n` (max contour edge), `--monotone` (use monotone regions instead of watershed).

### `weather` options

`--region name`, `--at x,z`, `--days d0 d1`, `--seed n`, `--list` (list regions and calendars), `--extents`.

### `audio` options

`--media`, `--decode`, `--wav <folder> [wem id]`.

## Launcher (`launcher/Meitou.Launcher`)

The launcher accepts no command-line options of its own. When launching the game, it passes:

- Custom launch arguments from launcher settings (`LauncherConfig`), split on spaces. The Graphics page warns if `--low-end` or `--benchmark-baseline` is present, since they override graphics sliders.
- On macOS `--renderer <vulkan|metal>`: the one the launch arguments name, else the Mac's own ([launcher](launcher.md#renderer-on-macos)).

Environment variables managed by the launcher:

- Sets `KENSHI_PATH`.
- On Windows, Linux and macOS, for a Kenshi install with `steam_api64.dll` and **Launch as Kenshi on Steam** enabled, sets `SteamAppId`, `SteamGameId`, and creates a temporary `steam_appid.txt`. On Linux, also adds the Steam overlay renderer to `LD_PRELOAD` ([launcher](launcher.md#steam-overlay-and-play-time)).
- On macOS, clears any inherited `MEITOU_METAL_GPU_BUDGET_MB`, then sets it (when using Metal with a non-Auto budget) or the Vulkan loader path (`DYLD_LIBRARY_PATH`, `MacSupport.cs`). The Benchmark page clears every inherited `MEITOU_METAL_*` variable (the result must not depend on them).

## Development executables

Internal tools with no separate user docs:

- `tools/Meitou.MetalHost/Program.cs` (Metal sky backend test harness): `--hour <h>` (default `12`), `--hold` (1800 frames instead of 300), `--shot <bmp>` (sets frame count to 10 unless a later `--hold` overrides it, saving a BMP at frame 4, or frames 2 and 4 with `--table` where the second goes to `<name>.swap.bmp`), `--world` (uses the install's sky), `--tri` (triangle test), `--table` (bindless table triangle test; implies `--tri`).

## Environment variables

All environment variables starting with `MEITOU_` are automatically recorded in benchmark JSON files (`BenchSession.cs`).

| Variable | Read by | What it does |
|---|---|---|
| `KENSHI_PATH` | `src/Meitou.Core/Content/GameInstall.cs`, `tools/scripts/*.ps1` | Path to your Kenshi install folder. Also used by the test suite via `GameInstall.Locate`. |
| `MEITOU_LOG_TIMES` | `src/Meitou.Game/Host/GameConsole.cs` | Any non-empty value: prefixes every log line with elapsed seconds since startup. |
| `MEITOU_MODS_CFG` | `src/Meitou.Game/Host/Program.cs`, `tools/Meitou.ModelViewer/Program.cs` | Same as `--mods-cfg <file>` (the CLI flag wins if both are set); the model viewer reads it too. |
| `MEITOU_CONTROL_PORT` | `src/Meitou.Game/Host/GameOptions.cs` | Same as `--control-port <port>` (the CLI flag wins). |
| `MEITOU_HEADLESS` | `src/Meitou.Game/Rendering/Frame/WorldCommandLine.cs` | `1`: same as `--headless`. |
| `MEITOU_NO_GPU` | `src/Meitou.Game/Rendering/Frame/WorldCommandLine.cs` | `1`: same as `--no-gpu`. |
| `MEITOU_HOST_TOKEN` | `src/Meitou.Game/Host/ServerHubHost.cs` | A server's host token (overrides `hostToken` in `meitou.server.json`), and on a client the token it proves itself the host with ([host and join](replication.md#host-and-join)). Never on the command line, which the log records. |
| `MEITOU_ADMIN_PASSWORD` | `src/Meitou.Game/Host/ServerHubHost.cs` | A server's admin password: a player who types it into the F10 menu's login may use the cheats ([host and join](replication.md#host-and-join)), and `--admin-port` uses it for web administration. Overrides `adminPassword` in `meitou.server.json`; unset/empty with neither set: nobody logs in. Never on the command line; the Multiplayer window's Host page sets it from its admin password field. |
| `MEITOU_RCON_PASSWORD` | `src/Meitou.Game/Multiplayer/RconServer.cs` | Source RCON password for `--rcon-port` ([RCON](dedicated-server.md#rcon)). Overrides `rconPassword` in `meitou.server.json`; unset/empty with neither set: RCON does not start. Never on the command line. |
| `MEITOU_LOG_CAP_MB` | `src/Meitou.Game/Host/GameLog.cs` | Each log's cap in MiB (a whole number from 1): past it the log is cut to its last four fifths. Unset: 200 for a dedicated server (`--server` without `--stop-with-host`), else 10. |
| `MEITOU_LOG_NAME` | `src/Meitou.Game/Host/GameConsole.cs` | A plain file name next to the executable the run logs to instead of `log.txt` (a hosted server's `server.log`). |
| `MEITOU_RETURN_TO_TITLE` | `src/Meitou.Game/Multiplayer/GameRelaunch.cs` | `1`: a `--connect` game that cannot connect starts the title with the reason instead of ending, and one whose link ends while it plays goes back to its title (set for the restart of a mod switch from the title). A `+connect` game or one started by an invite link does so without it, unless it has no window (`--headless`, `--no-gpu`) or is for a picture (`--screenshot`). |
| `DYLD_LIBRARY_PATH` | `src/Meitou.Game/Rendering/Gpu/Core/VulkanDevice.cs`, `launcher/Meitou.Launcher/MacSupport.cs` | macOS Vulkan loader search path (set by the launcher). |
| `SteamAppId` | `src/Meitou.Game/Host/SteamSession.cs` | Steam app ID (set by the launcher on Windows and Linux). |
| `MEITOU_STEAM_API_PATH` | `src/Meitou.Game/Host/SteamApiLibrary.cs` | Linux: the Steamworks SDK's `libsteam_api.so` or its folder, tried after a copy beside the executable ([launcher](launcher.md#linux-steam-api-library)). |
| `SteamGameId` | launcher only | Set for the Steam overlay; not read by game code. |
| `XDG_CONFIG_HOME`, `XDG_DATA_HOME`, `XDG_DATA_DIRS` | `src/Meitou.Core/Content/GameInstallSources.cs` | Linux/macOS install lookup and `meitou/config.json` path. |
| `MTL_CAPTURE_ENABLED` | macOS Metal framework | Enables Metal GPU capture (triggered by `Ctrl+/` per game usage text). |
| `MEITOU_PASS_STATS` | `tools/Meitou.ModelViewer/PassMeter.cs`, `src/Meitou.Game/Rendering/Gpu/FrameLoop.cs` | `1`: prints a per-pass GPU timing breakdown. |
| `MEITOU_PASS_STATS_SKIP` | `tools/Meitou.ModelViewer/PassMeter.cs` | Number of warmup frames skipped before collecting pass stats (default `60`). |
| `MEITOU_BENCH_ORBIT` | `tools/Meitou.ModelViewer/FlyBenchmarkSession.cs` | Benchmark camera orbit speed in pixels per frame (`0.005` rad/px). |
| `MEITOU_BENCH_SKIP` | `FlyBenchmarkSession.cs` (default `1`), `SpikeLog.cs` (default `0`) | Initial frames excluded from benchmark percentiles and spike logs. |
| `MEITOU_FLY_TURN` | `FlyBenchmarkSession.cs` | Radians the fly benchmark turns per frame instead of flying forward. |
| `MEITOU_STREAM_LOG` | `tools/Meitou.ModelViewer/WorldApp.cs` | `1`: logs frames slower than 15 ms along with streamer timings. |
| `MEITOU_VRAM_KILL` | `tools/Meitou.ModelViewer/VramWatch.cs` | Exits benchmarks (code `9`) if VRAM exceeds this fraction of budget (default `0.95`; `0` = off). |
| `MEITOU_LOD_DEBUG` | `src/Meitou.Game/Rendering/Objects/WorldObjectRenderer.cs` | `1`: tints objects by LOD level; `2`: wireframe tinted by LOD level. |
| `MEITOU_FOLIAGE_RANGE` | `src/Meitou.Game/Rendering/Foliage/FoliageRenderer.cs` | Initial foliage range for offscreen tests. |
| `MEITOU_GRASS_RANGE` | `src/Meitou.Game/Rendering/Foliage/FoliageRenderer.cs` | Initial grass range for offscreen tests. |
| `MEITOU_GPU` | `src/Meitou.Game/Rendering/Gpu/Core/GpuChoice.cs` | As `--gpu` (which wins); wins over the Graphics card setting. |
| `MEITOU_FORCE_INTEGRATED` | `src/Meitou.Game/Rendering/Gpu/Core/VulkanDevice.cs` | `1`: forces integrated-GPU budgets on any graphics card. |
| `MEITOU_VRAM_BUDGET_MB` | `src/Meitou.Game/Rendering/Gpu/Core/VulkanDevice.cs` | Caps reported VRAM (for testing the memory guard). |
| `MEITOU_VK_VALIDATION` | `src/Meitou.Game/Rendering/Gpu/Core/VulkanDeviceOptions.cs` | Vulkan validation layers: `1` = standard, `sync` = +synchronization, `gpu` = +GPU-assisted, `0` = off. |
| `MEITOU_DLSS_FAIL_AT` | `src/Meitou.Game/Rendering/Upscalers/DlssUpscaler.cs` | Test hook: simulates a DLSS failure after `n` frames to verify fallback to TAA. |
| `MEITOU_DIAG_SUBMIT` | `src/Meitou.Game/Rendering/Gpu/FrameLoop.cs` | `1`: diagnostic (issue #108) - waits for world rendering before drawing UI, and UI before presenting. Slower. |
| `MEITOU_DIAG_IDLE` | `src/Meitou.Game/Rendering/Gpu/FrameLoop.cs` | `1`: diagnostic (issue #108) - waits for all in-flight frames before starting the next. Slower. |
| `MEITOU_DIAG_NO_MATERIAL_CACHE` | `src/Meitou.Game/Rendering/Gpu/FrameLoop.cs` | `1`: diagnostic (issue #319) - disables the terrain material cache so every pixel shades all layers. |
| `MEITOU_DIAG_NO_GROW` | `src/Meitou.Game/Rendering/Gpu/FrameLoop.cs` | `1`: diagnostic (issue #319) - prevents terrain layer arrays and grass buffers from growing. |
| `MEITOU_DIAG_FAULT` | `src/Meitou.Game/Rendering/Gpu/Core/DeviceFault.cs` | `1`: diagnostic (issue #319) - tracks GPU addresses (`VK_EXT_device_address_binding_report`) and pass markers for device-lost crash reports, logs freed character texture accesses (`diagnostic #319:`), and shows a startup warning dialog in interactive sessions. |
| `MEITOU_VRAM_GUARD` | `src/Meitou.Game/Rendering/Frame/WorldGpuBuilder.cs`, `MetalGameLoop.cs` | `0`: disables the VRAM pressure guard (enabled by default). |
| `MEITOU_DISCORD_APP_ID` | `src/Meitou.Game/Host/DiscordPresence.cs` | Overrides Meitou’s built-in Discord application ID. Turn sharing off under Interface → Discord Rich Presence. Only interactive clients share activity, elapsed time, day and squad or online player count. |
| `MEITOU_DATA_DIR` | `src/Meitou.Core/Content/DataFolder.cs` | Meitou's data folder: `meitou.user.json`, look presets, tutorial state, saves, photo presets, camera shots and the caches (default `%LOCALAPPDATA%\Meitou`); the launcher sets it to the install folder ([launcher](launcher.md#data-folder)). Ignored unless a fully qualified path. |
| `MEITOU_OBJECT_LOD_CACHE` | `src/Meitou.Game/Rendering/Objects/ObjectLodGen.cs` | Custom folder for the object LOD cache (default under `%LOCALAPPDATA%\Meitou`). |
| `MEITOU_CHARACTER_LOD_CACHE` | `src/Meitou.Game/Rendering/Characters/CharacterContent.cs` | Custom folder for the character LOD cache. |
| `MEITOU_IMPOSTOR_CACHE` | `src/Meitou.Game/Rendering/Impostors/ImpostorCache.cs` | Custom folder for the impostor cache. |
| `MEITOU_SSAO_STAMPS` | `src/Meitou.Game/Rendering/Post/AmbientOcclusion.cs` | `1`: records GPU timestamps around the SSAO pass (diagnostic). |
| `MEITOU_SHAFT_STAMPS` | `src/Meitou.Game/Rendering/Post/LightShafts.cs` | `1`: records GPU timestamps around the light-shaft pass (diagnostic). |
| `MEITOU_UPSCALER_LOG` | `src/Meitou.Game/Rendering/Upscalers/Streamline.cs`, `FfxUpscaleContext.cs`, `FrameGeneration.cs` | `1`: logs verbose upscaler info (errors are always logged). |
| `MEITOU_DLSS_PATH` | `src/Meitou.Game/Rendering/Upscalers/VendorUpscalers.cs` | Folder containing the DLSS runtime (Streamline DLLs on Windows; DLSS model and `libmeitou_ngx.so` on Linux). |
| `MEITOU_STREAMLINE_PATH` | `src/Meitou.Game/Rendering/Upscalers/VendorUpscalers.cs` | Legacy alias for `MEITOU_DLSS_PATH` (used if that is unset). |
| `MEITOU_FFX_PATH` | `src/Meitou.Game/Rendering/Upscalers/FfxApi.cs` | FidelityFX runtime location, before the executable's folder. SDK 1.1.4: `libamd_fidelityfx_vk.so` / `amd_fidelityfx_vk.dll` (FSR 3.1 and swapchain). Linux ML providers: `libamd_fidelityfx_upscaler_vk.so` and `amd_fidelityfx_framegeneration_vk.so`. Windows SDK 2.4: `amd_fidelityfx_loader_vk.dll` with its upscaler or frame-generation DLL beside it or the executable. A directory holds these names; a recognized library file selects that file and looks for the others beside it. A custom filename selects SDK 1.1.4. See [FSR 4 frame generation](render-post.md#fsr-4-frame-generation). |
| `MEITOU_DLSS_PRESET` | `src/Meitou.Game/Rendering/Upscalers/VendorUpscalers.cs` | Overrides the DLSS preset number from settings. |
| `MEITOU_NGX_LOG` | `src/Meitou.Game/Rendering/Upscalers/Ngx.cs` | `1`: prints the full NGX log (DLSS on Linux). |
| `MEITOU_DLSS` | `src/Meitou.Game/Rendering/Upscalers/VendorUpscalers.cs` | `0`: disables DLSS runtime loading (Streamline on Windows, NGX on Linux/Windows). |
| `MEITOU_BENCH_ONLY` | `src/Meitou.Game/DevTools/PlayBench.cs` | Comma list of `--play-bench` segments to run (e.g. `settle,zoom`). |
| `MEITOU_CHARACTER_PREPASS` | `src/Meitou.Game/Rendering/Characters/CharacterPrepass.cs` | `0`: disables the character depth prepass on backends that use it (A/B test). |
| `MEITOU_CHARACTER_VISIBILITY` | `src/Meitou.Game/Rendering/Characters/CharacterRenderer.Draw.cs` | `0` = never use the character visibility buffer, `1` = always, unset = automatic by triangle count. |
| `MEITOU_FOG_SHADOW_LATE` | `src/Meitou.Game/Rendering/Post/PostProcess.LateFogShadow.cs` | `0`: disables applying fog volume shadow after temporal upscaling (A/B test). |
| `MEITOU_GRAPHICS_QUEUES` | `src/Meitou.Game/Rendering/Gpu/Core/VulkanDevice.cs` | Caps the number of Vulkan graphics-family queues created (for testing single-queue devices). |
| `MEITOU_GRASS_OCCLUSION` | `src/Meitou.Game/Rendering/Foliage/FoliageGrassGpu.cs` | `0`: disables depth-pyramid occlusion culling for grass pages (A/B test). |
| `MEITOU_GTAO_LEVELS` | `src/Meitou.Game/Rendering/Post/PostProcess.Gtao.cs` | `0`: reads full-resolution depth on every GTAO tap instead of coarser mip levels (A/B test). |
| `MEITOU_NO_ALIAS` | `src/Meitou.Game/Rendering/Gpu/Core/TransientImagePool.cs` | `1`: disables transient render-target memory aliasing. |
| `MEITOU_SHADER_DIR` | `src/Meitou.Game/Rendering/Gpu/Shaders/ShaderOverrides.cs` | Folder to dump and hot-override GLSL shader sources at startup. |
| `MEITOU_SKY_FIRST` | `src/Meitou.Game/Rendering/Frame/WorldFrame.Draw.cs` | `1`: draws the sky before opaque geometry instead of behind it (A/B test). |
| `MEITOU_STUDIO_DEBUG` | `src/Meitou.Game/Rendering/Characters/CharacterShaders.cs`, `src/Meitou.Game/Rendering/Objects/BuildingLodShaders.cs` | `1`: visualizes studio/portrait lighting shadow and sky terms as colours. |
| `MEITOU_SUN_MAP_CACHE` | `src/Meitou.Game/Rendering/Gi/TracedSunCache.cs` | `0`: disables caching of static traced sun-map texels (A/B test). |
| `MEITOU_SUN_MAP_SPREAD` | `src/Meitou.Game/Rendering/Shadows/ShadowPass.Meitou.cs` | `0`: updates every traced sun-map layer every frame instead of spreading updates (A/B test). |
| `MEITOU_TERRAIN_RESOLVE` | `src/Meitou.Game/Rendering/Post/PostProcess.TerrainResolve.cs` | `0`: draws terrain patches twice instead of resolving terrain colour in a post pass (A/B test). |
| `MEITOU_TITLE_AMBUSH` | `src/Meitou.Game/Title/TitleAmbush.cs` | `1`: forces the rare title-screen ambush event; `0`: disables it (unset rolls 1 in 5000). |
| `MEITOU_TERRAIN_RELIEF_PASS` | `src/Meitou.Game/Rendering/Terrain/TerrainLateColour.cs` | `0`: the ground parallax marches in the terrain's resolve instead of a pass of its own (A/B). |
| `MEITOU_TERRAIN_PREPASS_DEPTH` | `src/Meitou.Game/Rendering/Terrain/TerrainLateColour.cs` | `1`/`0`: the terrain resolve's prepass writes its depth from the fragment's z, or leaves the rasteriser's (default: off now that resolve matches within 2 ULPs; A/B). |
| `MEITOU_TERRAIN_NO_NORMAL` | `src/Meitou.Game/Host/MetalGameLoop.cs` | `1`/`true`: uses a terrain shader without normal maps (A/B test; fixed before first draw). |
| `MEITOU_METAL_GPU_BUDGET_MB` | `src/Meitou.Game/Host/MetalGameLoop.cs` | Metal VRAM budget in MB (default: 1/3 of Mac RAM in 256 MB steps, `5120..10240`, capped by Metal's recommended working set). Set by launcher unless Auto; overridden by `--metal-gpu-budget`. |
| `MEITOU_METAL_NO_TAA` | `Host/MetalGameLoop.cs` | `1`/`true`: disables Metal upscaler/TAA (no jitter or temporal resolve; diagnostic). Keeps saved render resolution in fullscreen. |
| `MEITOU_METALFX` | `Host/MetalGameLoop.cs` | `1`/`true`: enables MetalFX upscaling (same as `--upscaler metalfx`). |
| `MEITOU_METALFX_SPATIAL` | `Host/MetalGameLoop.cs` | `1`/`true`: uses MetalFX spatial mode. |
| `MEITOU_METAL_FOLIAGE` | `Host/MetalGameLoop.cs` | `0`: disables foliage on Metal. |
| `MEITOU_METAL_CLOUD_SHADOWS` | `Host/MetalGameLoop.cs` | `0`: disables cloud shadows on Metal. |
| `MEITOU_METAL_WATER` | `Host/MetalGameLoop.cs` | `0`: disables water on Metal. |
| `MEITOU_METAL_SHADOWS` | `Host/MetalGameLoop.cs` | `0`: disables shadows on Metal. |
| `MEITOU_METAL_NO_IMPOSTORS` | `Host/MetalGameLoop.cs` | `1`: disables distant impostors on Metal. |
| `MEITOU_METAL_NO_TERRAIN_TEXTURES` | `Host/MetalGameLoop.cs` | `1`: disables terrain textures on Metal (prints a notice). |
| `MEITOU_METAL_NO_PARTICLES` | `Host/MetalGameLoop.cs` | `1`: disables weather particles on Metal. |
| `MEITOU_METAL_GROUND_RELIEF` | `Host/MetalGameLoop.cs` | `0`/`false`: disables ground parallax relief on Metal. |
| `MEITOU_METAL_GI_LOG` | `src/Meitou.Game/Rendering/Metal/Gi/MetalProbeGi.cs` | `1`: logs the Metal probes and traced scene every 600 updates. |
| `MEITOU_METAL_NO_GRASS` | `Host/MetalGameLoop.cs` | `1`: disables grass blades on Metal. |
| `MEITOU_METAL_NO_FOLIAGE_MESHES` | `Host/MetalGameLoop.cs` | `1`: disables foliage meshes on Metal (keeps grass). |
| `MEITOU_METAL_GPU_CULL` | `Rendering/Foliage/MetalGpuCull.cs` (read by `MetalGameLoop.cs`, `MetalFrame.cs`, `FoliageRenderer.cs`) | GPU foliage culling is the default on Metal; `0`/`false`: the CPU cull. |
| `MEITOU_METAL_CPU_CULL` | `Rendering/Foliage/MetalGpuCull.cs` | `1`: forces CPU foliage culling over GPU culling. |
| `MEITOU_METAL_TRACE` | `Host/MetalGameLoop.cs`, `MetalPipelines.cs` | `1`: traces the Metal frame loop plus pipeline state and shader library compile times. |
| `MEITOU_METAL_NO_BUILDINGS` | `Host/MetalGameLoop.cs` | `1`: skips runtime building, ground-item, and lamp updates (freeze diagnostic). |
| `MEITOU_METAL_NO_PARTICLE_COVERAGE` | `src/Meitou.Game/Rendering/Metal/MetalPostChain.cs` | `1`/`true`: stops particles from writing TAA coverage alpha. |
| `MEITOU_METAL_SETTINGS` | `Host/MetalGameLoop.cs` | `1`/`true`: opens the Settings panel automatically for still captures. |
| `MEITOU_METAL_FAST_MATH` | `src/Meitou.Game/Rendering/Metal/MetalShaders.cs` | Controls Metal fast-math compilation (`1` on, `0` off, unset = Metal default on). |
| `MEITOU_METAL_DUMP` | `src/Meitou.Game/Rendering/Metal/MetalShaders.cs` | Dumps translated MSL shader source files into this folder. |
| `MEITOU_METAL_NO_COMPRESSION` | `src/Meitou.Game/Rendering/Metal/MetalContext.cs` | `1`: disables lossless render-target compression (A/B test). |
| `MEITOU_METAL_SLOT_WAIT` | `src/Meitou.Game/Rendering/Metal/MetalContext.cs` | Frame pacing mode: unset/`1` = wait on reused slot fence (default), `0`/`false` = frame-number only, `serial` = single frame in flight. |
| `MEITOU_METAL_NO_STATE_CACHE` | `src/Meitou.Game/Rendering/Metal/MetalCommandList.cs` | `1`: disables encoder state caching (A/B test). |
| `MEITOU_METAL_SHAFT_SCAN` | `src/Meitou.Game/Rendering/Post/PostComposite.cs` | `0`: runs light-shaft integration and scatter as two fragment passes instead of a compute scan (A/B test). |
| `MEITOU_METAL_PRIVATE_STATIC` | `src/Meitou.Game/Rendering/Terrain/TerrainRenderer.cs`, `TerrainTextures.cs` | `1`: uses GPU-private storage for static terrain data (A/B test). |
