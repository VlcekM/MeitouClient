using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;

return args switch
{
    ["formats"] => WithInstall(Formats),
    ["fcs", var path] => Fcs(path),
    ["load"] => WithInstall(Load),
    ["armour", var armourName] => WithInstall(i => Armour(i, armourName)),
    ["meshes"] => WithInstall(MeshSurvey.Run),
    ["skeletons"] => WithInstall(SkeletonSurvey.Run),
    ["materials"] => WithInstall(MaterialSurvey.Run),
    ["fcs-types"] => WithInstall(FcsTypeMatcher.Run),
    ["fcs-records", var type] => WithInstall(i => FcsRecordDump.Run(i, int.Parse(type), 3)),
    ["world"] => WithInstall(WorldSurvey.Run),
    ["particles"] => WithInstall(i => ParticleSurvey.Run(i, effects: false)),
    ["particles", "effects"] => WithInstall(i => ParticleSurvey.Run(i, effects: true)),
    ["particles", "weathers"] => WithInstall(i => ParticleSurvey.Run(i, effects: false, weathers: true)),
    ["particles", "warmup", .. var warmupNames] => WithInstall(i => ParticleWarmup.Run(i, warmupNames)),
    ["record", var recordName, .. var recordArgs] => WithInstall(i => RecordDump.Run(i, recordName, recordArgs)),
    ["biomes"] => WithInstall(BiomeSurvey.Run),
    ["items"] => WithInstall(ItemSurvey.Run),
    ["specs"] => WithInstall(SpecSurvey.Run),
    ["characters", .. var charArgs] => WithInstall(i => CharacterSurvey.Run(i, charArgs)),
    ["navmesh", .. var navArgs] => WithInstall(i => NavmeshTool.Run(i, navArgs)),
    ["weather", .. var weatherArgs] => WithInstall(i => WeatherTool.Run(i, weatherArgs)),
    ["audio", .. var audioArgs] => WithInstall(i => AudioTool.Run(i, audioArgs)),
    ["image-diff", var a, var b] =>ImageDiff.Run(a, b, null),
    ["image-diff", var a, var b, var d] => ImageDiff.Run(a, b, d),
    ["mod-check", .. var checkArgs] => WithInstall(i => ModCheck.Run(i, checkArgs)),
    ["probe", .. var probeArgs] => WithInstall(i => SaveProbe.Run(i, probeArgs)),
    ["objects", .. var objectArgs] => WithInstall(i => PlaceProbe.Run(i, objectArgs)),
    ["icons", .. var iconArgs] => WithInstall(i => IconExport.Run(i, iconArgs)),
    ["world-map", var png] => WithInstall(i => WorldSurvey.RenderMap(i, png)),
    ["world-map", var png, var step] => WithInstall(i => WorldSurvey.RenderMap(i, png, int.Parse(step))),
    ["bench-import", .. var benchArgs] => BenchImport.Run(benchArgs),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("""
        meitou-tools formats       count file types under the install's data/ folder
        meitou-tools fcs <file>    summarize a .mod/.base file (path, or a name inside data/)
        meitou-tools load          apply the load order and summarize the merged game data
        meitou-tools armour <name> the ARMOUR records of that name after the load order: who defines and modifies them, their fields, and the quicksave's saved copies
        meitou-tools meshes        read every .mesh in data/ and report failures and contents
        meitou-tools skeletons     read every .skeleton in data/ and report failures and contents
        meitou-tools materials     compile every material script and cross-check mesh materials and textures
        meitou-tools fcs-types     match record type numbers to fcs.def type names
        meitou-tools fcs-records N show the fields of the first records of type N in the base game
        meitou-tools navmesh [--zone x,z | --town name] [--around n] [--geometry] [--obj f.obj] [--png f.png] [--scale u] [--box x0,z0,x1,z1]
                           [--path x0,z0,x1,z1 [--from-y y] [--to-y y] [--closed]] [--near x,z,radius] [--probe x,z[,radius,step]] [--feature-tops] [--route x0,z0,x1,z1] [--ragdoll] [--no-interiors] [--interior key [--own-only]]
                           [--repeat n] [--fingerprint] [--compare x,z ...] [--compare-interiors x,z ... | towns]
                           [--cell u] [--climb u] [--tile n] [--min-region n] [--merge-region n] [--simplify e] [--verbose]
                           [--load-order f] [--mod-dir d ...]
                           gather and build a zone's navmesh, write debug files; --fingerprint prints SHA-256 of the cache files of The Hub (or --zone) and the Hub path points;
                           --compare samples each zone against the original's navmesh tiles, --compare-interiors scores the original tiles' interior meshes and their door connections against ours;
                           --interior builds one building's interior alone (parts, components, --obj); --cell, --climb, --tile, --min-region, --merge-region and
                           --simplify override the build settings; --load-order and --mod-dir build under a report's mods (as the probe)
        meitou-tools particles [effects]  read every ParticleUniverse script and particle material and count what they use; "effects" lists the EFFECT records with their systems
        meitou-tools particles weathers  every fog volume, and every WEATHER with its effects: type, how many at once, respawn times, fog volumes and lights
        meitou-tools particles warmup [weather...]  what changing to a weather costs: the schedule, the simulation of the warm-up on one thread and in parallel, and a frame
        meitou-tools world         read the heightmap, zone/level files and features.dat and cross-check them
        meitou-tools weather [--region name | --at x,z] [--days d0 d1] [--seed n] [--list] [--extents]  print a region's season and weather timeline (--list: the regions and their calendars)
        meitou-tools audio [bank] [--media | --decode | --wav <folder> [wem id]]  survey every Wwise bank in data/audio, dump one bank's events and object tree, decode its Vorbis WEMs, or write them as WAV
        meitou-tools image-diff <a.png> <b.png> [diff.png]  compare two screenshots: mean difference, share of pixels over 12/255
        meitou-tools mod-check <save folder> [--ticks n] [--threads n] [--mod <mod folder>]...
                           load the save headless with the enabled code mods, or the --mod folders (running their code), and compare the state hash
                           per tick over two one-thread runs and a run on n threads (defaults 600, 4): where they differ, and which hashed systems
        meitou-tools probe <save folder> <mode> [args] [--ticks n] [--nav]
                           load a save headless (e.g. a feedback report's) and print one mode's view of it: near, watch, slaves, cages, cage, talk,
                           storage, resave, heights; "meitou-tools probe" alone lists them
        meitou-tools objects <x> <z> <radius>  towns, foliage meshes and level buildings near a world point under the install's load order
        meitou-tools icons <folder> [--enhanced] [--mods]  write every item's inventory icon to the folder, the drawn ones named as the game saves them
                           (<item>.<material>[.<colour>].png), the others <item>.png, and icons.json listing them; --enhanced draws them supersampled,
                           --mods uses the install's load order instead of the base game
        meitou-tools world-map <png> [step]  render a top-down world map (every step-th height sample, default 16)
        meitou-tools bench-import [--commit c] (--url <reports service> --token <admin token> | --dry)
                           read the old kit's benchmark results from git history (default 1e317e343~1, run in the repo) and replace the reports
                           service's legacy benchmark sessions with them; --dry prints the sessions instead
        """);
    return 2;
}

static int WithInstall(Func<GameInstall, int> run)
{
    var install = GameInstall.Locate();
    if (install is null)
    {
        Console.Error.WriteLine($"Kenshi install not found. Set {GameInstall.EnvironmentVariable} or create {GameInstall.LocalConfigFile}.");
        return 1;
    }
    return run(install);
}

static int Formats(GameInstall install)
{
    Console.WriteLine($"Kenshi install: {install.Root}");
    foreach (var group in Directory.EnumerateFiles(install.DataDirectory, "*", SearchOption.AllDirectories)
                 .GroupBy(f => Path.GetExtension(f).ToLowerInvariant())
                 .OrderByDescending(g => g.Count()))
        Console.WriteLine($"{group.Key,-14}{group.Count(),6}");
    return 0;
}

static int Fcs(string path)
{
    if (!File.Exists(path) && GameInstall.Locate() is { } install)
        path = Path.Combine(install.DataDirectory, path);

    var file = FcsReader.ReadFile(path);
    Console.WriteLine($"{Path.GetFileName(path)}: format {(int)file.FileType}, version {file.Version}, {file.Records.Count} records");
    Console.WriteLine($"  dependencies: {string.Join(", ", file.Dependencies)}");
    Console.WriteLine($"  references:   {string.Join(", ", file.References)}");
    if (file.Merge is { } merge)
        Console.WriteLine($"  save counter: {merge.SaveCounter}, last merge resolve: {merge.LastMergeResolve}, merged mods: {merge.Merged.Count}");
    if (file.DeleteRequests is { } deletes)
        Console.WriteLine($"  delete requests: {deletes.Count}");
    Console.WriteLine($"  records: {file.Records.Count(r => !r.IsModified)} new, {file.Records.Count(r => r.IsModified)} "
        + $"modifying ({file.Records.Count(r => r.IsRenamed)} renaming), {file.Records.Count(r => r.IsRemoved)} removing");
    if (file.HeaderTail.Length > 0)
        Console.WriteLine($"  header tail:  {Convert.ToHexString(file.HeaderTail)}");

    Console.WriteLine("  records by type:");
    foreach (var g in file.Records.GroupBy(r => r.Type).OrderByDescending(g => g.Count()))
    {
        Console.WriteLine($"    {g.Key,4} {(Enum.IsDefined((FcsRecordType)g.Key) ? (FcsRecordType)g.Key : "?"),-30} "
            + $"{g.Count(),7}  e.g. {g.First().Name}");
    }

    Console.WriteLine("  flags:");
    foreach (var g in file.Records.GroupBy(r => r.Flags).OrderByDescending(g => g.Count()))
        Console.WriteLine($"    0x{g.Key:X8} {g.Count(),7}");

    // The reader rejects invalid UTF-8, so non-ASCII strings here are known-good samples.
    var strings = file.Records.SelectMany(r => r.Strings.Values.Prepend(r.Name)).ToList();
    Console.WriteLine($"  strings: {strings.Count}, non-ASCII: {strings.Count(s => s.Any(c => c >= 0x80))}");
    return 0;
}

static int Load(GameInstall install)
{
    var order = LoadOrder.FromInstall(install);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var db = GameDatabase.Load(order);
    Console.WriteLine($"Loaded {order.Entries.Count} files in {sw.ElapsedMilliseconds} ms: {string.Join(", ", order.Entries.Select(e => e.Name))}");
    Console.WriteLine($"  {db.Records.Count} records, {db.Records.Values.Count(r => r.ModifiedBy.Count > 0)} changed by a later file");
    foreach (var g in db.Records.Values.GroupBy(r => r.Type).OrderByDescending(g => g.Count()).Take(10))
        Console.WriteLine($"    {g.Key,-30} {g.Count(),7}");
    var dangling = db.Records.Values.SelectMany(r => r.ReferenceLists.SelectMany(l => r.GetReferences(l)))
        .Count(x => db.Find(x.TargetStringId) is null);
    Console.WriteLine($"  {dangling} references to records that don't exist");
    Console.WriteLine($"  {db.Issues.Count} issues");
    foreach (var g in db.Issues.GroupBy(i => (i.Kind, i.File)))
        Console.WriteLine($"    {g.Key.File}: {g.Key.Kind} x{g.Count()}, e.g. {g.First()}");
    return 0;
}

static int Armour(GameInstall install, string name)
{
    var db = GameDatabase.Load(LoadOrder.FromInstall(install));
    foreach (var r in db.Records.Values.Where(r => r.Name == name && r.Type == FcsRecordType.Armour))
    {
        PrintArmour(db, r);
        PrintSavedCopies(install, r);
    }
    return 0;
}

// One ARMOUR record: who defines and modifies it, its fields and its reference lists.
static void PrintArmour(GameDatabase db, GameRecord r)
{
    Console.WriteLine($"{r.StringId} {r.Name} defined by {r.DefinedBy}, modified by {string.Join(", ", r.ModifiedBy)}");
    foreach (var f in r.Floats.OrderBy(f => f.Key)) Console.WriteLine($"  {f.Key} = {f.Value}");
    foreach (var f in r.Ints.OrderBy(f => f.Key)) Console.WriteLine($"  {f.Key} = {f.Value}");
    foreach (var f in r.Strings.OrderBy(f => f.Key)) Console.WriteLine($"  {f.Key} = {f.Value}");
    foreach (string list in r.ReferenceLists)
    {
        var targets = r.GetReferences(list).Select(x => $"{db.Find(x.TargetStringId)?.Name ?? x.TargetStringId}={x.Values.Value0}");
        Console.WriteLine($"  LIST {list}: " + string.Join(", ", targets));
    }
}

// The quicksave's saved copies of the item r: the inventory item states made from it, per platoon file.
static void PrintSavedCopies(GameInstall install, GameRecord r)
{
    string platoons = Path.Combine(install.Root, "save", "quicksave", "platoon");
    if (!Directory.Exists(platoons)) return;
    foreach (string file in Directory.EnumerateFiles(platoons, "*.platoon"))
    {
        foreach (var s in Meitou.Data.Save.SaveFile.ReadFile(file).Records.Where(x => IsSavedCopy(x, r)))
        {
            Console.WriteLine($"  SAVED {Path.GetFileName(file)} quality {s.Floats.GetValueOrDefault("quality")} level "
                + $"{s.Ints.GetValueOrDefault("level")} section {s.Strings.GetValueOrDefault("section")} material "
                + $"{s.Strings.GetValueOrDefault("material sid")}");
        }
    }
}

// Whether the saved record x is an inventory item made from r.
static bool IsSavedCopy(FcsRecord x, GameRecord r) =>
    x.RecordType == FcsRecordType.InventoryItemState && x.Strings.GetValueOrDefault("base data sid") == r.StringId;
