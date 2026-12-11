using Meitou.Data.Fcs;

namespace Meitou.Data.Gameplay;

/// <summary>
/// Meitou: a new game the player puts together on the Meitou new-game screen (docs/game/ui-screens.md "New game"): how many characters, the cash,
/// the start town and the gear. It is a start-off like the data's (<see cref="Build"/>): the base start's relations, research and races, its
/// character record made <see cref="Characters"/> times, the town drawn as the data's starts draw theirs.
/// </summary>
public sealed record CustomStart
{
    /// <summary>
    /// The string id of the start-off a custom start builds; no record of the data has it.
    /// </summary>
    public const string Id = "meitou-custom-start";

    /// <summary>
    /// How many characters the squad starts with, at least 1.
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
    /// The gear every character wears.
    /// </summary>
    public StartKit Kit { get; init; } = new();

    /// <summary>
    /// The start-off of these choices on top of <paramref name="baseStart"/>: its relations, research and races; its squad's character record (the
    /// first CHARACTER entry, else the first SQUAD_TEMPLATE's leader or first member) made <see cref="Characters"/> times into one squad.
    /// </summary>
    public NewGameStart Build(GameDatabase db, NewGameStart baseStart, string name, string description)
    {
        var squad = MemberRecord(db, baseStart) is { } member ? new[] { new RecordLink(member, Math.Max(1, Characters), 0, 0) } : [];
        return baseStart with
        {
            Id = Id,
            Name = name,
            BaseName = name,
            Description = description,
            Money = Math.Max(0, Money),
            ForceStartPos = false,
            Squad = squad,
            Towns = Town is null ? [] : [new RecordLink(Town, 0, 0, 0)],
            Kit = Kit.IsEmpty ? null : Kit,
        };
    }

    /// <summary>
    /// The CHARACTER record the base start's squad is made of; null when it lists none.
    /// </summary>
    static string? MemberRecord(GameDatabase db, NewGameStart baseStart)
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
