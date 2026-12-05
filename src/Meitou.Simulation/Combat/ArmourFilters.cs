namespace Meitou.Simulation.Combat;

/// <summary>
/// The world's systems asked about worn armour pieces as a hit is about to go through them (<see cref="IArmourFilter"/>).
/// </summary>
sealed class ArmourFilters : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<IArmourFilter> _hooks = new(0x41524D46, "armour filter");
    /// <summary>
    /// The filtered pieces of the hit being resolved (hits land serially, so one buffer serves every hit).
    /// </summary>
    ArmourPiece[] _pieces = [];

    /// <summary>
    /// Whether any filter is asked; a hit uses the fighter's own pieces without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is a filter.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled filters to the world's state hash. Successful filters add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// The pieces a hit on <paramref name="wearer"/> goes through: the fighter's own without a filter, else each piece as the filters answer it.
    /// The span stays valid until the next hit. Serial phases only.
    /// </summary>
    internal ReadOnlySpan<ArmourPiece> Pieces(World world, CombatHitSource source, CharacterId wearer, Fighter? fighter)
    {
        if (fighter is null) return default;

        var own = fighter.Armour;
        if (!_hooks.Active || own.Length == 0) return own;
        if (_pieces.Length < own.Length) _pieces = new ArmourPiece[own.Length];

        for (int i = 0; i < own.Length; i++)
        {
            var item = i < fighter.ArmourItems.Count ? fighter.ArmourItems[i] : null;
            _pieces[i] = Filtered(world, new ArmourAsk(world.Tick, source, wearer, item, i, own[i]));
        }

        return _pieces.AsSpan(0, own.Length);
    }

    /// <summary>
    /// The piece after every enabled filter, each seeing the one before's answer.
    /// </summary>
    ArmourPiece Filtered(World world, ArmourAsk ask)
    {
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (_hooks.Enabled(i)) ask = ask with { Piece = Ask(world, i, ask) };
        }

        return ask.Piece;
    }

    /// <summary>
    /// One filter's answer; the piece as it came when the filter throws or answers a defence out of range, which disables it.
    /// </summary>
    ArmourPiece Ask(World world, int i, in ArmourAsk ask)
    {
        ArmourPiece piece;
        string? fault;
        try
        {
            piece = _hooks[i].Piece(world, ask);
            fault = Valid(piece) ? null : $"piece {piece} has a defence not finite or out of range";
        }
        catch (Exception e)
        {
            _hooks.Threw(i, e);
            return ask.Piece;
        }

        if (fault is null) return piece;

        _hooks.Disable(i, fault);
        return ask.Piece;
    }

    /// <summary>
    /// The game's ranges (<see cref="ArmourPiece.Create"/>): cut 0 to 0.9, blunt 0 to 0.8, pierce from 0, cut-into-stun 0 to 1.
    /// </summary>
    static bool Valid(in ArmourPiece p) =>
        In(p.CutDefence, 0.9f) && In(p.BluntDefence, 0.8f) && float.IsFinite(p.PierceDefence) && p.PierceDefence >= 0 && In(p.CutIntoStun, 1);

    /// <summary>
    /// A finite value from 0 to <paramref name="max"/>.
    /// </summary>
    static bool In(float v, float max) => float.IsFinite(v) && v >= 0 && v <= max;
}
