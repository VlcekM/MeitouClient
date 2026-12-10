namespace Meitou.Simulation.Replication;

/// <summary>
/// A stealth knock-out a player's character tried (the original's floating "*Thunk*" or "Failed!" over the attacker, which the host shows as a
/// notice): the roll's outcome and the attacker's name data, so the host needs no world to say who. Display only.
/// </summary>
/// <param name="Attacker">The character that struck.</param>
/// <param name="RecordId">The attacker's character record (the mods' text sources name it by this).</param>
/// <param name="Name">The attacker's own name.</param>
/// <param name="LastingId">The attacker's lasting id (0: none known).</param>
/// <param name="Chance">The roll's chance, in per cent.</param>
/// <param name="Success">Whether the target was knocked out.</param>
/// <param name="NoXp">The attempt gave no experience.</param>
public readonly record struct KnockoutNotice(CharacterId Attacker, string RecordId, string Name, ulong LastingId, float Chance, bool Success, bool NoXp);
