using System.Runtime.InteropServices;

namespace Meitou.Simulation.Production;

/// <summary>
/// What one human faction's research view was last built from (<see cref="ProductionSystem.ResearchView(World, Player.PlayerFaction)"/>): the view
/// itself and the inputs that tell whether it is still good. Besides the counts and hashes that say when to build it again, it keeps every value
/// the view reads that can change (<see cref="ProductionSystem.RecordResearchInputs"/>), as <see cref="MachineViewCache"/> does for a machine:
/// while a call records the same values, the view is the one a build would make, however the other machines changed.
/// </summary>
sealed class ResearchViewState
{
    /// <summary>
    /// The numbers <see cref="Published"/> was built from, floats by their bits.
    /// </summary>
    List<long> _values = [];

    /// <summary>
    /// The bench sites and item records <see cref="Published"/> was built from, compared by value.
    /// </summary>
    List<string> _texts = [];

    /// <summary>
    /// The numbers this call recorded, swapped with <see cref="_values"/> when the view is built again.
    /// </summary>
    List<long> _nextValues = [];

    /// <summary>
    /// The texts this call recorded, swapped with <see cref="_texts"/> when the view is built again.
    /// </summary>
    List<string> _nextTexts = [];

    /// <summary>
    /// The research state <see cref="Published"/> was built from (null: none yet): another state's counts say nothing about this view.
    /// </summary>
    Construction.ResearchState? _source;

    /// <summary>
    /// The research state this call records.
    /// </summary>
    Construction.ResearchState? _nextSource;

    /// <summary>
    /// The research view last published (null: build it again).
    /// </summary>
    public ResearchSnapshot? Published { get; set; }

    /// <summary>
    /// The research state's version <see cref="Published"/> was built at.
    /// </summary>
    public long Version { get; set; } = -1;

    /// <summary>
    /// The shown text revision (<see cref="ShownText.Revision"/>) the view was built at: its names are rebuilt when a mod's text changes.
    /// </summary>
    public int ShownRevision { get; set; }

    /// <summary>
    /// The world's Copper drills and stock town buildings switches <see cref="Published"/> was built with (<see cref="World.CopperDrills"/>,
    /// <see cref="World.StockBuildings"/>): the unlocks it lists leave out the buildings they hold back.
    /// </summary>
    public (bool CopperDrills, bool StockBuildings) Switches { get; set; }

    /// <summary>
    /// The machines' version and work count <see cref="Published"/> was built at.
    /// </summary>
    public (long Version, long Worked) Machines { get; set; } = (-1, -1);

    /// <summary>
    /// Hash of the focus zone(s) <see cref="Published"/> was built for (0: none).
    /// </summary>
    public int FocusKey { get; set; }

    /// <summary>
    /// Hash of the research benches' stock <see cref="Published"/> was built for (<see cref="ProductionSystem.BenchStockKey"/>).
    /// </summary>
    public int Stock { get; set; }

    /// <summary>
    /// The research lists' sizes and queue reorders <see cref="Published"/> was built with.
    /// </summary>
    public (int, int, int, int, long) Lists { get; set; }

    /// <summary>
    /// The tick <see cref="Published"/> was built at.
    /// </summary>
    public long Built { get; set; }

    /// <summary>
    /// Starts this call's record of the inputs of <paramref name="research"/>'s view.
    /// </summary>
    public void BeginInputs(Construction.ResearchState research)
    {
        _nextSource = research;
        _nextValues.Clear();
        _nextTexts.Clear();
    }

    /// <summary>
    /// Records a whole number.
    /// </summary>
    public void Number(long value) => _nextValues.Add(value);

    /// <summary>
    /// Records a float by its bits (a NaN equals itself).
    /// </summary>
    public void Real(float value) => _nextValues.Add(BitConverter.SingleToInt32Bits(value));

    /// <summary>
    /// Records a site id or an item record id.
    /// </summary>
    public void Text(string value) => _nextTexts.Add(value);

    /// <summary>
    /// Whether this call recorded what <see cref="Published"/> was built from: nothing the view reads changed.
    /// </summary>
    public bool InputsUnchanged() =>
        ReferenceEquals(_source, _nextSource)
            && CollectionsMarshal.AsSpan(_values).SequenceEqual(CollectionsMarshal.AsSpan(_nextValues))
            && CollectionsMarshal.AsSpan(_texts).SequenceEqual(CollectionsMarshal.AsSpan(_nextTexts));

    /// <summary>
    /// Takes this call's record as what <see cref="Published"/> is built from: called when the view is built again.
    /// </summary>
    public void KeepInputs()
    {
        _source = _nextSource;
        (_values, _nextValues) = (_nextValues, _values);
        (_texts, _nextTexts) = (_nextTexts, _texts);
    }
}
