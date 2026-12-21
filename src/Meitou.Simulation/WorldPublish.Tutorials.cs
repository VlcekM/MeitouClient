using Meitou.Data.Gameplay;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation;

/// <summary>
/// What the tutorial triggers ask of one human faction's characters beyond the character snapshots (docs/game/ui-screens.md "Tutorials"): one of them
/// in an outpost or town, with stolen goods, a faction uniform or a blueprint (or, as the original's inverted test reads, any backpack), and imprisoned by
/// another faction or by the Cannibals.
/// </summary>
public readonly record struct TutorialFacts(bool InTown, bool Stolen, bool Uniform, bool Blueprint, bool InPrison, bool InCannibalCage);

/// <summary>
/// The world's tutorial facts.
/// </summary>
public sealed partial class World
{
    /// <summary>
    /// The Cannibals faction (<c>518-gamedata.base</c>), whose cages have their own escape tutorial.
    /// </summary>
    const string CannibalFaction = "518-gamedata.base";
    /// <summary>
    /// ITEM_BLUEPRINT (item function 11).
    /// </summary>
    const int BlueprintFunction = 11;

    /// <summary>
    /// The lists one walk of <see cref="PublishTutorialFacts"/> fills, for their storage only: the thread that ticks the world keeps one
    /// (<see cref="_tutorialScratch"/>), and each job that walks a faction beside others' has its own.
    /// </summary>
    internal sealed class TutorialScratch
    {
        /// <summary>
        /// The towns one of the faction's characters can stand in this publish (<see cref="GatherTutorialCharacters"/>).
        /// </summary>
        public readonly List<TownSite> Towns = [];

        /// <summary>
        /// The living character slots of the faction being walked.
        /// </summary>
        public readonly List<int> Slots = [];
    }

    /// <summary>
    /// The tutorial walk's lists of the thread that ticks the world (<see cref="FactionViewsOf(PlayerFaction)"/>).
    /// </summary>
    readonly TutorialScratch _tutorialScratch = new();

    /// <summary>
    /// How often (in game ticks) dedicated servers rescan all player bags for tutorial trigger hints.
    /// </summary>
    const int ServerTutorialIntervalTicks = 30;

    /// <summary>
    /// What the tutorial triggers of <paramref name="faction"/>'s players read this tick (<see cref="TutorialFacts"/>): its own characters only
    /// (<see cref="PlayerFaction.Includes"/>), so another human faction's never set them. A fact already found is not looked for again, and the walk
    /// ends once every one is found. Fills <paramref name="scratch"/> and writes nothing else: runs on a worker in a send's capture
    /// (<see cref="ScanFaction"/>), with the methods below, so no shared cache, no mod and no <see cref="ParallelFor(int, Action{int})"/> here.
    /// </summary>
    TutorialFacts PublishTutorialFacts(PlayerFaction faction, PopulationData? population, TutorialScratch scratch,
        IReadOnlyList<int>? factionSlots = null)
    {
        if (Settings.Server is not null && Tick >= faction.TutorialFactsTick
            && Tick - faction.TutorialFactsTick < Every(ServerTutorialIntervalTicks))
        {
            return faction.CachedTutorialFacts;
        }

        var facts = new TutorialFacts();
        var table = Characters;
        GatherTutorialCharacters(faction, population, scratch, factionSlots);
        if (scratch.Slots.Count == 0)
        {
            faction.CachedTutorialFacts = facts;
            faction.TutorialFactsTick = Tick;
            return facts;
        }

        for (int k = 0; k < scratch.Slots.Count && !AllFound(facts); k++)
        {
            int i = scratch.Slots[k];
            var c = table.Cold(i)!;
            if (!facts.InTown && population is not null && InTown(scratch.Towns, table.Next[i].Position))
                facts = facts with { InTown = true };

            if (c.Inventory is { } inv) facts = ItemFacts(facts, c, inv, population);
            if (c.InSomething == Locks.HeldState.Imprisoned && c.InWhat is { } held)
                facts = PrisonFacts(facts, held, population);
        }

        faction.CachedTutorialFacts = facts;
        faction.TutorialFactsTick = Tick;
        return facts;
    }

    /// <summary>
    /// The living player character in <paramref name="slot"/> when it is one of <paramref name="faction"/>'s, else null.
    /// </summary>
    CharacterCold? TutorialCharacter(int slot, PlayerFaction faction) =>
        Characters.Next[slot].Alive && Characters.Cold(slot) is { IsPlayer: true } c && faction.Includes(c) ? c : null;

    /// <summary>
    /// Collects <paramref name="faction"/>'s living character slots into <paramref name="scratch"/>'s slots in a single scan and, when
    /// <paramref name="population"/> is present and at least one character exists, fills its towns with the towns whose radius reaches their
    /// bounding box.
    /// </summary>
    void GatherTutorialCharacters(PlayerFaction faction, PopulationData? population, TutorialScratch scratch,
        IReadOnlyList<int>? factionSlots = null)
    {
        var slots = scratch.Slots;
        var towns = scratch.Towns;
        slots.Clear();
        towns.Clear();
        var table = Characters;
        float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;

        if (factionSlots is not null)
        {
            for (int k = 0; k < factionSlots.Count; k++)
            {
                int i = factionSlots[k];
                if (TutorialCharacter(i, faction) is null) continue;

                slots.Add(i);
                var p = table.Next[i].Position;
                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
                if (p.Z < minZ) minZ = p.Z;
                if (p.Z > maxZ) maxZ = p.Z;
            }
        }
        else
        {
            // Compared, not Math.Min: a position that is not a number leaves the box as it is.
            foreach (int i in table.Slots(ColdColumn.Player))
            {
                if (TutorialCharacter(i, faction) is null) continue;

                slots.Add(i);
                var p = table.Next[i].Position;
                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
                if (p.Z < minZ) minZ = p.Z;
                if (p.Z > maxZ) maxZ = p.Z;
            }
        }

        if (population is null || slots.Count == 0) return;

        var sites = population.Sites;
        for (int s = 0; s < sites.Count; s++)
        {
            var at = sites[s].Position;
            float r = MathF.Abs(sites[s].Town.Radius);   // the test below squares the radius, so its sign does not count
            if (at.X + r >= minX && at.X - r <= maxX && at.Z + r >= minZ && at.Z - r <= maxZ) towns.Add(sites[s]);
        }
    }

    /// <summary>
    /// Whether every one of the <paramref name="facts"/> is found.
    /// </summary>
    static bool AllFound(TutorialFacts facts) =>
        facts is { InTown: true, Stolen: true, Uniform: true, Blueprint: true, InPrison: true, InCannibalCage: true };

    /// <summary>
    /// <paramref name="facts"/> with what player character <paramref name="c"/>'s <paramref name="inv"/> adds: stolen goods, a uniform, a blueprint
    /// (or any backpack).
    /// </summary>
    static TutorialFacts ItemFacts(TutorialFacts facts, CharacterCold c, Items.Inventory inv, PopulationData? population)
    {
        if (inv.Backpack is not null) facts = facts with { Blueprint = true };
        if (facts is { Stolen: true, Uniform: true, Blueprint: true }) return facts;

        var (stolen, uniform, blueprint) = (facts.Stolen, facts.Uniform, facts.Blueprint);
        ScanItems(inv, c.Faction, population, ref stolen, ref uniform, ref blueprint);
        return facts with { Stolen = stolen, Uniform = uniform, Blueprint = blueprint };
    }

    /// <summary>
    /// Sets the item facts the items of <paramref name="inv"/> and of the bags among them show (<see cref="Items.Inventory.All"/>'s items, walked
    /// without an iterator); stops once all three are set.
    /// </summary>
    static void ScanItems(Items.Inventory inv, int faction, PopulationData? population, ref bool stolen, ref bool uniform, ref bool blueprint)
    {
        foreach (var item in inv.Items)
        {
            if (stolen && uniform && blueprint) return;

            stolen = stolen || item.IsStolenFor(faction, population);
            uniform = uniform || item.Uniform.Length > 0;
            blueprint = blueprint || item.ItemFunction == BlueprintFunction;
            if (item.Contents is { } bag) ScanItems(bag, faction, population, ref stolen, ref uniform, ref blueprint);
        }
    }

    /// <summary>
    /// <paramref name="facts"/> with an imprisoned player character held by fixture <paramref name="held"/>: in the Cannibals' cage, else in
    /// another faction's prison.
    /// </summary>
    TutorialFacts PrisonFacts(TutorialFacts facts, string held, PopulationData? population)
    {
        int owner = Fixtures.Find(held)?.Owner ?? -1;
        bool cannibal = population is not null && (uint)owner < (uint)population.Factions.Count && population.FactionRecord(owner).Id == CannibalFaction;
        return cannibal ? facts with { InCannibalCage = true } : facts with { InPrison = true };
    }

    /// <summary>
    /// Whether <paramref name="p"/> lies in an outpost or a town (<see cref="TownSiteAt"/>).
    /// </summary>
    static bool InTown(List<TownSite> towns, System.Numerics.Vector3 p) =>
        TownSiteAt(towns, p) is { Town.Type: TownType.Outpost or TownType.Town };

    /// <summary>
    /// The town of <paramref name="towns"/> whose radius holds <paramref name="p"/>, the nearest such (the character's current town).
    /// </summary>
    static TownSite? TownSiteAt(List<TownSite> towns, System.Numerics.Vector3 p)
    {
        TownSite? best = null;
        float bestD = float.MaxValue;

        foreach (var site in towns)
        {
            float dx = p.X - site.Position.X, dz = p.Z - site.Position.Z, d = dx * dx + dz * dz, r = site.Town.Radius;
            if (d <= r * r && d < bestD) (best, bestD) = (site, d);
        }

        return best;
    }
}