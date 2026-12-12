namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// Optional route proposals after a hub move command. A missing or malformed trailer leaves the command itself intact.
/// </summary>
internal static class MoveRoutes
{
    /// <summary>
    /// The most characters a single move can propose routes for.
    /// </summary>
    public const int MaxCharacters = 32;

    /// <summary>
    /// The most steps in one character's route.
    /// </summary>
    public const int MaxSteps = 48;

    /// <summary>
    /// The total step bytes a command may carry, excluding character ids and lengths.
    /// </summary>
    public const int MaxBytes = MaxSteps * MaxCharacters;

    /// <summary>
    /// Writes a count, then each character's id, step count and steps. Checks the whole trailer before writing any of it.
    /// </summary>
    public static void Write(WireWriter writer, IReadOnlyDictionary<CharacterId, byte[]> routes)
    {
        if (routes.Count is < 1 or > MaxCharacters) return;

        int remaining = MaxBytes;
        foreach (var (id, steps) in routes)
        {
            if (id.IsNone || steps is null || steps.Length > MaxSteps || steps.Length > remaining) return;

            remaining -= steps.Length;
        }

        writer.WriteVarUInt((ulong)routes.Count);
        foreach (var (id, steps) in routes)
        {
            writer.WriteCharacterId(id);
            writer.WriteVarUInt((ulong)steps.Length);
            writer.WriteBytes(steps);
        }
    }

    /// <summary>
    /// Reads the trailer within the route and byte limits. Each entry needs at least a slot, generation and length.
    /// </summary>
    public static IReadOnlyDictionary<CharacterId, byte[]>? Read(WireReader reader)
    {
        if (reader.IsAtEnd) return null;

        try
        {
            int count = reader.ReadCount(24);
            if (count is < 1 or > MaxCharacters) return null;

            var routes = new Dictionary<CharacterId, byte[]>(count);
            int remaining = MaxBytes;
            for (int i = 0; i < count; i++)
            {
                var id = reader.ReadCharacterId();
                int length = reader.ReadCount(8);
                if (id.IsNone || length > MaxSteps || length > remaining || routes.ContainsKey(id)) return null;

                routes.Add(id, reader.ReadBytes(length).ToArray());
                remaining -= length;
            }

            return reader.IsAtEnd ? routes : null;
        }
        catch (WireException)
        {
            return null;
        }
    }
}
