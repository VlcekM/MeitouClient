namespace Meitou.Simulation.Items;

/// <summary>
/// A named section of a mod's container beside its main grid (docs/modding.md "Container sections"; Meitou's): a slot of a mod window, where
/// the player puts an item in and takes it out by hand. As an equipment slot it holds one item, one unit, of a footprint up to its size: one of
/// the container's items (<see cref="Locks.Fixture.Contents"/>) with <see cref="ItemInstance.Section"/> its name, upright at cell 0, 0.
/// </summary>
/// <param name="Name">
/// The section's name within its container; not <c>main</c> or <c>backpack_content</c>.
/// </param>
/// <param name="Width">
/// Its width in cells, 1 or more.
/// </param>
/// <param name="Height">
/// Its height in cells, 1 or more.
/// </param>
public sealed record ContainerSection(string Name, int Width, int Height);

/// <summary>
/// A move the player makes by hand into or out of a mod container's section or its main grid (<see cref="IContainerSource.Refuses"/>): the
/// tick, the container's key, the section (the main grid: <see cref="ContainerSections.MainGrid"/>, with the grid's size), the item, the
/// character that moves it (the inventory window's or the selected one), whether it goes in (<see cref="StorageUse.Put"/>) or comes out
/// (<see cref="StorageUse.Take"/>), and the answer so far: the game's (null, the move is allowed), then each earlier source's.
/// </summary>
public readonly record struct ContainerSectionAsk(long Tick, string Site, ContainerSection Section, ItemInstance Item, CharacterId Actor,
    StorageUse Use, string? Refusal)
{
    /// <summary>
    /// The ask is for the placement preview of the item on the mouse (each published frame), not for a move: nothing is moved after it.
    /// </summary>
    public bool Preview { get; init; }
}

/// <summary>
/// The containers whose sections the open mod windows show (<see cref="WorldSnapshot.ContainerSections"/> then carries them). Display only.
/// </summary>
public sealed record ShowContainers(IReadOnlyList<string> Sites) : SimCommand;

/// <summary>
/// A shown mod container's sections as the interface draws them (<see cref="ShowContainers"/>).
/// </summary>
public sealed record ContainerView(string Site, IReadOnlyList<ContainerSectionView> Sections);

/// <summary>
/// One section of a <see cref="ContainerView"/>: its declaration, its item (null: empty; <see cref="InventoryItemView.Index"/> the item's
/// index in the container's items, as the lift command names it), and whether it takes the item on the mouse
/// (<see cref="IContainerSource.Refuses"/> and its footprint; true while none is held).
/// </summary>
public sealed record ContainerSectionView(ContainerSection Section, InventoryItemView? Item, bool TakesHeld);

/// <summary>
/// A section of a mod's container found for a move: the container and the section's declaration.
/// </summary>
readonly record struct ContainerSpot(string Site, Locks.Fixture Fixture, ContainerSection Section)
{
    /// <summary>
    /// The container's items.
    /// </summary>
    public Inventory Grid => Fixture.Contents!;
}

/// <summary>
/// The sections mods declare for their containers (<see cref="IContainerSource.Sections"/>): finding one, its reach and its rules. Nothing is
/// found without a mod container, so every caller keeps the game's own path.
/// </summary>
static class ContainerSections
{
    /// <summary>
    /// The name an ask about a mod container's main grid carries for its section.
    /// </summary>
    internal const string MainGrid = "main";

    /// <summary>
    /// The refusal of an item a mod keeps out of the container (<see cref="InventoryCommands.KeptIn"/>), the game's own for a grid that does not
    /// take an item.
    /// </summary>
    const string NotKept = "Invalid container type.";

    /// <summary>
    /// Why <paramref name="item"/> may not go into (<see cref="StorageUse.Put"/>) or come out of (<see cref="StorageUse.Take"/>) the main grid
    /// of <paramref name="fixture"/>, the mod container <paramref name="site"/> names (<see cref="IContainerSource.Refuses"/>, posted unless
    /// empty); null when it may, and for a container that is no mod's. An item a mod keeps out of the container
    /// (<see cref="InventoryCommands.KeptIn"/>) never goes in, whatever the rule says.
    /// </summary>
    internal static string? GridRefusal(World world, string? site, Locks.Fixture fixture, ItemInstance item, CharacterId actor, StorageUse use)
    {
        if (site is null || fixture.Contents is not { } grid || ContainerSources.Find(world, site) is null) return null;
        if (use == StorageUse.Put && !InventoryCommands.KeptIn(fixture.RecordId, item)) return NotKept;

        var section = new ContainerSection(MainGrid, grid.Width, grid.Height);
        return world.ContainerSectionRules.Refusal(world, new(world.Tick, site, section, item, actor, use, null));
    }

    /// <summary>
    /// The sections the mod that has container <paramref name="site"/> declares for it, with the container; none for any other key.
    /// </summary>
    internal static IReadOnlyList<ContainerSection> Of(World world, string? site, out Locks.Fixture? fixture)
    {
        fixture = null;
        if (site is null) return [];

        foreach (var source in world.SystemsOf<IContainerSource>())
        {
            if (source.Container(world, site) is not { Contents: not null } found) continue;

            fixture = found;
            return source.Sections(world, site);
        }

        return [];
    }

    /// <summary>
    /// Whether <paramref name="section"/> is one a mod may declare: named, not one of the grids, at least a cell.
    /// </summary>
    static bool Valid(ContainerSection section) =>
        section is { Name.Length: > 0, Width: > 0, Height: > 0 } && !InventoryCommands.IsGridSection(section.Name);

    /// <summary>
    /// The section <paramref name="section"/> of mod container <paramref name="site"/>; null for any other site or section.
    /// </summary>
    internal static ContainerSpot? Find(World world, string? site, string section)
    {
        if (InventoryCommands.IsGridSection(section)) return null;

        foreach (var declared in Of(world, site, out var fixture))
            if (declared.Name == section && Valid(declared)) return new(site!, fixture!, declared);

        return null;
    }

    /// <summary>
    /// Whether <paramref name="actor"/> moves items of the section from where it stands: a character with an inventory that reaches the container
    /// (<see cref="ContainerAccess.InTradingRange"/>, which posts why not otherwise; nothing for no character).
    /// </summary>
    internal static bool Reached(World world, in ContainerSpot spot, CharacterId actor)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(actor, out int slot) || table.Cold(slot) is not { Inventory: not null }) return false;

        return ContainerAccess.InTradingRange(world, slot, spot.Site, spot.Fixture.Position);
    }

    /// <summary>
    /// Why <paramref name="item"/> may not come out of the section (<see cref="IContainerSource.Refuses"/>, posted unless empty); null when it may.
    /// </summary>
    internal static string? TakeRefusal(World world, in ContainerSpot spot, ItemInstance item, CharacterId actor) =>
        world.ContainerSectionRules.Refusal(world, Ask(world, spot, item, actor, StorageUse.Take, preview: false));

    /// <summary>
    /// Why <paramref name="item"/> may not go into the section, posted unless empty; null when it may. A footprint (upright) larger than the
    /// section refuses silently, as a grid does, and an item a mod keeps out of the container (<see cref="InventoryCommands.KeptIn"/>) as a grid
    /// does; then the mods' rule (<see cref="IContainerSource.Refuses"/>).
    /// </summary>
    internal static string? PutRefusal(World world, in ContainerSpot spot, ItemInstance item, CharacterId actor, bool preview = false)
    {
        var (width, height) = item.Rotated ? (item.Height, item.Width) : (item.Width, item.Height);
        if (width > spot.Section.Width || height > spot.Section.Height) return "";
        if (!InventoryCommands.KeptIn(spot.Fixture.RecordId, item)) return NotKept;

        return world.ContainerSectionRules.Refusal(world, Ask(world, spot, item, actor, StorageUse.Put, preview));
    }

    /// <summary>
    /// The ask of a move of <paramref name="item"/> in or out of <paramref name="spot"/>.
    /// </summary>
    static ContainerSectionAsk Ask(World world, in ContainerSpot spot, ItemInstance item, CharacterId actor, StorageUse use, bool preview) =>
        new(world.Tick, spot.Site, spot.Section, item, actor, use, null) { Preview = preview };

    /// <summary>
    /// The shown containers' sections (<see cref="Player.PlayerSeat.ShownContainers"/>) of the first seat, the local player's, for the snapshot.
    /// </summary>
    internal static IReadOnlyList<ContainerView> Published(World world) => Published(world, world.Players.Seats[0]);

    /// <summary>
    /// The shown containers' sections (<see cref="Player.PlayerSeat.ShownContainers"/>) of <paramref name="seat"/> for a snapshot: each with its
    /// item and whether it takes the item on the seat's mouse. Empty while none is shown.
    /// </summary>
    internal static IReadOnlyList<ContainerView> Published(World world, Player.PlayerSeat seat)
    {
        var shown = seat.ShownContainers;
        if (shown.Count == 0) return [];

        var views = new List<ContainerView>(shown.Count);
        foreach (string site in shown)
        {
            var sections = Of(world, site, out var fixture);
            if (fixture is null) continue;

            views.Add(new(site, [.. sections.Where(Valid).Select(s => View(world, seat, new(site, fixture, s)))]));
        }

        return views;
    }

    /// <summary>
    /// One section's view: its item, stolen for the container's owner faction as a storage's.
    /// </summary>
    static ContainerSectionView View(World world, Player.PlayerSeat seat, ContainerSpot spot)
    {
        var items = spot.Grid.Items;
        int index = items.FindIndex(i => i.Section == spot.Section.Name);
        var population = world.SystemOf<Population.PopulationSystem>()?.Data;
        var view = index < 0 ? null
            : world.WithStolenMark(InventoryItemView.Of(index, items[index]), items[index], spot.Fixture.Owner, population);

        bool takes = seat.Held is not { } held || PutRefusal(world, spot, held.Item, held.Actor, preview: true) is null;
        return new(spot.Section, view, takes);
    }
}

/// <summary>
/// The world's container sources as the rule of their sections (<see cref="IContainerSource.Refuses"/>): asked in system order, each handed
/// the answer so far. Serial phases and the publish.
/// </summary>
sealed class ContainerSectionRules : IHookHolder
{
    /// <summary>
    /// The registered sources.
    /// </summary>
    readonly SerialHooks<IContainerSource> _hooks = new(0x43534543, "container section rule");

    /// <summary>
    /// Registers <paramref name="system"/> when it is a container source.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the sources whose rule threw to the world's state hash.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// The refusal of <paramref name="ask"/> after every source's rule; null when the move is allowed. A rule that throws keeps the answer as it
    /// came and is not asked again in this world; a preview's throw only keeps the answer.
    /// </summary>
    internal string? Refusal(World world, in ContainerSectionAsk ask)
    {
        string? refusal = ask.Refusal;
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                refusal = _hooks[i].Refuses(world, ask with { Refusal = refusal });
            }
            catch (Exception e)
            {
                if (!ask.Preview) _hooks.Threw(i, e);
            }
        }

        return refusal;
    }
}
