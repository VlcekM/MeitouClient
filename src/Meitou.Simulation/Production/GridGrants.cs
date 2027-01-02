namespace Meitou.Simulation.Production;

/// <summary>
/// Reuses a town's allocation only while the same inputs would produce the same result and that result is still installed.
/// Each grid has a single writer. Membership changes invalidate all slots, including on load and thaw.
/// </summary>
sealed class GridGrants
{
    /// <summary>
    /// The frame's demand or output, generator rating or available charging rate, and draw before the consumer's switch.
    /// </summary>
    internal readonly record struct Input(float Demand, float Rate, float Wanted, bool GetsBattery);

    /// <summary>
    /// A machine's published grant, power share and generator load. Direct writes must be overwritten by the next frame.
    /// </summary>
    readonly record struct Result(float Grant, float Power, float Usage);

    /// <summary>
    /// The previous frame's values in machine order.
    /// </summary>
    (Input Input, Result Result)[] _slots = [];

    /// <summary>
    /// Whether a frame has run on this membership.
    /// </summary>
    bool _valid;

    /// <summary>
    /// Battery mode on entry to the previous frame. A shortfall can start a discharge one frame later with identical draws.
    /// </summary>
    bool _batteryMode;

    /// <summary>
    /// Whether a new distribution is required on this frame.
    /// </summary>
    internal bool Changed { get; private set; }

    /// <summary>
    /// Forces the next scheduled frame to distribute power.
    /// </summary>
    internal void Invalidate() => _valid = false;

    /// <summary>
    /// Starts a comparison after the level buildings and starting battery mode have been read.
    /// </summary>
    internal void Begin(int capacity, bool batteryMode)
    {
        if (_slots.Length < capacity) _slots = new (Input, Result)[capacity];

        Changed = !_valid || _batteryMode != batteryMode;
        _batteryMode = batteryMode;
        _valid = true;
    }

    /// <summary>
    /// Compares one machine and records its inputs, even when a previous machine already requires a new distribution.
    /// </summary>
    internal void Read(int index, Machine machine, Input input)
    {
        ref var slot = ref _slots[index];
        if (!Changed && (slot.Input != input || slot.Result != Published(machine))) Changed = true;

        slot.Input = input;
        machine.Demand = input.Demand;
    }

    /// <summary>
    /// The inputs already measured for the distribution.
    /// </summary>
    internal Input At(int index) => _slots[index].Input;

    /// <summary>
    /// Keeps the result of the new distribution for comparison on the next frame.
    /// </summary>
    internal void Remember(int index, Machine machine) => _slots[index].Result = Published(machine);

    /// <summary>
    /// What remains on the machine between frames.
    /// </summary>
    static Result Published(Machine machine) => new(machine.Granted, machine.Power, machine.Usage);
}
