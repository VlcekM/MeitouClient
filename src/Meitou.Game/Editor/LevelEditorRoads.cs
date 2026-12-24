using System.Globalization;
using System.Numerics;
using Meitou.Content;
using Meitou.Data.Fcs;
using Meitou.Data.Textures;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Ground;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Game.Editor;

/// <summary>
/// Host side of the level editor's Navmesh Tools (docs/game/level-editor.md): sector navmesh rebuild, live road and foliage-disc editing
/// (<see cref="RoadDraft"/>), overlay painting/erasing via <see cref="MapPatch"/> on a background task, projecting onto terrain, road-network
/// validation, and saving edited overlay tiles and <c>leveldata.level</c> road records into the chosen mod.
/// </summary>
sealed class LevelEditorRoads(GameHost host, LevelEditorHost editor)
{
    #region Constants and state

    /// <summary>
    /// Prefix of every <see cref="MapKind.Paint"/> patch owned by the level editor's road renderer.
    /// </summary>
    internal const string PatchPrefix = "level-editor/road/";

    /// <summary>
    /// Side of one paint-patch block in overlay pixels (32×32 blocks cover the 8192×8192 world map = at most 1024 patches).
    /// </summary>
    const int BlockSize = 256, BlocksPerSide = RoadBrush.MapSize / BlockSize;

    /// <summary>
    /// Overlay tile size in pixels (1024×1024 per <c>new_overlay.X.Y.png</c> tile, 8×8 tiles).
    /// </summary>
    const int TilePixels = RoadBrush.MapSize / TerrainMaps.OverlayTiles;

    /// <summary>
    /// Undo snapshots of <see cref="WorldLevelData.Level"/> before road edits in this world.
    /// </summary>
    readonly LevelRoadEdits _edits = new();

    /// <summary>
    /// The road network the game booted with, preserved for <see cref="ForNextWorld"/>.
    /// </summary>
    RoadNetwork? _bootRoads;

    /// <summary>
    /// Whether <see cref="_bootRoads"/> was captured.
    /// </summary>
    bool _bootCaptured;

    /// <summary>
    /// Mutable road and foliage-disc draft, loaded on first use.
    /// </summary>
    RoadDraft? _draft;

    /// <summary>
    /// Whether a navmesh sector rebuild triggered by this window is currently running.
    /// </summary>
    volatile bool _rebuilding;

    /// <summary>
    /// Whether a background overlay render/erase job is currently running.
    /// </summary>
    volatile bool _painting;

    /// <summary>
    /// The level data of the running game.
    /// </summary>
    WorldLevelData? Levels => host.SaveLevels;

    /// <summary>
    /// The mutable road draft, loaded lazily from <see cref="Levels"/>.
    /// </summary>
    internal RoadDraft? Draft => _draft ??= Levels is { } levels ? RoadDraft.Load(levels) : null;

    /// <summary>
    /// Whether any road or foliage disc has been edited in this world.
    /// </summary>
    internal bool Edited => !_edits.IsEmpty;

    /// <summary>
    /// Whether any road overlay paint patch exists in the current world.
    /// </summary>
    internal bool OverlayEdited => HasRoadPatches();

    /// <summary>
    /// Whether a navmesh sector rebuild is currently in progress.
    /// </summary>
    internal bool Rebuilding => _rebuilding;

    /// <summary>
    /// Whether an overlay render/erase pass is currently running in the background.
    /// </summary>
    internal bool Painting => _painting;

    /// <summary>
    /// The active mod's name (used when allocating new road ids).
    /// </summary>
    internal string ModName => editor.Mod.Name;

    #endregion

    #region Provenance and committing

    /// <summary>
    /// Layer provenance of <paramref name="road"/> against the chosen mod: Locked if a later layer modified it, Owned if created in this session or
    /// defined by the chosen mod, Modified if changed in this session or by the chosen mod, else None.
    /// </summary>
    internal LevelObjectState Provenance(RoadDraftRoad road)
    {
        if (road.Created) return LevelObjectState.Owned;
        if (Levels is not { } levels) return road.Changed ? LevelObjectState.Modified : LevelObjectState.None;

        var record = levels.Level.Find(road.Id);
        if (record is null) return road.Changed ? LevelObjectState.Modified : LevelObjectState.None;

        int mod = levels.Layers.FindIndex(l => l.Name == editor.Mod.Name);
        if (mod < 0) mod = levels.Layers.Count;

        int defined = LayerOf(record.DefinedBy, levels);
        int last = defined;
        bool modTouched = defined == mod;
        foreach (string by in record.ModifiedBy)
        {
            if (by == LevelEdits.ModName) continue;

            int idx = LayerOf(by, levels);
            if (idx > last) last = idx;
            if (idx == mod) modTouched = true;
        }

        if (last > mod) return LevelObjectState.Locked;
        if (defined == mod) return LevelObjectState.Owned;
        if (road.Changed || modTouched) return LevelObjectState.Modified;
        return LevelObjectState.None;
    }

    /// <summary>
    /// Maps a <see cref="Data.GameRecord.DefinedBy"/> / <see cref="Data.GameRecord.ModifiedBy"/> label back to its index in
    /// <see cref="WorldLevelData.Layers"/> (-1 if not found).
    /// </summary>
    static int LayerOf(string source, WorldLevelData levels)
    {
        if (source == WorldLevelData.LevelFileName) return 0;

        int slash = source.IndexOf('/');
        string layerName = slash > 0 ? source[..slash] : "";
        for (int i = 0; i < levels.Layers.Count; i++)
            if (levels.Layers[i].Name == layerName) return i;

        return -1;
    }

    /// <summary>
    /// Commits every changed/deleted road and changed disc in <see cref="Draft"/> to <see cref="Levels"/>, the navmesh walkability and the running
    /// simulation (<see cref="DebugSetRoads"/>).
    /// </summary>
    internal void Commit()
    {
        if (Levels is not { } levels || _draft is not { } draft) return;

        editor.LevelEditsFollowWorld();
        CaptureBoot();

        foreach (var r in draft.Roads)
            if (r.Changed || r.Created) _edits.RememberRoad(levels, r.Id);
        foreach (string id in draft.DeletedRoadIds) _edits.RememberRoad(levels, id);
        foreach (var d in draft.Discs)
            if (d.Changed) _edits.RememberDisc(levels, d.Slot);

        var file = LevelRoadEdits.FileOf(draft);
        if (file.Records.Count > 0) levels.ApplyLevelEdit(file, LevelEdits.ModName);

        var paths = draft.ToRoadPaths();
        var network = new RoadNetwork(paths);
        if (host.Nav is not null) host.Nav.Walkability.Roads = network;
        host.Session.Enqueue(new DebugSetRoads(paths) { Tick = host.Session.CommandTick });
    }

    /// <summary>
    /// Captures the boot road network before the first edit in the session.
    /// </summary>
    void CaptureBoot()
    {
        if (_bootCaptured) return;

        _bootCaptured = true;
        _bootRoads = host.PopData?.Roads ?? host.Nav?.Walkability.Roads;
    }

    #endregion

    #region Tools: Regenerate, Project, Validate

    /// <summary>
    /// Rebuilds the navmesh zone under the camera's target from scratch, unless a rebuild is already running.
    /// </summary>
    internal void RegenerateSector()
    {
        if (host.Nav is not { } nav)
        {
            host.Player.Notice(Loc.Mark("No navmesh loaded."), true);
            return;
        }

        if (_rebuilding)
        {
            host.Player.Notice(Loc.Mark("Sector rebuild already in progress."));
            return;
        }

        var target = host.Camera.Target;
        var zone = WorldLayout.ZoneOf(target.X, target.Z);
        if (!zone.IsInsideGrid) return;

        _rebuilding = true;
        host.Player.Notice(Loc.Tr("Rebuilding navmesh sector {1}.{2}...", zone.X, zone.Y));
        nav.RebuildZoneFresh(zone).ContinueWith(
            t =>
            {
                _rebuilding = false;
                if (t.IsCompletedSuccessfully)
                    host.Player.Notice(Loc.Tr("Rebuilt sector {1}.{2} ({3} ms).", zone.X, zone.Y, (int)MathF.Round((float)t.Result.Milliseconds)));
                else
                    host.Player.Notice(Loc.Tr("Sector rebuild failed: {1}", t.Exception?.GetBaseException().Message ?? "?"), true);
            },
            TaskScheduler.Default);
    }

    /// <summary>
    /// Projects every road touching a loaded zone onto the active terrain height; commits and notifies the player.
    /// </summary>
    internal void ProjectRoads()
    {
        if (Draft is not { } draft) return;

        var loaded = (host.LocalWorld?.LoadedZones ?? []).ToHashSet();
        if (loaded.Count == 0) loaded.Add(WorldLayout.ZoneOf(host.Camera.Target.X, host.Camera.Target.Z));

        int changed = draft.Project((x, z) => host.ActiveGround(x, z), p => loaded.Contains(WorldLayout.ZoneOf(p.X, p.Z)));
        if (changed > 0) Commit();
        host.Player.Notice(changed > 0 ? Loc.Tr("Projected {1} roads.", changed) : Loc.Mark("No roads needed projecting."));
    }

    /// <summary>
    /// Validates the road network matching the original's <c>FUN_14076fac0</c>, commits any cleaned duplicates/points, focuses the camera on any bad
    /// or partial-duplicate road, and returns the message and road to select.
    /// </summary>
    internal (string Message, RoadDraftRoad? Select) Validate()
    {
        if (Draft is not { } draft) return ("Roads are fine", null);

        var result = draft.Validate();
        if (result.ErasedDuplicates > 0 || result.RemovedZeroLengthPoints > 0) Commit();

        string message = "";
        if (result.ErasedDuplicates > 0) message += $"Erased {result.ErasedDuplicates} duplicated roads\n";
        if (result.RemovedZeroLengthPoints > 0) message += $" Removed {result.RemovedZeroLengthPoints} zero length roads\n";

        RoadDraftRoad? select = null;
        if (result.BadSections > 0 && result.BadRoad is { } bad)
        {
            message += $"Error: Road network not fully connected.\nDetected {result.BadSections} bad sections.\nMoving to an invalid section...";
            select = bad;
            host.Player.FocusPosition(RoadDraft.PointAt(bad, 0.5f));
        }
        else if (result.PartialDuplicate is { } partial)
        {
            message += "Warning: Partial road match - possibly duplicate.\nMoving to relevant section...";
            select = partial;
            host.Player.FocusPosition(RoadDraft.PointAt(partial, 0.1f));
        }
        else if (message.Length == 0)
        {
            message = "Roads are fine";
        }

        return (message, select);
    }

    #endregion

    #region Overlay rendering and saving

    /// <summary>
    /// Paints or erases <paramref name="roads"/> and <paramref name="discs"/> onto the world's overlay alpha channel on a background task, emitting
    /// <see cref="SetMapPatch"/> commands for each modified 256×256 block so terrain, foliage, navmesh and game saves follow live on both backends.
    /// </summary>
    internal void RenderOverlay(IReadOnlyList<RoadDraftRoad> roads, IReadOnlyList<RoadDraftDisc> discs, bool allTiles, bool erase)
    {
        if (_painting)
        {
            host.Player.Notice(Loc.Mark("Road overlay update already running."));
            return;
        }

        if (roads.Count == 0 && discs.Count == 0)
        {
            host.Player.Notice(Loc.Mark("Nothing selected to render."));
            return;
        }

        // Snapshot geometry so the background task never races with live UI edits.
        var roadCopies = roads.Select(CloneRoad).ToList();
        var discCopies = discs.Where(d => d.Radius > 0).Select(d => new RoadDraftDisc(d.Slot, d.Position, d.Radius)).ToList();
        var allowedTiles = allTiles ? null : LoadedOverlayTiles();
        var existingPaint = TerrainEditLayer.Shared.Maps.Paint;
        var install = host.Install;

        _painting = true;
        host.Player.Notice(erase ? Loc.Mark("Erasing road overlay...") : Loc.Mark("Rendering road overlay..."));

        Task.Run(() =>
        {
            try
            {
                var patches = BuildPatches(install, existingPaint, roadCopies, discCopies, allowedTiles, erase);
                long tick = host.Session.CommandTick;
                foreach (var patch in patches)
                    host.Session.Enqueue(new SetMapPatch(patch) { Tick = tick });

                host.Player.Notice(patches.Count > 0
                    ? (erase ? Loc.Tr("Erased overlay ({1} blocks).", patches.Count) : Loc.Tr("Rendered overlay ({1} blocks).", patches.Count))
                    : Loc.Mark("No overlay pixels changed."));
            }
            catch (Exception e)
            {
                host.Player.Notice(Loc.Tr("Overlay update failed: {1}", e.Message), true);
            }
            finally
            {
                _painting = false;
            }
        });
    }

    /// <summary>
    /// Computes the set of 8×8 overlay tiles touched by currently loaded zones (or the camera's zone if none).
    /// </summary>
    HashSet<(int X, int Z)> LoadedOverlayTiles()
    {
        int zonesPerTile = WorldLayout.ZoneCount / TerrainMaps.OverlayTiles;
        var tiles = new HashSet<(int X, int Z)>();
        foreach (var z in host.LocalWorld?.LoadedZones ?? [])
            tiles.Add((Math.Clamp(z.X / zonesPerTile, 0, TerrainMaps.OverlayTiles - 1), Math.Clamp(z.Y / zonesPerTile, 0, TerrainMaps.OverlayTiles - 1)));

        if (tiles.Count == 0)
        {
            var cz = WorldLayout.ZoneOf(host.Camera.Target.X, host.Camera.Target.Z);
            tiles.Add((Math.Clamp(cz.X / zonesPerTile, 0, TerrainMaps.OverlayTiles - 1), Math.Clamp(cz.Y / zonesPerTile, 0, TerrainMaps.OverlayTiles - 1)));
        }

        return tiles;
    }

    /// <summary>
    /// Rasterises <paramref name="roads"/> and <paramref name="discs"/> per 256×256 block and returns every <see cref="MapPatch"/> whose pixels
    /// changed.
    /// </summary>
    static List<MapPatch> BuildPatches(GameInstall install, MapPatches existingPaint, List<RoadDraftRoad> roads, List<RoadDraftDisc> discs,
        HashSet<(int X, int Z)>? allowedTiles, bool erase)
    {
        var touchedBlocks = FindTouchedBlocks(roads, discs, allowedTiles);
        if (touchedBlocks.Count == 0) return [];

        var byTile = touchedBlocks.GroupBy(b => (b.Bx * BlockSize / TilePixels, b.Bz * BlockSize / TilePixels));
        var patches = new List<MapPatch>();
        var alpha = new byte[BlockSize * BlockSize];
        var baseAlpha = new byte[BlockSize * BlockSize];
        var samples = new uint[BlockSize * BlockSize];
        var owned = new bool[BlockSize * BlockSize];

        foreach (var group in byTile)
        {
            var (tx, tz) = group.Key;
            var tile = LoadBaseTile(install, tx, tz);
            int tileCol0 = tx * TilePixels, tileRow0 = tz * TilePixels;

            foreach (var (bx, bz) in group)
            {
                int col0 = bx * BlockSize, row0 = bz * BlockSize;
                string patchId = PatchId(bx, bz);
                var prevPatch = existingPaint.Find(patchId);

                // Initialise alpha from current painted state (base tile overridden by active paint patches).
                for (int r = 0; r < BlockSize; r++)
                {
                    int globalRow = row0 + r;
                    int tileRow = globalRow - tileRow0;
                    for (int c = 0; c < BlockSize; c++)
                    {
                        int globalCol = col0 + c;
                        int tileCol = globalCol - tileCol0;
                        int idx = r * BlockSize + c;
                        uint baseSample = SampleTile(tile, tileCol, tileRow);
                        baseAlpha[idx] = (byte)(baseSample >> 24);
                        uint current = existingPaint.TryGet(globalCol, globalRow, out uint patched) ? patched : baseSample;
                        samples[idx] = current;
                        alpha[idx] = (byte)(current >> 24);
                    }
                }

                bool painted = false;
                foreach (var road in roads)
                    if (RoadBrush.PaintRoad(road, col0, row0, BlockSize, BlockSize, alpha, erase)) painted = true;
                foreach (var disc in discs)
                    if (RoadBrush.PaintDisc(disc, col0, row0, BlockSize, BlockSize, alpha, erase)) painted = true;

                if (!painted) continue;

                bool anyOwned = false;
                for (int r = 0; r < BlockSize; r++)
                {
                    int globalRow = row0 + r;
                    for (int c = 0; c < BlockSize; c++)
                    {
                        int globalCol = col0 + c;
                        int idx = r * BlockSize + c;
                        byte a = alpha[idx];
                        bool wasOwned = prevPatch is not null && prevPatch.TryGet(globalCol, globalRow, out _);
                        bool differs = a != baseAlpha[idx];
                        owned[idx] = differs || wasOwned;
                        if (owned[idx]) anyOwned = true;
                        samples[idx] = (samples[idx] & 0x00FFFFFFu) | ((uint)a << 24);
                    }
                }

                if (anyOwned)
                    patches.Add(new MapPatch(MapKind.Paint, patchId, col0, row0, BlockSize, BlockSize, samples, owned));
            }
        }

        return patches;
    }

    /// <summary>
    /// Collects every 256×256 block whose pixel bounding box overlaps any road segment or disc (filtered to <paramref name="allowedTiles"/> when set).
    /// </summary>
    static HashSet<(int Bx, int Bz)> FindTouchedBlocks(List<RoadDraftRoad> roads, List<RoadDraftDisc> discs,
        HashSet<(int X, int Z)>? allowedTiles)
    {
        var blocks = new HashSet<(int Bx, int Bz)>();

        void AddBounds(float minX, float minZ, float maxX, float maxZ)
        {
            int c0 = Math.Clamp((int)MathF.Floor((minX + WorldLayout.HalfWorldSize) / RoadBrush.PixelSize), 0, RoadBrush.MapSize - 1);
            int c1 = Math.Clamp((int)MathF.Floor((maxX + WorldLayout.HalfWorldSize) / RoadBrush.PixelSize), 0, RoadBrush.MapSize - 1);
            int r0 = Math.Clamp((int)MathF.Floor((minZ + WorldLayout.HalfWorldSize) / RoadBrush.PixelSize), 0, RoadBrush.MapSize - 1);
            int r1 = Math.Clamp((int)MathF.Floor((maxZ + WorldLayout.HalfWorldSize) / RoadBrush.PixelSize), 0, RoadBrush.MapSize - 1);

            for (int bz = r0 / BlockSize; bz <= r1 / BlockSize; bz++)
            {
                int tz = bz * BlockSize / TilePixels;
                for (int bx = c0 / BlockSize; bx <= c1 / BlockSize; bx++)
                {
                    int tx = bx * BlockSize / TilePixels;
                    if (allowedTiles is not null && !allowedTiles.Contains((tx, tz))) continue;

                    blocks.Add((bx, bz));
                }
            }
        }

        foreach (var road in roads)
        {
            float pad = road.Width + RoadBrush.PixelSize * 4;
            for (int i = 0; i + 1 < road.Points.Count; i++)
            {
                var a = road.Points[i];
                var b = road.Points[i + 1];
                AddBounds(MathF.Min(a.X, b.X) - pad, MathF.Min(a.Z, b.Z) - pad, MathF.Max(a.X, b.X) + pad, MathF.Max(a.Z, b.Z) + pad);
            }
        }

        foreach (var disc in discs)
        {
            float pad = disc.Radius + RoadBrush.PixelSize * 2;
            AddBounds(disc.Position.X - pad, disc.Position.Z - pad, disc.Position.X + pad, disc.Position.Z + pad);
        }

        return blocks;
    }

    /// <summary>
    /// Writes every overlay tile touched by a road editor paint patch into <c>&lt;modFolder&gt;/newland/land/overlaymaps/new_overlay.X.Y.png</c>.
    /// Returns how many tiles were written.
    /// </summary>
    internal int SaveOverlayTiles(string modFolder)
    {
        var paint = TerrainEditLayer.Shared.Maps.Paint;
        var touchedTiles = new HashSet<(int X, int Z)>();
        foreach (var patch in paint.All)
        {
            if (!patch.Id.StartsWith(PatchPrefix, StringComparison.Ordinal)) continue;

            int tx0 = Math.Clamp(patch.Column0 / TilePixels, 0, TerrainMaps.OverlayTiles - 1);
            int tx1 = Math.Clamp((patch.Column0 + patch.Columns - 1) / TilePixels, 0, TerrainMaps.OverlayTiles - 1);
            int tz0 = Math.Clamp(patch.Row0 / TilePixels, 0, TerrainMaps.OverlayTiles - 1);
            int tz1 = Math.Clamp((patch.Row0 + patch.Rows - 1) / TilePixels, 0, TerrainMaps.OverlayTiles - 1);
            for (int tz = tz0; tz <= tz1; tz++)
                for (int tx = tx0; tx <= tx1; tx++)
                    touchedTiles.Add((tx, tz));
        }

        if (touchedTiles.Count == 0) return 0;

        string dir = Path.Combine(modFolder, "newland", "land", "overlaymaps");
        Directory.CreateDirectory(dir);
        foreach (var (tx, tz) in touchedTiles)
        {
            var rgba = CompositeTile(host.Install, paint, tx, tz);
            string outPath = Path.Combine(dir, $"{TerrainMaps.OverlayKind}.{tx}.{tz}.png");
            PngWriter.Write(outPath, TilePixels, TilePixels, rgba);
        }

        return touchedTiles.Count;
    }

    /// <summary>
    /// Composites active paint patches onto overlay tile (<paramref name="tx"/>, <paramref name="tz"/>) as 8-bit RGBA pixels.
    /// </summary>
    static byte[] CompositeTile(GameInstall install, MapPatches paint, int tx, int tz)
    {
        var tile = LoadBaseTile(install, tx, tz);
        var rgba = new byte[TilePixels * TilePixels * 4];
        int col0 = tx * TilePixels, row0 = tz * TilePixels;

        for (int r = 0; r < TilePixels; r++)
        {
            int globalRow = row0 + r;
            for (int c = 0; c < TilePixels; c++)
            {
                uint sample = paint.TryGet(col0 + c, globalRow, out uint patched) ? patched : SampleTile(tile, c, r);
                int off = (r * TilePixels + c) * 4;
                rgba[off] = (byte)sample;
                rgba[off + 1] = (byte)(sample >> 8);
                rgba[off + 2] = (byte)(sample >> 16);
                rgba[off + 3] = (byte)(sample >> 24);
            }
        }

        return rgba;
    }

    /// <summary>
    /// Loads a base overlay tile as an <see cref="RgbaImage"/>; null when missing.
    /// </summary>
    static RgbaImage? LoadBaseTile(GameInstall install, int tx, int tz)
    {
        string path = TerrainMaps.OverlayTile(install, TerrainMaps.OverlayKind, tx, tz);
        return File.Exists(path) ? TextureLoader.LoadImage(File.ReadAllBytes(path)) : null;
    }

    /// <summary>
    /// Samples one pixel of <paramref name="tile"/> (scaling if the tile's resolution differs from <see cref="TilePixels"/>) as little-endian RGBA.
    /// </summary>
    static uint SampleTile(RgbaImage? tile, int c, int r)
    {
        if (tile is null || tile.Width <= 0 || tile.Height <= 0) return 0;

        int sx = tile.Width == TilePixels ? c : Math.Clamp(c * tile.Width / TilePixels, 0, tile.Width - 1);
        int sy = tile.Height == TilePixels ? r : Math.Clamp(r * tile.Height / TilePixels, 0, tile.Height - 1);
        int off = (sy * tile.Width + sx) * 4;
        var p = tile.Pixels;
        return (uint)p[off] | ((uint)p[off + 1] << 8) | ((uint)p[off + 2] << 16) | ((uint)p[off + 3] << 24);
    }

    /// <summary>
    /// Whether any paint patch owned by the road editor is currently active.
    /// </summary>
    static bool HasRoadPatches()
    {
        foreach (var patch in TerrainEditLayer.Shared.Maps.Paint.All)
            if (patch.Id.StartsWith(PatchPrefix, StringComparison.Ordinal)) return true;

        return false;
    }

    /// <summary>
    /// Patch id for block (<paramref name="bx"/>, <paramref name="bz"/>).
    /// </summary>
    static string PatchId(int bx, int bz) => string.Create(CultureInfo.InvariantCulture, $"{PatchPrefix}{bx}.{bz}");

    /// <summary>
    /// Shallow geometry copy of a road for background rasterisation.
    /// </summary>
    static RoadDraftRoad CloneRoad(RoadDraftRoad r)
    {
        var j = new RoadDraftJunction(0);
        var copy = new RoadDraftRoad { Id = r.Id, Width = r.Width, Weight = r.Weight, Hidden = r.Hidden, Start = j, End = j };
        copy.Points.AddRange(r.Points);
        return copy;
    }

    #endregion

    #region Saving and world change

    /// <summary>
    /// Writes edited roads and foliage discs into <paramref name="file"/> (called alongside <see cref="LevelTownEdits.PutInto"/>).
    /// </summary>
    internal void PutInto(FcsFile file)
    {
        if (_draft is { } draft) LevelRoadEdits.PutInto(file, draft);
    }

    /// <summary>
    /// The population data of the next world: the boot roads with any road edits from <paramref name="files"/> applied.
    /// </summary>
    internal PopulationData ForNextWorld(PopulationData data, IReadOnlyDictionary<string, byte[]>? files)
    {
        var saved = files?.GetValueOrDefault(LevelEditorTowns.FileName);
        var roadFile = saved is not null ? LevelRoadEdits.ReadRoadFile(saved) : null;
        if (roadFile is null) return _bootCaptured ? data.WithRoads(_bootRoads) : data;
        if (Levels is not { } levels) return data;

        // Build the next world's road network on a temporary level copy (without mutating the running world's levels).
        var temp = new WorldLevelData();
        var baseCopy = new FcsFile { FileType = FcsFileType.V15 };
        foreach (var record in levels.Level.OfType(FcsRecordType.Road))
            baseCopy.Records.Add(record.ToFcsRecord());
        if (levels.Level.Find(WorldLevelData.RoadListId) is { } list)
            baseCopy.Records.Add(list.ToFcsRecord());
        temp.ApplyLevelEdit(baseCopy, "");
        if (!_edits.IsEmpty) _edits.RevertInto(temp);

        temp.ApplyLevelEdit(roadFile, LevelEdits.ModName);
        return data.WithRoads(new RoadNetwork(temp.Roads()));
    }

    /// <summary>
    /// Another world came: reverts the old world's road edits from <see cref="Levels"/>, replays <paramref name="saved"/> if present, and resets the
    /// live draft and navmesh roads.
    /// </summary>
    internal void FollowWorld(byte[]? saved)
    {
        _draft = null;
        if (Levels is not { } levels) return;

        bool hadEdits = !_edits.IsEmpty;
        if (hadEdits) _edits.Revert(levels);

        if (saved is not null && LevelRoadEdits.ReadRoadFile(saved) is { } roadFile)
        {
            CaptureBoot();
            RememberFile(levels, roadFile);
            levels.ApplyLevelEdit(roadFile, LevelEdits.ModName);
            var draft = RoadDraft.Load(levels);
            MarkReplayed(draft, roadFile);
            _draft = draft;
            var network = new RoadNetwork(draft.ToRoadPaths());
            if (host.Nav is not null) host.Nav.Walkability.Roads = network;
            Console.WriteLine($"level     replayed road edits from the save ({roadFile.Records.Count} record(s))");
            return;
        }

        if (hadEdits && host.Nav is not null)
            host.Nav.Walkability.Roads = _bootRoads ?? new RoadNetwork(levels.Roads());
    }

    /// <summary>
    /// Records pre-edit undo snapshots for every road and disc entry contained in <paramref name="roadFile"/>.
    /// </summary>
    void RememberFile(WorldLevelData levels, FcsFile roadFile)
    {
        foreach (var r in roadFile.Records)
        {
            if (r.Type == (int)FcsRecordType.Road) _edits.RememberRoad(levels, r.StringId);
            else if (r.StringId == WorldLevelData.RoadListId)
                foreach (var inst in r.Instances) _edits.RememberRoad(levels, inst.Id);
            else if (r.StringId == WorldLevelData.RoadFoliageId)
                foreach (var inst in r.Instances)
                    if (int.TryParse(inst.Id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int slot))
                        _edits.RememberDisc(levels, slot);
        }
    }

    /// <summary>
    /// Marks every road, deleted road and foliage disc present in <paramref name="roadFile"/> as changed in <paramref name="draft"/> so subsequent
    /// saves and SAVE MOD retain them.
    /// </summary>
    static void MarkReplayed(RoadDraft draft, FcsFile roadFile)
    {
        var roadById = draft.Roads.ToDictionary(r => r.Id, StringComparer.Ordinal);
        foreach (var r in roadFile.Records)
        {
            if (r.Type == (int)FcsRecordType.Road && roadById.TryGetValue(r.StringId, out var road))
                road.Changed = true;
            else if (r.StringId == WorldLevelData.RoadListId)
            {
                foreach (var inst in r.Instances)
                    if (inst.Target.Length == 0) draft.DeletedRoadIds.Add(inst.Id);
            }
            else if (r.StringId == WorldLevelData.RoadFoliageId)
            {
                foreach (var inst in r.Instances)
                {
                    if (int.TryParse(inst.Id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int slot) && slot < draft.Discs.Count)
                        draft.Discs[slot].Changed = true;
                }
            }
        }
    }

    #endregion
}
