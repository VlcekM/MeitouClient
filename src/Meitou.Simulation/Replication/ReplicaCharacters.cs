namespace Meitou.Simulation.Replication;

/// <summary>
/// The characters a replica holds and what it makes of them (docs/replication.md "Zone chunks and overlays"): the public characters of the zones it holds,
/// the sneakers its faction's overlay reveals, and the holders of the faction's and the seat's overlays, kept apart and composed at the end of each frame
/// the way <see cref="ReplicationParts.ComposeFor"/> does: the seat's character if the seat singles it out (with the faction's details if the seat
/// selected or inspected it), else the faction's, else the public one with its seat and faction members neutral, and the derived members worked out
/// last. Only private holders change in place. A composed copy is reused until its inputs change (docs/simulation.md "Snapshots").
/// </summary>
internal sealed class ReplicaCharacters
{
    #region Held characters

    /// <summary>
    /// The public characters of each zone held, by zone key.
    /// </summary>
    public Dictionary<int, Dictionary<CharacterId, CharacterSnapshot>> Zones { get; } = [];

    /// <summary>
    /// The sneakers the faction's overlay reveals (full public records).
    /// </summary>
    public Dictionary<CharacterId, CharacterSnapshot> Revealed { get; } = [];

    /// <summary>
    /// The holders of the faction overlay's characters (only the faction's members are filled).
    /// </summary>
    public Dictionary<CharacterId, CharacterSnapshot> FactionHolders { get; } = [];

    /// <summary>
    /// The holders of the seat overlay's characters (the faction's and the seat's members are filled).
    /// </summary>
    public Dictionary<CharacterId, CharacterSnapshot> SeatHolders { get; } = [];

    /// <summary>
    /// The holders of the faction overlay's details (only <see cref="OverlayUnits.Details"/>' members are filled): the characters any seat of the
    /// faction selects or inspects, whether this seat does or not.
    /// </summary>
    public Dictionary<CharacterId, CharacterSnapshot> DetailHolders { get; } = [];

    /// <summary>
    /// What a composed character was made of.
    /// </summary>
    sealed record Made(CharacterSnapshot Public, CharacterSnapshot? Faction, CharacterSnapshot? Seat, CharacterSnapshot? Details, int Derivation,
        CharacterSnapshot Result);

    /// <summary>
    /// The characters composed in the last frame, by id.
    /// </summary>
    Dictionary<CharacterId, Made> _made = [];

    /// <summary>
    /// Scratch index for the next composition. Neither index escapes into a published snapshot.
    /// </summary>
    Dictionary<CharacterId, Made> _next = [];

    /// <summary>
    /// Forgets a composition before a delta changes a holder it used. Details only another seat needed leave this seat's copy intact.
    /// </summary>
    public void Invalidate(CharacterId id, CharacterSnapshot held)
    {
        if (!_made.TryGetValue(id, out var before)) return;

        if (before.Public == held || before.Faction == held || before.Seat == held || before.Details == held)
            _made.Remove(id);
    }

    /// <summary>
    /// Drops everything held.
    /// </summary>
    public void Clear()
    {
        Zones.Clear();
        Revealed.Clear();
        FactionHolders.Clear();
        SeatHolders.Clear();
        DetailHolders.Clear();
        _made.Clear();
        _next.Clear();
        SetHostile(true, []);
        SetKnockOut(CharacterId.None);
    }

    #endregion

    #region Derived inputs

    /// <summary>
    /// Whether every faction is hostile to the replica's faction (the faction part's row).
    /// </summary>
    bool _hostileToAll = true;

    /// <summary>
    /// Whether every faction is hostile to the replica's faction.
    /// </summary>
    internal bool HostileToAll => _hostileToAll;

    /// <summary>
    /// The faction's relation row.
    /// </summary>
    bool[] _hostileRow = [];

    /// <summary>
    /// The faction's relation row.
    /// </summary>
    internal bool[] HostileRow => _hostileRow;

    /// <summary>
    /// The seat's knock-out member.
    /// </summary>
    CharacterId _knockOut = CharacterId.None;

    /// <summary>
    /// The seat's knock-out member.
    /// </summary>
    internal CharacterId KnockOut => _knockOut;

    /// <summary>
    /// Counts the changes of the derived members' inputs: a composed character made before one is made again.
    /// </summary>
    int _derivation;

    /// <summary>
    /// Takes the faction's relation row.
    /// </summary>
    public void SetHostile(bool hostileToAll, bool[] row)
    {
        (_hostileToAll, _hostileRow) = (hostileToAll, row);
        _derivation++;
    }

    /// <summary>
    /// Takes the seat's knock-out member.
    /// </summary>
    public void SetKnockOut(CharacterId id)
    {
        if (id == _knockOut) return;

        _knockOut = id;
        _derivation++;
    }

    #endregion

    #region Composing

    /// <summary>
    /// The characters as the seat sees them, in slot order: the public ones of the zones held and the revealed sneakers, each composed.
    /// </summary>
    public List<CharacterSnapshot> Compose()
    {
        var result = PublicCharacters();
        _next.EnsureCapacity(result.Count);

        for (int i = 0; i < result.Count; i++)
        {
            var entry = Make(result[i]);
            _next[entry.Public.Id] = entry;
            result[i] = entry.Result;
        }

        (_made, _next) = (_next, _made);
        _next.Clear();

        return result;
    }

    /// <summary>
    /// The public characters held, in slot order (a character in two places is taken once).
    /// </summary>
    List<CharacterSnapshot> PublicCharacters()
    {
        var all = new List<CharacterSnapshot>(Zones.Sum(static z => z.Value.Count) + Revealed.Count);
        foreach (var zone in Zones.Values) all.AddRange(zone.Values);

        all.AddRange(Revealed.Values);
        all.Sort(static (a, b) => a.Id.Slot != b.Id.Slot ? a.Id.Slot.CompareTo(b.Id.Slot) : a.Id.Generation.CompareTo(b.Id.Generation));

        for (int i = all.Count - 1; i > 0; i--)
        {
            if (all[i].Id == all[i - 1].Id) all.RemoveAt(i);
        }

        return all;
    }

    /// <summary>
    /// Reuses a cached character when its holders and derived inputs still match. In-place changes already invalidated their entries.
    /// </summary>
    Made Make(CharacterSnapshot pub)
    {
        var faction = FactionHolders.GetValueOrDefault(pub.Id);
        var seat = SeatHolders.GetValueOrDefault(pub.Id);
        var details = seat is { Selected: true } or { Inspected: true } ? DetailHolders.GetValueOrDefault(pub.Id) : null;

        if (_made.TryGetValue(pub.Id, out var before) && before.Public == pub && before.Faction == faction && before.Seat == seat
            && before.Details == details && before.Derivation == _derivation)
        {
            return before;
        }

        return new Made(pub, faction, seat, details, _derivation, Build(pub, faction, seat, details));
    }

    /// <summary>
    /// Makes a composed character.
    /// </summary>
    CharacterSnapshot Build(CharacterSnapshot pub, CharacterSnapshot? faction, CharacterSnapshot? seat, CharacterSnapshot? details)
    {
        CharacterSnapshot c;

        if (seat is not null)
        {
            c = pub.Copy();
            foreach (var unit in OverlayUnits.Seat.Units) unit.Copy(seat, c);
            if (details is not null) foreach (var unit in OverlayUnits.Details.Units) unit.Copy(details, c);
        }
        else
        {
            c = pub.CloneNeutral();
            if (faction is not null) foreach (var unit in OverlayUnits.Faction.Units) unit.Copy(faction, c);
        }

        c.HostileToPlayer = SnapshotDerive.HostileToPlayer(c, _hostileToAll, _hostileRow);
        c.CanStealthKo = SnapshotDerive.CanStealthKo(c, _knockOut);
        c.Skills = SnapshotDerive.Skills(c);
        return c;
    }

    #endregion
}
