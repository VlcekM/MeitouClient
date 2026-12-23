using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;

namespace Meitou.Data.Gameplay;

/// <summary>
/// Meitou: a new game the player puts together on the Meitou new-game screen (docs/game/ui-screens.md "New game"): squad members (each with their
/// own race or animal, starting stats and gear), starting cash, tech level, start town and faction relations. It is a start-off like the data's
/// (<see cref="Build"/>): the base start's relations (with the player's changes, <see cref="Relations"/>), races and character record made once per
/// member, the town drawn as the data's starts draw theirs.
/// </summary>
public sealed record CustomStart
{
    /// <summary>
    /// The string id of the start-off a custom start builds; no record of the data has it.
    /// </summary>
    public const string Id = "meitou-custom-start";

    /// <summary>
    /// The highest selectable <see cref="TechLevel"/>.
    /// </summary>
    public const int MaxTechLevel = 6;

    /// <summary>
    /// How many characters the squad starts with, at least 1 (ignored when <see cref="MemberKits"/> is non-empty).
    /// </summary>
    public int Characters { get; init; } = 1;

    /// <summary>
    /// The starting cash.
    /// </summary>
    public int Money { get; init; } = 1000;

    /// <summary>
    /// The TOWN record the squad starts in (any of its placements); null: a town drawn as for a start that lists none (a placed TOWN or VILLAGE of a
    /// real faction, not bandits, not hostile to the player).
    /// </summary>
    public string? Town { get; init; }

    /// <summary>
    /// The world X/Z the squad starts at, picked on the map (the start's <c>force start pos</c>, so <see cref="Town"/> is not drawn); null: a town.
    /// </summary>
    public Vector2? Position { get; init; }

    /// <summary>
    /// Starting tech level (0 keeps the base start's research; 1 to <see cref="MaxTechLevel"/> unlocks all non-blueprint research up to that level).
    /// </summary>
    public int TechLevel { get; init; }

    /// <summary>
    /// The shared gear every character wears when <see cref="MemberKits"/> is null or empty.
    /// </summary>
    public StartKit Kit { get; init; } = new();

    /// <summary>
    /// Per-character kits, one per starting squad member; when non-empty, its count sets the squad size and overrides <see cref="Characters"/> and
    /// <see cref="Kit"/>.
    /// </summary>
    public IReadOnlyList<StartKit>? MemberKits { get; init; }

    /// <summary>
    /// Starting relations with the player by FACTION id, each set on top of the base start's <c>faction relations</c> (replacing its entry for that
    /// faction); null keeps the base start's list.
    /// </summary>
    public IReadOnlyDictionary<string, int>? Relations { get; init; }

    /// <summary>
    /// The start-off of these choices on top of <paramref name="baseStart"/>: its relations and races; its squad's character record (the first
    /// CHARACTER entry, else the first SQUAD_TEMPLATE's leader or first member) made once per member into one squad, an animal member of its
    /// <see cref="StartKit.Animal"/> instead.
    /// </summary>
    public NewGameStart Build(GameDatabase db, NewGameStart baseStart, string name, string description)
    {
        bool perMember = MemberKits is { Count: > 0 };
        int count = perMember ? MemberKits!.Count : Math.Max(1, Characters);
        var squad = SquadLinks(db, MemberRecord(db, baseStart), count);
        var research = TechLevel > 0 ? TechResearch(db, TechLevel) : baseStart.Research;
        var memberKits = perMember && MemberKits!.Any(k => !k.IsEmpty) ? MemberKits : null;
        var sharedKit = perMember || Kit.IsEmpty ? null : Kit;

        return baseStart with
        {
            Id = Id,
            Name = name,
            BaseName = name,
            Description = description,
            Money = Math.Max(0, Money),
            ForceStartPos = Position is not null,
            StartPosition = Position ?? baseStart.StartPosition,
            Squad = squad,
            Towns = Town is null || Position is not null ? [] : [new RecordLink(Town, 0, 0, 0)],
            Research = research,
            FactionRelations = StartRelations(baseStart),
            Kit = sharedKit,
            MemberKits = memberKits,
        };
    }

    /// <summary>
    /// <paramref name="baseStart"/>'s <c>faction relations</c> with each faction of <see cref="Relations"/> set to its value.
    /// </summary>
    IReadOnlyList<RecordLink> StartRelations(NewGameStart baseStart)
    {
        if (Relations is not { Count: > 0 } set) return baseStart.FactionRelations;

        var links = baseStart.FactionRelations.Where(link => !set.ContainsKey(link.Id)).ToList();
        links.AddRange(set.Select(pair => new RecordLink(pair.Key, pair.Value, 0, 0)));
        return links;
    }

    /// <summary>
    /// The squad list of <paramref name="count"/> members in member order (a member's kit is found by its place, <see cref="NewGameStart.KitFor"/>):
    /// each made of its kit's <see cref="StartKit.Animal"/>, else of <paramref name="person"/>; a run of members of one record is one entry. A person
    /// without a <paramref name="person"/> record is left out.
    /// </summary>
    IReadOnlyList<RecordLink> SquadLinks(GameDatabase db, string? person, int count)
    {
        var links = new List<RecordLink>();
        for (int i = 0; i < count; i++)
        {
            var kit = MemberKits is { Count: > 0 } kits ? kits[i] : Kit;
            string? record = AnimalOf(db, kit) ?? person;
            if (record is null) continue;

            if (links.Count > 0 && links[^1].Id == record) links[^1] = links[^1] with { V0 = links[^1].V0 + 1 };
            else links.Add(new RecordLink(record, 1, 0, 0));
        }

        return links;
    }

    /// <summary>
    /// The ANIMAL_CHARACTER record <paramref name="kit"/> makes its character of; null for a person.
    /// </summary>
    static string? AnimalOf(GameDatabase db, StartKit? kit) => IsAnimal(db, kit?.Animal) ? kit!.Animal : null;

    /// <summary>
    /// Whether <paramref name="id"/> names an ANIMAL_CHARACTER record, which a member is made of as an animal (<see cref="StartKit.Animal"/>).
    /// </summary>
    public static bool IsAnimal(GameDatabase db, string? id) => id is not null && db.Find(id) is { Type: FcsRecordType.AnimalCharacter };

    /// <summary>
    /// The non-blueprint RESEARCH records up to <paramref name="level"/> (plus the default start research when present).
    /// </summary>
    static IReadOnlyList<RecordLink> TechResearch(GameDatabase db, int level)
    {
        int cap = Math.Clamp(level, 1, MaxTechLevel);
        var links = new List<RecordLink>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (db.Find(ResearchGate.DefaultStartId) is { Type: FcsRecordType.Research } def && seen.Add(def.StringId))
            links.Add(new RecordLink(def.StringId, 0, 0, 0));

        foreach (var record in db.OfType(FcsRecordType.Research))
        {
            if (record.GetBool("blueprint only") || record.GetInt("level") > cap) continue;
            if (seen.Add(record.StringId)) links.Add(new RecordLink(record.StringId, 0, 0, 0));
        }

        return links;
    }

    /// <summary>
    /// The CHARACTER record the base start's squad is made of; null when it lists none.
    /// </summary>
    public static string? MemberRecord(GameDatabase db, NewGameStart baseStart)
    {
        foreach (var link in baseStart.Squad)
        {
            if (db.Find(link.Id) is { Type: FcsRecordType.Character }) return link.Id;
        }

        foreach (var link in baseStart.Squad)
        {
            if (db.Find(link.Id) is not { Type: FcsRecordType.SquadTemplate or FcsRecordType.UniqueSquadTemplate } record) continue;

            var template = SquadTemplate.From(record);
            if ((template.Leader?.Id ?? template.Squad.FirstOrDefault().Id) is { } id && db.Find(id) is { Type: FcsRecordType.Character })
                return id;
        }

        return null;
    }
}
