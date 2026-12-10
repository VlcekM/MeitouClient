namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The result of the arrival banter's last try (<see cref="DialogueSystem.ArrivalResult"/>, <see cref="WorldSnapshot.ArrivalResult"/>): the serial
/// of the try and whether the host forgets the group it tried for. The dialogue system keeps one result for the world.
/// </summary>
/// <param name="Serial">The try the result is of (<see cref="AreaArrival"/>).</param>
/// <param name="Forget">The host forgets the group.</param>
public readonly record struct ArrivalResultView(int Serial, bool Forget);
