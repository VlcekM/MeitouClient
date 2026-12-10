namespace Meitou.Simulation.Replication;

/// <summary>
/// Bytes that cannot be read back (cut short, a count or length larger than what is left, an unknown key) or a type the codec cannot be built for
/// (the message names the member).
/// </summary>
public sealed class WireException(string message) : Exception(message);
