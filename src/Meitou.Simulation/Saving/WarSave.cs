using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The factions' WAR_SAVESTATEs (docs/formats/save.md "WAR_SAVESTATE (type 9)") to and from the war managers (<see cref="PopulationSystem.Wars"/>),
/// with the original's keys. Keys Meitou does not know are kept (the capture writes into the loaded save's records). The original saves no phase
/// timer (its phases start again at load); Meitou writes its own floats <c>meitou phase start c&lt;i&gt;</c>, <c>meitou fight start c&lt;i&gt;</c>,
/// <c>meitou arrived c&lt;i&gt;</c>, <c>meitou announced c&lt;i&gt;</c> and <c>meitou carry start p&lt;i&gt;</c> (on the campaign platoon
/// <c>p&lt;i&gt;</c>; absolute game hours, as <c>updatetime</c>; absent: not started) and, under the Fixes option
/// <see cref="PopulationSettings.KeepCampaignClocks"/>, reads them back, so a loaded campaign goes on where it was.
/// Older saves' <c>meitou carry start c&lt;i&gt;</c> (one stamp per campaign) is read onto each of its platoons and dropped on the next write.
/// A clan is written by its id like any faction, and a clan's outpost, which has no handle, by its instance id in Meitou's string keys.
/// </summary>
internal static class WarSave
{
    /// <summary>
    /// The original's keys of an active campaign <c>i</c> (each followed by its number), by kind: strings, ints, bools and handles.
    /// </summary>
    static readonly string[] ActiveStrings = ["dat c", "enemy c"], ActiveInts = ["phase c", "id c"], ActiveBools = ["rd c", "trig c"],
        ActiveHands = ["target c", "leader c", "home c"];
    /// <summary>
    /// Meitou's timer keys of a campaign <c>i</c> (absolute game hours) and the per-platoon carry start.
    /// </summary>
    const string PhaseStartKey = "meitou phase start c", FightStartKey = "meitou fight start c", ArrivedKey = "meitou arrived c",
        AnnouncedKey = "meitou announced c", CarryStartKey = "meitou carry start c", CarryPlatoonKey = "meitou carry start p";
    /// <summary>
    /// Meitou's bool of campaign platoon <c>i</c>: it was made for the campaign (<see cref="Platoon.PlannedAgainst"/>), not drafted into it.
    /// </summary>
    const string MadeForKey = "meitou made for p";
    /// <summary>
    /// Extra repeat clocks per known campaign, paired with the stable faction id of each additional clan.
    /// </summary>
    const string ClanKey = "meitou poss clan ", ClanTimeKey = "meitou poss time ";
    /// <summary>
    /// The campaign timer keys.
    /// </summary>
    static readonly string[] Timers = [PhaseStartKey, FightStartKey, ArrivedKey, AnnouncedKey, CarryStartKey];
    /// <summary>
    /// Meitou's keys naming a clan's outpost by its instance id beside the town handles of a campaign <c>i</c> and a request <c>i</c>
    /// (<see cref="ClanOutpostKeys"/>).
    /// </summary>
    static readonly string TargetOutpostKey = ClanOutpostKeys.KeyOf("target c"), HomeOutpostKey = ClanOutpostKeys.KeyOf("home c"),
        RequestTargetOutpostKey = ClanOutpostKeys.KeyOf("req targ"), RequestHomeOutpostKey = ClanOutpostKeys.KeyOf("req home");
    /// <summary>
    /// The five int parts of a handle key.
    /// </summary>
    static readonly string[] HandParts = ["TYPE", "C", "CS", "I", "S"];

    /// <summary>
    /// The platoon handles (container and serial) the states' <c>p&lt;i&gt;</c> name, of type 1 or 34 (the reader takes no other), each with the
    /// <c>home c&lt;j&gt;</c> town handle of the running campaign its <c>forces&lt;i&gt;</c> names (<see cref="Hand.Null"/> when none does).
    /// </summary>
    public static Dictionary<(int C, int CS), Hand> PlatoonHomes(IEnumerable<FcsRecord> wars)
    {
        var homes = new Dictionary<(int, int), Hand>();

        foreach (var war in wars)
        {
            var byId = new Dictionary<int, Hand>();
            for (int j = 0, n = war.Ints.GetValueOrDefault("num actives"); j < n; j++)
                byId.TryAdd(war.Ints.GetValueOrDefault($"id c{j}"), Hand.Read(war, $"home c{j}"));

            for (int i = 0, n = war.Ints.GetValueOrDefault("num plats"); i < n; i++)
            {
                if (Hand.Read(war, $"p{i}") is { Type: 1 or (int)FcsRecordType.Platoon } h)
                    homes.TryAdd((h.C, h.Cs), byId.GetValueOrDefault(war.Ints.GetValueOrDefault($"forces{i}"), Hand.Null));
            }
        }

        return homes;
    }

    /// <summary>
    /// Reads each faction's state into its manager (<c>FUN_1409c9dc0</c>'s rules): <c>updatetime</c> when present, <c>fwc id</c> raised past every
    /// running id; a running campaign whose <c>dat c</c> does not resolve is skipped (an unknown one joins the faction's list), one in phase 1 with
    /// no <c>pt2</c> ends; a request whose campaign or enemy does not resolve is skipped; <c>poss time</c> sets the known campaigns' last starts;
    /// <c>p&lt;i&gt;</c> joins its platoon to the campaign <c>forces&lt;i&gt;</c> names.
    /// </summary>
    public static void Read(World world, PopulationSystem population, SavedPopulation saved)
    {
        var data = population.Data;
        double now = world.GameHours;

        foreach (var (factionId, war) in saved.Wars)
        {
            if (population.WarOf(data.FactionIndex(factionId)) is not { } m) continue;
            if (war.Floats.TryGetValue("updatetime", out float update)) m.UpdateTime = update;

            m.NextId = war.Ints.GetValueOrDefault("fwc id");
            m.NextRequestId = war.Ints.GetValueOrDefault("meitou next request");
            var leaders = new Dictionary<CampaignInstance, int>();

            // saves before the stamp was per platoon: every platoon starts there, and those carrying nobody drop it
            var legacyCarry = new Dictionary<CampaignInstance, double>();

            ReadActives(world, population, saved, war, m, now, leaders, legacyCarry);
            ReadRequests(world, population, saved, war, m);
            ReadKnown(world, population, war, m);
            ReadPlatoons(world, population, saved, war, m, legacyCarry);

            foreach (var inst in m.Actives)
                inst.Leader = leaders.TryGetValue(inst, out int l) && inst.Platoons.Contains(l) ? l : inst.Platoons.Count > 0 ? inst.Platoons[0] : -1;
        }
    }

    /// <summary>
    /// The original clock stays with the first player. Restore other targets by faction id, even when the faction order has changed.
    /// </summary>
    static void ReadKnown(World world, PopulationSystem population, FcsRecord war, WarManager m)
    {
        for (int i = 0, n = war.Ints.GetValueOrDefault("num poss"); i < n; i++)
        {
            string id = war.Strings.GetValueOrDefault($"poss sid{i}", "");
            var known = m.Known.FirstOrDefault(k => k.Id == id);
            if (known is not null) known.LastStart = war.Floats.GetValueOrDefault($"poss time{i}");

            for (int j = 0; war.Strings.TryGetValue($"{ClanKey}{i} {j}", out var clan); j++)
            {
                int target = population.Data.FactionIndex(clan);
                if (!world.Players.IsOtherHuman(target) || Hour(war, $"{ClanTimeKey}{i} {j}") is not { } hour) continue;
                if (known is null && population.CampaignOf(id) is null) continue;

                known ??= m.Know(id);
                known.Started(target, hour);
            }
        }
    }

    /// <summary>
    /// The running campaigns: one whose <c>dat c</c> does not resolve is skipped, one in phase 1 with no <c>pt2</c> ends; their leaders noted.
    /// </summary>
    static void ReadActives(World world, PopulationSystem population, SavedPopulation saved, FcsRecord war, WarManager m, double now,
        Dictionary<CampaignInstance, int> leaders, Dictionary<CampaignInstance, double> legacyCarry)
    {
        var data = population.Data;
        bool kept = population.KeepCampaignClocks;
        for (int i = 0, n = war.Ints.GetValueOrDefault("num actives"); i < n; i++)
        {
            string id = war.Strings.GetValueOrDefault($"dat c{i}", "");
            if (population.CampaignOf(id) is not { } c) continue;

            string enemy = war.Strings.GetValueOrDefault($"enemy c{i}", "");
            var inst = new CampaignInstance
            {
                Faction = m.Faction,
                Id = war.Ints.GetValueOrDefault($"id c{i}"),
                CampaignId = id,
                Target = Town(world, saved, war, $"target c{i}"),
                Home = Town(world, saved, war, $"home c{i}"),
                Enemy = enemy.Length > 0 ? data.FactionIndex(enemy) : -1,
                Phase = Math.Clamp(war.Ints.GetValueOrDefault($"phase c{i}"), 0, 2),
                Reached = war.Bools.GetValueOrDefault($"rd c{i}"),
                Trig = war.Bools.GetValueOrDefault($"trig c{i}"),
                PhaseStart = Clock(war, PhaseStartKey + i, kept) ?? now,
                Required = c.ForceThreshold(population.Settings.RaidSizeMult),
                FightStart = Clock(war, FightStartKey + i, kept) ?? -1,
                ArrivedAt = Clock(war, ArrivedKey + i, kept) ?? -1,
                AnnouncedAt = Clock(war, AnnouncedKey + i, kept) ?? -1,
            };
            if (Clock(war, CarryStartKey + i, kept) is double carry) legacyCarry[inst] = carry;
            if (inst.Phase == 1 && !c.HasPt2) inst.Phase = 2;

            // Engine choice: one with neither a target nor a target faction (a clan's, which saves before #2637 wrote as none) ends now, as a
            // retreat does, so its platoons walk home for the ended phase's 3 h; it would walk to the world's origin and stand there for good,
            // with no faction to look for a new target in.
            if (inst.Target.IsNone && inst.Enemy < 0)
            {
                inst.Phase = 2;
                inst.PhaseStart = now;
            }

            if (Platoon(world, saved, Hand.Read(war, $"leader c{i}")) is { } leader) leaders[inst] = leader.Id;

            m.Know(id);
            m.Actives.Add(inst);
            m.NextId = Math.Max(m.NextId, inst.Id + 1);
        }
    }

    /// <summary>
    /// The campaign requests: one whose campaign or enemy does not resolve is skipped.
    /// </summary>
    static void ReadRequests(World world, PopulationSystem population, SavedPopulation saved, FcsRecord war, WarManager m)
    {
        var data = population.Data;
        for (int i = 0, n = war.Ints.GetValueOrDefault("num requests"); i < n; i++)
        {
            string id = war.Strings.GetValueOrDefault($"req sid{i}", "");
            int enemy = data.FactionIndex(war.Strings.GetValueOrDefault($"req enemysid{i}", ""));
            if (population.CampaignOf(id) is null || enemy < 0) continue;

            int requestId = war.Ints.GetValueOrDefault($"meitou req id{i}", m.NextRequestId);
            m.NextRequestId = Math.Max(m.NextRequestId, requestId + 1);
            m.Requests.Add(new CampaignRequest
            {
                RequestId = requestId,
                CampaignId = id,
                Enemy = enemy,
                Due = war.Floats.GetValueOrDefault($"req time{i}"),
                Target = Town(world, saved, war, $"req targ{i}"),
                Home = Town(world, saved, war, $"req home{i}"),
            });
        }
    }

    /// <summary>
    /// The campaign platoons: each joins the running campaign its <c>forces</c> names, with its carry stamp (an older save's campaign-wide one).
    /// </summary>
    static void ReadPlatoons(World world, PopulationSystem population, SavedPopulation saved, FcsRecord war, WarManager m,
        Dictionary<CampaignInstance, double> legacyCarry)
    {
        for (int i = 0, n = war.Ints.GetValueOrDefault("num plats"); i < n; i++)
        {
            var h = Hand.Read(war, $"p{i}");

            if (h.Type is not (1 or (int)FcsRecordType.Platoon) || Platoon(world, saved, h) is not { } p || p.Campaign is not null)
            {
                continue;
            }

            int forces = war.Ints.GetValueOrDefault($"forces{i}");
            if (m.Actives.FirstOrDefault(a => a.Id == forces) is not { } inst) continue;

            p.Campaign = inst;
            p.PlannedAgainst = war.Bools.GetValueOrDefault(MadeForKey + i) ? inst.Enemy : -1;
            inst.Platoons.Add(p.Id);
            inst.Men += population.LivingOf(world, p);
            double? carry = Clock(war, CarryPlatoonKey + i, population.KeepCampaignClocks);
            if (carry is null && legacyCarry.TryGetValue(inst, out double legacy)) carry = legacy;
            if (carry is { } stamp) inst.CarryStarts[p.Id] = stamp;
        }
    }

    /// <summary>
    /// A Meitou clock key's game hour (<see cref="Hour(FcsRecord, string)"/>); null, as when it is missing, while <paramref name="kept"/>
    /// (<see cref="PopulationSettings.KeepCampaignClocks"/>) is off.
    /// </summary>
    static double? Clock(FcsRecord war, string key, bool kept) => kept ? Hour(war, key) : null;

    /// <summary>
    /// The game hour under <paramref name="key"/>; null when it is missing or not finite.
    /// </summary>
    static double? Hour(FcsRecord war, string key) => war.Floats.TryGetValue(key, out float h) && float.IsFinite(h) ? h : null;

    /// <summary>
    /// Writes a game hour under <paramref name="key"/>; a negative hour (not started) removes it.
    /// </summary>
    static void Hour(FcsRecord war, string key, double hour)
    {
        if (hour >= 0) war.Floats[key] = (float)hour;
        else war.Floats.Remove(key);
    }

    /// <summary>
    /// The world platoon of a saved platoon handle; null when the handle names none made, or a wild stand-in (a campaign never takes one).
    /// </summary>
    static Platoon? Platoon(World world, SavedPopulation saved, Hand h) => saved.PlatoonOf(world, h, wild: false);

    /// <summary>
    /// The campaign town a saved town handle names: a town site, else a player town; none when it names neither.
    /// </summary>
    internal static CampaignTown Town(World world, SavedPopulation saved, Hand h)
    {
        if (h.IsNull) return CampaignTown.None;
        if (saved.TownSites.TryGetValue((h.C, h.Cs), out int site)) return CampaignTown.OfSite(site);
        foreach (var town in world.Buildings.Towns)
            if (town.SaveHandle is { } t && t.C == h.C && t.Cs == h.Cs) return CampaignTown.OfPlayer(town.Number);

        return CampaignTown.None;
    }

    /// <summary>
    /// The campaign town under the handle key <paramref name="hand"/>, else the clan outpost its outpost key names (<see cref="ClanOutpostKeys"/>;
    /// the clans' outposts are made before the war states are read); none when neither names a town.
    /// </summary>
    static CampaignTown Town(World world, SavedPopulation saved, FcsRecord war, string hand) =>
        ClanOutpostKeys.TownOf(world, Town(world, saved, Hand.Read(war, hand)), ClanOutpostKeys.Read(war, hand));

    /// <summary>
    /// Writes each faction's manager into its WAR_SAVESTATE: <c>faction</c>, <c>fwc id</c>, <c>updatetime</c>, the running campaigns, the requests,
    /// every known campaign with its last start and the campaign platoons (<paramref name="platoons"/>: the PLATOON handle each world platoon was
    /// written with; <paramref name="outposts"/>: each player town's). Numbered keys past the new counts are removed.
    /// </summary>
    public static void Write(SaveGame game, World world, PopulationData data, PopulationSystem population, IReadOnlyDictionary<int, Hand> platoons,
        IReadOnlyDictionary<int, Hand> outposts)
    {
        population.EnsureWars(world);
        var townHands = new Dictionary<string, Hand>(StringComparer.Ordinal);
        foreach (var t in game.Towns)
            if (!t.IsNest && t.Instance.Length > 0 && !t.Handle.IsNull) townHands.TryAdd(t.Instance, t.Handle);

        var writer = new WarWriter(world, townHands, data, platoons, outposts);
        foreach (var f in game.Factions)
        {
            if (population.WarOf(data.FactionIndex(f.Id)) is not { } m) continue;

            var war = f.War ??= NewWar(game);
            war.Strings["faction"] = f.Id;
            war.Ints["fwc id"] = m.NextId;
            war.Floats["updatetime"] = (float)m.UpdateTime;

            writer.WriteActives(war, m);
            writer.WriteRequests(war, m);
            writer.WriteKnown(war, m);
            writer.WritePlatoons(war, m);
        }
    }

    /// <summary>
    /// Adds an empty WAR_SAVESTATE to <c>quick.save</c> for a faction the save has none for: an imported save drops them all (#952), and the original
    /// writes one per faction.
    /// </summary>
    static FcsRecord NewWar(SaveGame game)
    {
        int n = SaveBuilder.NextNumber(game.Quick);
        var war = new FcsRecord { Type = (int)FcsRecordType.WarSavestate, Id = n, Name = "0", StringId = $"{n}-{SaveFolder.QuickSaveName}-INGAME" };
        game.Quick.Records.Add(war);
        game.Quick.Data.NextId = n;
        return war;
    }

    /// <summary>
    /// Writes the managers' numbered keys with the save's town and platoon handles (<see cref="Write"/>).
    /// </summary>
    sealed class WarWriter(World world, Dictionary<string, Hand> townHands, PopulationData data, IReadOnlyDictionary<int, Hand> platoons,
        IReadOnlyDictionary<int, Hand> outposts)
    {
        /// <summary>
        /// The running campaigns; the keys past the new count are removed.
        /// </summary>
        public void WriteActives(FcsRecord war, WarManager m)
        {
            int old = war.Ints.GetValueOrDefault("num actives");
            war.Ints["num actives"] = m.Actives.Count;

            for (int i = 0; i < m.Actives.Count; i++)
            {
                var a = m.Actives[i];
                war.Strings[$"dat c{i}"] = a.CampaignId;
                WriteTown(war, a.Target, $"target c{i}");
                war.Strings[$"enemy c{i}"] = FactionId(a.Enemy);
                PlatoonHand(a.Leader).Write(war, $"leader c{i}");
                WriteTown(war, a.Home, $"home c{i}");
                war.Ints[$"phase c{i}"] = a.Phase;
                war.Ints[$"id c{i}"] = a.Id;
                war.Bools[$"rd c{i}"] = a.Reached;
                war.Bools[$"trig c{i}"] = a.Trig;
                Hour(war, PhaseStartKey + i, a.PhaseStart);
                Hour(war, FightStartKey + i, a.FightStart);
                Hour(war, ArrivedKey + i, a.ArrivedAt);
                Hour(war, AnnouncedKey + i, a.AnnouncedAt);
                war.Floats.Remove(CarryStartKey + i);   // the campaign-wide stamp older saves wrote: now one per platoon
            }

            for (int i = m.Actives.Count; i < old; i++)
                Remove(war, i, [.. ActiveStrings, TargetOutpostKey, HomeOutpostKey], ActiveInts, ActiveBools, ActiveHands, Timers);
        }

        /// <summary>
        /// The campaign requests; the keys past the new count are removed.
        /// </summary>
        public void WriteRequests(FcsRecord war, WarManager m)
        {
            int old = war.Ints.GetValueOrDefault("num requests");
            war.Ints["num requests"] = m.Requests.Count;
            war.Ints["meitou next request"] = m.NextRequestId;

            for (int i = 0; i < m.Requests.Count; i++)
            {
                var r = m.Requests[i];
                war.Ints[$"meitou req id{i}"] = r.RequestId;
                war.Strings[$"req sid{i}"] = r.CampaignId;
                war.Strings[$"req enemysid{i}"] = FactionId(r.Enemy);
                war.Floats[$"req time{i}"] = (float)r.Due;
                WriteTown(war, r.Target, $"req targ{i}");
                WriteTown(war, r.Home, $"req home{i}");
            }

            string[] strings = ["req sid", "req enemysid", RequestTargetOutpostKey, RequestHomeOutpostKey];
            for (int i = m.Requests.Count; i < old; i++)
                Remove(war, i, strings, ["meitou req id"], [], ["req targ", "req home"], ["req time"]);
        }

        /// <summary>
        /// Every known campaign with its last start; the keys past the new count are removed.
        /// </summary>
        public void WriteKnown(FcsRecord war, WarManager m)
        {
            int old = war.Ints.GetValueOrDefault("num poss");
            war.Ints["num poss"] = m.Known.Count;

            for (int i = 0; i < Math.Max(old, m.Known.Count); i++)
            {
                int j = 0;
                if (i < m.Known.Count)
                {
                    var known = m.Known[i];
                    war.Strings[$"poss sid{i}"] = known.Id;
                    war.Floats[$"poss time{i}"] = (float)known.LastStart;
                    foreach (var (target, hour) in known.ClanStarts)
                    {
                        if (FactionId(target) is not { Length: > 0 } id) continue;

                        war.Strings[$"{ClanKey}{i} {j}"] = id;
                        Hour(war, $"{ClanTimeKey}{i} {j}", hour);
                        j++;
                    }
                }
                else Remove(war, i, ["poss sid"], [], [], [], ["poss time"]);

                while (war.Strings.Remove($"{ClanKey}{i} {j}"))
                {
                    war.Floats.Remove($"{ClanTimeKey}{i} {j}");
                    j++;
                }
            }
        }

        /// <summary>
        /// The campaign platoons with their campaign and carry stamp; the keys past the new count are removed.
        /// </summary>
        public void WritePlatoons(FcsRecord war, WarManager m)
        {
            int old = war.Ints.GetValueOrDefault("num plats");
            int k = 0;

            foreach (var a in m.Actives)
            {
                foreach (int id in a.Platoons)
                {
                    if (PlatoonHand(id) is not { IsNull: false } h) continue;

                    h.Write(war, $"p{k}");
                    war.Ints[$"forces{k}"] = a.Id;
                    Hour(war, CarryPlatoonKey + k, a.CarryStarts.GetValueOrDefault(id, -1));
                    if (world.Platoons.Find(id) is { PlannedAgainst: >= 0 }) war.Bools[MadeForKey + k] = true;
                    else war.Bools.Remove(MadeForKey + k);
                    k++;
                }
            }

            war.Ints["num plats"] = k;
            for (int i = k; i < old; i++) Remove(war, i, [], ["forces"], [MadeForKey], ["p"], [CarryPlatoonKey]);
        }

        /// <summary>
        /// The handle of a campaign's town: a placed town's as the save has it, else the player town's.
        /// </summary>
        Hand TownHand(CampaignTown t)
        {
            if (t.Site >= 0) return townHands.GetValueOrDefault(data.Sites[t.Site].InstanceId, Hand.Null);

            return outposts.GetValueOrDefault(t.PlayerTown, Hand.Null);
        }

        /// <summary>
        /// Writes a campaign town's handle under <paramref name="hand"/> and, for a clan's outpost, its instance id beside it (removed for any other
        /// town, <see cref="ClanOutpostKeys"/>).
        /// </summary>
        void WriteTown(FcsRecord war, CampaignTown t, string hand)
        {
            TownHand(t).Write(war, hand);
            ClanOutpostKeys.Write(war, hand, ClanOutpostKeys.InstanceOf(world, data, t));
        }

        /// <summary>
        /// The handle a platoon was written with; none for -1.
        /// </summary>
        Hand PlatoonHand(int id) => id >= 0 && platoons.TryGetValue(id, out var h) ? h : Hand.Null;

        /// <summary>
        /// A faction's string id, a clan's too (#2637: a clan written as none lost the campaigns against it at the next load); empty for none.
        /// </summary>
        string FactionId(int f) => data.FactionId(f) ?? data.Relations.FactionOf(f)?.Id ?? "";
    }

    /// <summary>
    /// Removes the keys of campaign <paramref name="i"/> of every kind.
    /// </summary>
    static void Remove(FcsRecord r, int i, string[] strings, string[] ints, string[] bools, string[] hands, string[] floats)
    {
        foreach (var s in strings) r.Strings.Remove(s + i);
        foreach (var s in ints) r.Ints.Remove(s + i);
        foreach (var s in bools) r.Bools.Remove(s + i);
        foreach (var s in floats) r.Floats.Remove(s + i);
        foreach (var s in hands)
            foreach (var part in HandParts) r.Ints.Remove(s + i + part);
    }
}