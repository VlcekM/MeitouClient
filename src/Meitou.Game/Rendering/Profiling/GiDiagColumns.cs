namespace Meitou.Game.Rendering.Profiling;

/// <summary>
/// The numeric columns of gi-diag.csv (<see cref="GiDiagnostics"/>), in their order; a column's CSV name is its name in snake case. Times are ms
/// (cpu_*: the render thread's stopwatch; gpu_*: Vulkan timestamp spans). An empty cell is a time not measured (its part did not run, or its GPU
/// timestamps never came back) or a count of zero. A terrain column ending in Fine, Mid or Coarse is per grid (<see cref="GiDiagnostics.Grid"/>).
/// </summary>
enum GiDiag
{
    /// <summary>
    /// The drawn camera's yaw in degrees, 0 to 360 (WorldCamera.Yaw).
    /// </summary>
    YawDeg,

    /// <summary>
    /// The eye's world position.
    /// </summary>
    EyeX,

    /// <summary>
    /// See <see cref="EyeX"/>.
    /// </summary>
    EyeY,

    /// <summary>
    /// See <see cref="EyeX"/>.
    /// </summary>
    EyeZ,

    /// <summary>
    /// The traced scene's commit cell (GiScene.EpochSize cubes).
    /// </summary>
    CellX,

    /// <summary>
    /// See <see cref="CellX"/>.
    /// </summary>
    CellY,

    /// <summary>
    /// See <see cref="CellX"/>.
    /// </summary>
    CellZ,

    /// <summary>
    /// 1 when the traced scene committed this frame.
    /// </summary>
    Commit,

    /// <summary>
    /// 1 when the traced scene's origin moved this frame.
    /// </summary>
    OriginShift,

    /// <summary>
    /// The traced scene's origin.
    /// </summary>
    OriginX,

    /// <summary>
    /// See <see cref="OriginX"/>.
    /// </summary>
    OriginY,

    /// <summary>
    /// See <see cref="OriginX"/>.
    /// </summary>
    OriginZ,

    /// <summary>
    /// The profiler's gi stage, render thread (as frames.csv's cpu_gi).
    /// </summary>
    CpuGi,

    /// <summary>
    /// The profiler's lamp-shadows stage, render thread.
    /// </summary>
    CpuLampShadows,

    /// <summary>
    /// The profiler's gi stage, GPU (as frames.csv's gpu_gi).
    /// </summary>
    GpuGi,

    /// <summary>
    /// The profiler's lamp-shadows stage, GPU.
    /// </summary>
    GpuLampShadows,

    /// <summary>
    /// The lamps' update before the traced scene.
    /// </summary>
    CpuLamps,

    /// <summary>
    /// The traced scene's whole update (GiScene.Update).
    /// </summary>
    CpuGiScene,

    /// <summary>
    /// The lamps' visibility cache (LampTiles.Fill).
    /// </summary>
    CpuLampTiles,

    /// <summary>
    /// The traced sun's volume.
    /// </summary>
    CpuSunVolume,

    /// <summary>
    /// The probes' trace and blend recording.
    /// </summary>
    CpuProbes,

    /// <summary>
    /// Metal's probe GI update (its scene and probes together).
    /// </summary>
    CpuMetalGi,

    /// <summary>
    /// The traced sun's rays and its pass over the scene.
    /// </summary>
    CpuTracedSun,

    /// <summary>
    /// The GI resolve with the radiance cache.
    /// </summary>
    CpuGiResolve,

    /// <summary>
    /// The lamps' traced shadow pass.
    /// </summary>
    CpuLampShadowPass,

    /// <summary>
    /// The characters' traced occlusion pass.
    /// </summary>
    CpuCharacterOcclusion,

    /// <summary>
    /// The reflections.
    /// </summary>
    CpuReflections,

    /// <summary>
    /// GiScene.Update's step: the meshes' compacted copies.
    /// </summary>
    CpuCompact,

    /// <summary>
    /// GiScene.Update's step: the terrain grids.
    /// </summary>
    CpuTerrain,

    /// <summary>
    /// GiScene.Update's step: the objects within the probes' range.
    /// </summary>
    CpuObjects,

    /// <summary>
    /// GiScene.Update's step: the foliage block.
    /// </summary>
    CpuFoliage,

    /// <summary>
    /// GiScene.Update's step: the objects past the probes' range.
    /// </summary>
    CpuFarObjects,

    /// <summary>
    /// GiScene.Update's step: the compacted-size queries and the casters' cells.
    /// </summary>
    CpuBlasQueries,

    /// <summary>
    /// GiScene.Update's step: the traced grass.
    /// </summary>
    CpuGrass,

    /// <summary>
    /// GiScene.Update's step: the traced characters.
    /// </summary>
    CpuCharacters,

    /// <summary>
    /// GiScene.Update's step: eviction and the top level.
    /// </summary>
    CpuTop,

    /// <summary>
    /// GiScene.Update's step: the records' upload and the list's close.
    /// </summary>
    CpuRecords,

    /// <summary>
    /// Starting the terrain grids' samplings (the first window waits for its own).
    /// </summary>
    CpuTerrainRequest,

    /// <summary>
    /// Installing finished samplings: uploads, builds and drops.
    /// </summary>
    CpuTerrainInstall,

    /// <summary>
    /// The installed samplings' time on their worker.
    /// </summary>
    TerrainSampleMs,

    /// <summary>
    /// Tiles asked of a sampling started this frame, fine grid.
    /// </summary>
    TerrainRequestedFine,

    /// <summary>
    /// See <see cref="TerrainRequestedFine"/>, middle grid.
    /// </summary>
    TerrainRequestedMid,

    /// <summary>
    /// See <see cref="TerrainRequestedFine"/>, coarse grid.
    /// </summary>
    TerrainRequestedCoarse,

    /// <summary>
    /// Tiles of the sampling installed this frame, fine grid.
    /// </summary>
    TerrainSampledFine,

    /// <summary>
    /// See <see cref="TerrainSampledFine"/>, middle grid.
    /// </summary>
    TerrainSampledMid,

    /// <summary>
    /// See <see cref="TerrainSampledFine"/>, coarse grid.
    /// </summary>
    TerrainSampledCoarse,

    /// <summary>
    /// Tiles uploaded and built (their heights changed or they are new), fine grid.
    /// </summary>
    TerrainBuiltFine,

    /// <summary>
    /// See <see cref="TerrainBuiltFine"/>, middle grid.
    /// </summary>
    TerrainBuiltMid,

    /// <summary>
    /// See <see cref="TerrainBuiltFine"/>, coarse grid.
    /// </summary>
    TerrainBuiltCoarse,

    /// <summary>
    /// Tiles replaced by their compacted copy, fine grid.
    /// </summary>
    TerrainCompactedFine,

    /// <summary>
    /// See <see cref="TerrainCompactedFine"/>, middle grid.
    /// </summary>
    TerrainCompactedMid,

    /// <summary>
    /// See <see cref="TerrainCompactedFine"/>, coarse grid.
    /// </summary>
    TerrainCompactedCoarse,

    /// <summary>
    /// Tiles dropped outside the installed window, fine grid.
    /// </summary>
    TerrainDroppedFine,

    /// <summary>
    /// See <see cref="TerrainDroppedFine"/>, middle grid.
    /// </summary>
    TerrainDroppedMid,

    /// <summary>
    /// See <see cref="TerrainDroppedFine"/>, coarse grid.
    /// </summary>
    TerrainDroppedCoarse,

    /// <summary>
    /// The built tiles' vertex uploads, KB.
    /// </summary>
    TerrainUploadKb,

    /// <summary>
    /// Gathering the foliage block again (FoliageRenderer's scan and the block's fill).
    /// </summary>
    CpuFoliageGather,

    /// <summary>
    /// The foliage block's instances.
    /// </summary>
    FoliageInstances,

    /// <summary>
    /// The large foliage a gathering found.
    /// </summary>
    FoliageCandidates,

    /// <summary>
    /// The small foliage a gathering found (traced sun and lamps only).
    /// </summary>
    FoliageSmallCandidates,

    /// <summary>
    /// Foliage mesh structures built this frame.
    /// </summary>
    FoliageNewMeshes,

    /// <summary>
    /// Object mesh structures built this frame.
    /// </summary>
    ObjectNewMeshes,

    /// <summary>
    /// Object and foliage structures replaced by their compacted copy.
    /// </summary>
    MeshCompacted,

    /// <summary>
    /// What those copies saved, KB.
    /// </summary>
    MeshCompactedKb,

    /// <summary>
    /// The object and foliage structures held.
    /// </summary>
    MeshStructures,

    /// <summary>
    /// The scene's geometry records.
    /// </summary>
    SceneRecords,

    /// <summary>
    /// The top level's instances.
    /// </summary>
    TopInstances,

    /// <summary>
    /// Instances that differ from the top level's last build (empty when their count differs).
    /// </summary>
    TopChanged,

    /// <summary>
    /// The top level's refits since its last build, before this frame.
    /// </summary>
    TopRefits,

    /// <summary>
    /// The traced grass's gathering cell (TracedGrass.GridSnap squares).
    /// </summary>
    GrassCellX,

    /// <summary>
    /// See <see cref="GrassCellX"/>.
    /// </summary>
    GrassCellZ,

    /// <summary>
    /// The grass patches gathered near the eye.
    /// </summary>
    GrassPatches,

    /// <summary>
    /// The grass patches traced.
    /// </summary>
    GrassShown,

    /// <summary>
    /// Grass patch structures built this frame.
    /// </summary>
    GrassBuilds,

    /// <summary>
    /// Their triangles.
    /// </summary>
    GrassBuildTriangles,

    /// <summary>
    /// Grass structures replaced by their compacted copy.
    /// </summary>
    GrassCompacted,

    /// <summary>
    /// Grass structures dropped.
    /// </summary>
    GrassDropped,

    /// <summary>
    /// 1 when the grass took the sway-only path.
    /// </summary>
    GrassFast,

    /// <summary>
    /// Grass patches swayed and refitted.
    /// </summary>
    GrassSwayed,

    /// <summary>
    /// Their triangles.
    /// </summary>
    GrassSwayTriangles,

    /// <summary>
    /// The characters in the traced scene.
    /// </summary>
    CharactersShown,

    /// <summary>
    /// The traced scene's whole update.
    /// </summary>
    GpuGiScene,

    /// <summary>
    /// The lamps' visibility cache.
    /// </summary>
    GpuLampTiles,

    /// <summary>
    /// The traced sun's volume.
    /// </summary>
    GpuSunVolume,

    /// <summary>
    /// The probes' barrier, trace and blend.
    /// </summary>
    GpuProbes,

    /// <summary>
    /// The full barrier that opens the scene's list.
    /// </summary>
    GpuSceneBarrier,

    /// <summary>
    /// The scene's step: the meshes' compacted copies.
    /// </summary>
    GpuStepCompact,

    /// <summary>
    /// The scene's step: the terrain grids (their builds, copies and queries).
    /// </summary>
    GpuStepTerrain,

    /// <summary>
    /// The scene's step: the near objects' structure builds.
    /// </summary>
    GpuStepObjects,

    /// <summary>
    /// The scene's step: the foliage's structure builds.
    /// </summary>
    GpuStepFoliage,

    /// <summary>
    /// The scene's step: the far objects' structure builds.
    /// </summary>
    GpuStepFarObjects,

    /// <summary>
    /// The scene's step: the compacted-size queries.
    /// </summary>
    GpuStepBlasQueries,

    /// <summary>
    /// The scene's step: the grass (expansions, builds, copies, refits, its map).
    /// </summary>
    GpuStepGrass,

    /// <summary>
    /// The scene's step: the characters' skinning and refits.
    /// </summary>
    GpuStepCharacters,

    /// <summary>
    /// The barrier before the top level.
    /// </summary>
    GpuTopBarrier,

    /// <summary>
    /// The top level's build or refit.
    /// </summary>
    GpuTopBuild,

    /// <summary>
    /// The barrier that closes the scene's list.
    /// </summary>
    GpuSceneClose,

    /// <summary>
    /// The terrain's barrier before its tile builds.
    /// </summary>
    GpuTerrainBarrier,

    /// <summary>
    /// The terrain's tile builds.
    /// </summary>
    GpuTerrainBuild,

    /// <summary>
    /// The terrain's compacted copies.
    /// </summary>
    GpuTerrainCopy,

    /// <summary>
    /// The grass's compacted copies.
    /// </summary>
    GpuGrassCopy,

    /// <summary>
    /// The grass's barrier and refits.
    /// </summary>
    GpuGrassRefit,

    /// <summary>
    /// The grass map.
    /// </summary>
    GpuGrassMap,

    /// <summary>
    /// The probes' opening barrier (it waits for the scene's builds).
    /// </summary>
    GpuProbesBarrier,

    /// <summary>
    /// The probes' invalidation, offsets and trace.
    /// </summary>
    GpuProbesTrace,

    /// <summary>
    /// The probes' relocation and blend.
    /// </summary>
    GpuProbesBlend,

    /// <summary>
    /// The traced sun's rays.
    /// </summary>
    GpuTracedSunTrace,

    /// <summary>
    /// The traced sun's penumbra filter.
    /// </summary>
    GpuTracedSunFilter,

    /// <summary>
    /// The radiance cache's passes.
    /// </summary>
    GpuGiCache,

    /// <summary>
    /// The radiance cache's trace.
    /// </summary>
    GpuGiCacheTrace,

    /// <summary>
    /// The GI resolve and its upsample.
    /// </summary>
    GpuGiResolve,

    /// <summary>
    /// The reflections.
    /// </summary>
    GpuReflections,

    /// <summary>
    /// The number of columns.
    /// </summary>
    Count,
}

/// <summary>
/// The text columns of gi-diag.csv, after the numeric ones: why something happened this frame (empty: it did not). Several in one frame are joined
/// by '+'.
/// </summary>
enum GiDiagText
{
    /// <summary>
    /// Why the fine grid started a sampling: first, moved (its window), fine (the streamed heights), hole (the finer grid's square), version (a
    /// terrain patch).
    /// </summary>
    TerrainRequestFine,

    /// <summary>
    /// See <see cref="TerrainRequestFine"/>, middle grid.
    /// </summary>
    TerrainRequestMid,

    /// <summary>
    /// See <see cref="TerrainRequestFine"/>, coarse grid.
    /// </summary>
    TerrainRequestCoarse,

    /// <summary>
    /// Why the fine grid installed a sampling: commit (the scene's), wait (it waited its most), empty (no tiles held), first (the first window).
    /// </summary>
    TerrainInstallFine,

    /// <summary>
    /// See <see cref="TerrainInstallFine"/>, middle grid.
    /// </summary>
    TerrainInstallMid,

    /// <summary>
    /// See <see cref="TerrainInstallFine"/>, coarse grid.
    /// </summary>
    TerrainInstallCoarse,

    /// <summary>
    /// Why the foliage block was gathered again (GiScene.FoliageStaleReason).
    /// </summary>
    FoliageStale,

    /// <summary>
    /// What the top level did: reuse, refit or rebuild.
    /// </summary>
    TopMode,

    /// <summary>
    /// Why it was built rather than reused or refitted.
    /// </summary>
    TopReason,

    /// <summary>
    /// Why the grass patches were gathered again: first, rising, cell, range, stamp.
    /// </summary>
    GrassGather,

    /// <summary>
    /// How the grass map was made again: full or incremental.
    /// </summary>
    GrassMap,

    /// <summary>
    /// The number of text columns.
    /// </summary>
    Count,
}
