namespace Meitou.Tests.Modding;

/// <summary>
/// Runs the classes that register code mods' look extras alone: <see cref="Meitou.Data.Characters.ModLooks"/> is one registry for the process,
/// so extras added meanwhile reach every other test's looks, and those classes also catch the extras' faults on the process's
/// <see cref="Console.Error"/>.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ModLooksRegistryCollection
{
    /// <summary>
    /// Collection name shared by the classes that change <see cref="Meitou.Data.Characters.ModLooks"/>.
    /// </summary>
    public const string Name = "ModLooksRegistry";
}
