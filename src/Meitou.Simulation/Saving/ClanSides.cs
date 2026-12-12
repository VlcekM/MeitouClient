using Meitou.Data.Fcs;
using Meitou.Data.Save;

namespace Meitou.Simulation.Saving;

/// <summary>
/// Which of a capture's records and handles go into the clans' files and which into the original's (docs/formats/save.md "Clans"): a handle is
/// written only into a record on its own side, so a character of one side that carries, orders, owns or is owned by one of the other side gets the
/// handle of a character that is not written (the null handle), as it does for any character a save does not hold, and a file of the original's
/// never names a character that only the clans' files hold.
/// </summary>
sealed class ClanSides
{
    /// <summary>
    /// Every record of the clans' platoons and their files.
    /// </summary>
    readonly HashSet<FcsRecord> _records = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The containers of the clans' platoons, which their characters' handles name.
    /// </summary>
    readonly HashSet<int> _containers = [];

    /// <summary>
    /// The sides of <paramref name="game"/>'s platoons: those of the clans <paramref name="clanIds"/> are the clans' side.
    /// </summary>
    public ClanSides(SaveGame game, IReadOnlySet<string> clanIds)
    {
        foreach (var platoon in game.Platoons.Where(p => clanIds.Contains(p.FactionId)))
        {
            _records.Add(platoon.Record);
            _containers.Add(platoon.Handle.C);
            foreach (var record in platoon.File?.Records ?? []) _records.Add(record);
        }
    }

    /// <summary>
    /// Whether <paramref name="target"/>, when it is a character's handle, is written on the same side as <paramref name="from"/>: the target
    /// handle itself when so, else null (a handle that is not a character's, or null, is left to the caller).
    /// </summary>
    public Hand? Visible(FcsRecord from, Hand? target)
    {
        if (target is not { } hand || hand.IsNull) return target;

        return _records.Contains(from) == _containers.Contains(hand.C) ? hand : null;
    }

    /// <summary>
    /// The handles of <paramref name="from"/>'s own side among <paramref name="all"/> (the characters' handles by their platoons' containers).
    /// </summary>
    public bool SameSide(FcsRecord from, Hand hand) => _records.Contains(from) == _containers.Contains(hand.C);
}
