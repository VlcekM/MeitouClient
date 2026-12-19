using Meitou.Simulation.Player;

namespace Meitou.Simulation.Factions;

/// <summary>
/// A temporary multi-faction pact in <see cref="PlayerMode.FreeClans"/>: member factions cooperate tactically (same-side combat, turrets, stealth,
/// medic/help/rescue AI, coalition chat, and shared live map pins) without merging towns, treasuries, or permanent treaties.
/// </summary>
public sealed class Coalition
{
    /// <summary>
    /// Monotonic identifier unique within the world.
    /// </summary>
    public required int Id { get; init; }

    /// <summary>
    /// Display name chosen when the coalition was formed.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Faction index of the lead faction (any owner or leader of this faction exercises coalition-lead actions).
    /// </summary>
    public int LeadFaction { get; set; }

    /// <summary>
    /// Member faction indices in join order (always includes <see cref="LeadFaction"/> while active).
    /// </summary>
    public List<int> Members { get; } = [];

    /// <summary>
    /// Simulation tick when the coalition was created.
    /// </summary>
    public long CreatedTick { get; init; }

    /// <summary>
    /// Whether <paramref name="faction"/> is currently a member of this coalition.
    /// </summary>
    public bool Contains(int faction) => Members.Contains(faction);

    /// <summary>
    /// Adds the coalition's persistent state to <paramref name="h"/>.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(Id);
        h.Add(Rng.StableHash(Name));
        h.Add(LeadFaction);
        h.Add(Members.Count);
        for (int i = 0; i < Members.Count; i++) h.Add(Members[i]);
    }
}

/// <summary>
/// Pending invitation for a human faction to join a coalition (runtime-only, lapses after <see cref="CoalitionRegistry.InviteLifeSeconds"/>).
/// </summary>
public readonly record struct CoalitionInvite(int CoalitionId, string CoalitionName, int FromFaction, int ToFaction, long Expires);

/// <summary>
/// Short-lived tactical ping placed in the 3D world or on the world map (runtime-only, lapses after <see cref="CoalitionRegistry.PingLifeSeconds"/>).
/// </summary>
public readonly record struct TacticalPing(int Id, PingKind Kind, float X, float Y, float Z, int SenderSeat, string SenderName, int SenderFaction,
    int CoalitionId, long CreatedTick, long ExpiresTick);

/// <summary>
/// Immutable public snapshot of an active coalition (<see cref="WorldSnapshot.Coalitions"/>).
/// </summary>
public sealed record CoalitionView(int Id, string Name, int LeadFaction, IReadOnlyList<int> Members);

/// <summary>
/// Immutable seat-view snapshot of an incoming coalition invitation (<see cref="SeatView.CoalitionInvites"/>).
/// </summary>
public sealed record CoalitionInviteView(int CoalitionId, string CoalitionName, int FromFaction, int ToFaction, long Expires);

/// <summary>
/// Immutable faction-bucket snapshot of a live tactical ping (<see cref="WorldSnapshot.ActivePings"/>).
/// </summary>
public sealed record TacticalPingView(int Id, PingKind Kind, float X, float Y, float Z, string SenderName, int SenderFaction, long CreatedTick,
    long ExpiresTick);

/// <summary>
/// Immutable faction-bucket snapshot of a coalition mate's or permanent ally's live world map pin (<see cref="WorldSnapshot.CoalitionMapPips"/>).
/// </summary>
public sealed record AllyMapPip(int Faction, CharacterId Character, string Name, float X, float Z, bool Downed, bool CoalitionMate);
