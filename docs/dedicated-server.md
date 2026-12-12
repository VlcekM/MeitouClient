# Dedicated server image

**Engine** (not in the original). Code: `server/Dockerfile`, `server/entrypoint.sh`, `.github/workflows/server-image.yml`.

The release's Linux build (`Meitou-<version>-linux-x64.zip`) on `ubuntu:24.04`, run as `--server --no-gpu --listen 27015` ([replication](replication.md),
[server scaling](simulation.md#server-scaling)). Every nightly and full release pushes it to GHCR as `ghcr.io/vlcekm/meitou-server:<version>` with
`:nightly` or `:latest`. The image has no game files: the build context is the unpacked zip, without NVIDIA's DLSS and NGX libraries, AMD's FidelityFX library
and the world viewer.

## Contract

- **`/kenshi`**: the Kenshi install, mounted read-only (`KENSHI_PATH`). Its `data/mods.cfg` is the server's load order; clients need the same mods ([mod parity](replication.md#mod-parity)).
- **`/data`**: a volume (`MEITOU_DATA_DIR`, the working directory): saves (`save/`), settings, the terrain, foliage and navmesh caches, and the logs in `logs/`
  (`log.txt`, `log_actions.txt`, `log_dialogue.txt`, linked there from next to the executable). The server runs as `ubuntu` (uid 1000): a host folder mounted
  on `/data` must be writable by that uid. The log also goes to standard output (`docker logs`).
- **Port**: `27015/udp` inside the container; publish it as any host port.
- **Arguments** after the image name are added to the fixed ones, e.g. `--player-mode clans`, `--transport tcp` (then publish `27015/tcp`), `--nav-prebake`,
  `--max-players 8`, `--pause-when-empty`.
  [Server rules](replication.md#server-rules) include `--freeze-offline --no-offline-raids --force-camera-leash --motd "Welcome!"`.
  Without `--new-game`, `--load` or `--continue` the entrypoint adds `--continue` when `/data/save` holds a save, else `--new-game`.
- **Environment**: `MEITOU_ADMIN_PASSWORD` (the admin login), `MEITOU_HOST_TOKEN` (a host connection; [host and join](replication.md#host-and-join)).

- **Persistence**: the server autosaves as a single player's game does (`Auto save`, every 10 minutes of unpaused play, `autosave0`-`2`). `docker stop` ends it
  at once on SIGTERM (exit 143) without saving: play since the last save is lost. The host menu's Save saves at any time. A host script saves before a
  stop through the [control channel](agent-playtest.md#4-the-control-channel) (`-e MEITOU_CONTROL_DIR=/data/control`, the command file readable by uid
  1000): `quicksave <name>` replies once queued; the log's `save      /data/save/<name>: ... written` line says it is on disk, and the next start continues it.

**Verified** (2026-12-12, the image built from a linux-x64 publish of master on Docker Desktop, the install mounted read-only, `--player-mode clans`): the
server started a new game and listened; 3 bots (`--connect --bots 3` in a second container through the published UDP port) were seated, 14-16 KB/s each,
0 frames failed; the first autosave came 10 minutes after the start (`/data/save/autosave1`); a new container on the same volume continued it; the logs
were in `/data/logs`. Nothing was written outside `/data` but .NET's diagnostic pipes in `/tmp` and an empty `~/.local/share`.

```
docker run -d --name meitou --restart unless-stopped -p 27015:27015/udp \
  -v /srv/kenshi:/kenshi:ro -v meitou-data:/data -e MEITOU_ADMIN_PASSWORD=... \
  --cpuset-cpus 0-11 --cpus 10 --memory 28g --memory-swap 28g \
  ghcr.io/vlcekm/meitou-server:nightly --player-mode clans
```
