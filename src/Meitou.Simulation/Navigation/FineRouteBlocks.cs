using System.Numerics;
using Meitou.Threading;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The rough look before a search over <see cref="FineRoute"/>'s cells: the cells of a <see cref="Block"/> by <see cref="Block"/> square that can be
/// walked between inside it are one piece, and the pieces next to each other are linked where a step leads across. A way over the pieces exists
/// exactly when one over the cells does, and the cells are then searched beside it only.
/// </summary>
internal sealed class FineRouteBlocks(FineRoute route)
{
    /// <summary>
    /// The edge of a block in cells.
    /// </summary>
    const int Block = 16;

    /// <summary>
    /// Blocks along a zone's edge.
    /// </summary>
    const int BlocksPerZone = FineRoute.PerZone / Block;

    /// <summary>
    /// Blocks along the world's edge.
    /// </summary>
    const int BlockSide = FineRoute.Side / Block;

    /// <summary>
    /// Bits reserved for the piece number within a block (a 16x16 block has at most 256 disconnected components, numbered 1..256).
    /// </summary>
    const int PieceBits = 9;

    /// <summary>
    /// Bit mask extracting the piece number within a block from a packed piece id.
    /// </summary>
    const int PieceMask = (1 << PieceBits) - 1;

    /// <summary>
    /// The most pieces one rough search looks at; past that the cells are searched without it.
    /// </summary>
    const int MostPieces = 40_000;

    /// <summary>
    /// The cells looked at before the rough look: more than enough where nothing big is in the way.
    /// </summary>
    public const int FirstLook = 3000;

    /// <summary>
    /// The most rough looks for a way with nothing on it.
    /// </summary>
    public const int MostLooks = 8;

    /// <summary>
    /// Each zone's blocks, worked out when a search first comes there.
    /// </summary>
    readonly Pieces?[]?[] _rough = new Pieces?[FineRoute.Zones * FineRoute.Zones][];

    /// <summary>
    /// The pieces of a block: each cell's, from 1 on (0: cannot be walked), and the steps to the pieces round it.
    /// </summary>
    sealed class Pieces(ushort[] of)
    {
        /// <summary>
        /// Piece number (1..256) of each cell in the block, or 0 when unwalkable.
        /// </summary>
        public readonly ushort[] Of = of;

        /// <summary>
        /// Steps from this block's pieces to neighbouring blocks' pieces, computed on first need.
        /// </summary>
        public Link[]? Links;
    }

    /// <summary>
    /// A step from a piece of a block to one of another: its two cells, in the middle of the places where there is one.
    /// </summary>
    readonly record struct Link(ushort From, int To, int Out, int In);

    /// <summary>
    /// Drops the blocks of every zone whose links could touch the box from <paramref name="min"/> to <paramref name="max"/>. Caller holds
    /// <see cref="FineRoute.Gate"/>.
    /// </summary>
    public void Forget(Vector2 min, Vector2 max)
    {
        int z0 = Math.Max(0, FineRoute.IndexOf(min.Y - FineRoute.Cell) / FineRoute.PerZone - 1);
        int z1 = Math.Min(FineRoute.Zones - 1, FineRoute.IndexOf(max.Y + FineRoute.Cell) / FineRoute.PerZone + 1);
        int x0 = Math.Max(0, FineRoute.IndexOf(min.X - FineRoute.Cell) / FineRoute.PerZone - 1);
        int x1 = Math.Min(FineRoute.Zones - 1, FineRoute.IndexOf(max.X + FineRoute.Cell) / FineRoute.PerZone + 1);
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
                Volatile.Write(ref _rough[z * FineRoute.Zones + x], null);
    }

    /// <summary>
    /// Drops the rough blocks cached for <paramref name="zone"/>. Caller holds <see cref="FineRoute.Gate"/>.
    /// </summary>
    public void DropZone(int zone) => Volatile.Write(ref _rough[zone], null);

    /// <summary>
    /// Packed piece id of <paramref name="cell"/> (its block and component within the block); low <see cref="PieceBits"/> bits are 0 if unwalkable.
    /// </summary>
    public int PieceOf(int cell)
    {
        int block = BlockOf(cell);
        return (block << PieceBits) | PiecesOf(block).Of[InBlock(cell)];
    }

    /// <summary>
    /// Looks for a way over the pieces and marks the blocks beside it for the search over the cells. False: there is none; null: it gave up.
    /// </summary>
    public bool? Roughly(FineRoute.Search search, int start, int goal, Span<float> wet, FineRoute.Hindrances hindrances)
    {
        var rough = search.Rough;
        var seen = rough.Seen;
        var open = search.Open;
        seen.Clear();
        open.Clear();
        rough.ForgetShut();

        int first = PieceOf(start), last = PieceOf(goal);
        if ((first & PieceMask) == 0 || (last & PieceMask) == 0) return null;

        var (gx, gz) = (goal % FineRoute.Side, goal / FineRoute.Side);
        seen[first] = (0, -1, start, false);
        open.Enqueue(first, 0);
        int looked = 0;
        while (open.TryDequeue(out int piece, out _))
        {
            var (so, parent, cell, done) = seen[piece];
            if (piece == last)
            {
                rough.MarkWay(seen, piece);
                return true;
            }

            if (done) continue;
            seen[piece] = (so, parent, cell, true);
            if (++looked > MostPieces) return null;

            SafePoint.Every(looked);
            int block = piece >> PieceBits;
            int fromPiece = piece & PieceMask;
            foreach (var link in LinksOf(block, PiecesOf(block)))
            {
                if (link.From != fromPiece) continue;

                bool known = seen.TryGetValue(link.To, out var there);
                if (known && there.Done) continue;

                // From where the way came into this piece to where it goes into the next.
                int inX = link.In % FineRoute.Side, inZ = link.In / FineRoute.Side;
                float way = FineRoute.Left(cell % FineRoute.Side, cell / FineRoute.Side, inX, inZ) * wet[route.Ground(inX, inZ) >> 2];
                float cost = so + way;
                if (known && there.Cost <= cost) continue;

                cost += rough.Costly.GetValueOrDefault(link.To);
                if (hindrances.Shut is { } shut && (!known || cost < there.Cost) && rough.IsPieceShut(link.To, () => shut(route.At(link.In))))
                    cost += way * (CoarseRoute.ShutCost - 1);
                if (known && there.Cost <= cost) continue;

                seen[link.To] = (cost, piece, link.In, false);
                open.Enqueue(link.To, cost + FineRoute.HeuristicWeight * FineRoute.Left(inX, inZ, gx, gz));
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a way over the cells, from the goal back, crosses anything that costs extra that was not known of its pieces yet.
    /// </summary>
    public bool Hinders(FineRoute.Search search, List<int> cells, FineRoute.Hindrances hindrances)
    {
        bool found = false;
        var costly = search.Rough.Costly;
        for (int i = 1; i < cells.Count; i++)
        {
            int cell = cells[i - 1], prev = cells[i];
            float extra = hindrances.Between(
                FineRoute.CoarseOf(prev % FineRoute.Side, prev / FineRoute.Side),
                FineRoute.CoarseOf(cell % FineRoute.Side, cell / FineRoute.Side));
            if (hindrances.Shut is { } shut && route.IsShut(search, shut, cell)) extra += Block * (CoarseRoute.ShutCost - 1);
            if (extra <= 0) continue;

            if (costly.TryAdd(PieceOf(cell), extra)) found = true;
        }

        return found;
    }

    /// <summary>
    /// The block index containing <paramref name="cell"/>.
    /// </summary>
    static int BlockOf(int cell) => cell / FineRoute.Side / Block * BlockSide + cell % FineRoute.Side / Block;

    /// <summary>
    /// The cell's local index (0..255) inside its block.
    /// </summary>
    static int InBlock(int cell) => cell / FineRoute.Side % Block * Block + cell % FineRoute.Side % Block;

    /// <summary>
    /// The pieces of a block. Two threads may both work them out: they find the same.
    /// </summary>
    Pieces PiecesOf(int block)
    {
        int zone = block / BlockSide / BlocksPerZone * FineRoute.Zones + block % BlockSide / BlocksPerZone;
        int inZone = block / BlockSide % BlocksPerZone * BlocksPerZone + block % BlockSide % BlocksPerZone;
        if (Volatile.Read(ref _rough[zone]) is { } known && Volatile.Read(ref known[inZone]) is { } kept) return kept;

        int version = route.Version;
        var of = new ushort[Block * Block];
        int x0 = block % BlockSide * Block, z0 = block / BlockSide * Block;
        Span<int> ahead = stackalloc int[Block * Block];
        ushort pieces = 0;
        for (int first = 0; first < of.Length; first++)
        {
            if (of[first] != 0 || (route.Ground(x0 + first % Block, z0 + first / Block) & FineRoute.Flat) == 0) continue;

            of[first] = ++pieces;
            int count = 1;
            ahead[0] = first;
            while (count > 0)
            {
                int at = ahead[--count];
                int x = at % Block, z = at / Block;
                foreach (var (dx, dz) in CoarseRoute.Directions)
                {
                    int nx = x + dx, nz = z + dz;
                    if ((uint)nx >= Block || (uint)nz >= Block || of[nz * Block + nx] != 0 || !route.Steps(x0 + x, z0 + z, dx, dz)) continue;

                    of[nz * Block + nx] = pieces;
                    ahead[count++] = nz * Block + nx;
                }
            }
        }

        var made = new Pieces(of);
        lock (route.Gate)
            if (version == route.Version)
            {
                var slot = _rough[zone];
                if (slot is null) Volatile.Write(ref _rough[zone], slot = new Pieces?[BlocksPerZone * BlocksPerZone]);
                Volatile.Write(ref slot[inZone], made);
            }

        return made;
    }

    /// <summary>
    /// The steps from a block's pieces to those round it.
    /// </summary>
    Link[] LinksOf(int block, Pieces pieces)
    {
        if (Volatile.Read(ref pieces.Links) is { } known) return known;

        var steps = new Dictionary<(ushort From, int To), List<(int Out, int In)>>();
        int x0 = block % BlockSide * Block, z0 = block / BlockSide * Block;
        for (int at = 0; at < Block * Block; at++)
        {
            int x = at % Block, z = at / Block;
            if (pieces.Of[at] == 0 || (x > 0 && x < Block - 1 && z > 0 && z < Block - 1)) continue;

            foreach (var (dx, dz) in CoarseRoute.Directions)
            {
                if (((uint)(x + dx) < Block && (uint)(z + dz) < Block) || !route.Steps(x0 + x, z0 + z, dx, dz)) continue;

                int next = (z0 + z + dz) * FineRoute.Side + x0 + x + dx;
                int there = BlockOf(next);
                ushort toPiece = PiecesOf(there).Of[InBlock(next)];
                if (toPiece == 0) continue;

                var key = (pieces.Of[at], (there << PieceBits) | toPiece);
                if (!steps.TryGetValue(key, out var places)) steps[key] = places = [];
                places.Add(((z0 + z) * FineRoute.Side + x0 + x, next));
            }
        }

        var links = steps.Select(s => new Link(s.Key.From, s.Key.To, s.Value[s.Value.Count / 2].Out, s.Value[s.Value.Count / 2].In)).ToArray();
        Volatile.Write(ref pieces.Links, links);
        return links;
    }

    /// <summary>
    /// Per-thread scratch state for <see cref="Roughly"/> and corridor marking.
    /// </summary>
    internal sealed class RoughSearch
    {
        /// <summary>
        /// Cached shut-ground test results per piece for the current rough search.
        /// </summary>
        readonly Dictionary<int, bool> _shutPieces = [];

        /// <summary>
        /// Bitset of blocks on or adjacent to the current rough way.
        /// </summary>
        readonly ulong[] _way = new ulong[BlockSide * BlockSide / 64];

        /// <summary>
        /// Blocks currently marked in <see cref="_way"/>, for fast clearing.
        /// </summary>
        readonly List<int> _marked = [];

        /// <summary>
        /// The pieces a rough search has come to: the cost, the piece before, the cell the way came in by, and whether its links were looked at.
        /// </summary>
        public Dictionary<int, (float Cost, int Parent, int Cell, bool Done)> Seen { get; } = [];

        /// <summary>
        /// The pieces where a way over the cells crossed something, and what that costs.
        /// </summary>
        public Dictionary<int, float> Costly { get; } = [];

        /// <summary>
        /// Whether the block of cell (<paramref name="x"/>, <paramref name="z"/>) is marked on the current rough corridor.
        /// </summary>
        public bool OnTheWay(int x, int z)
        {
            int block = z / Block * BlockSide + x / Block;
            return (_way[block >> 6] >> (block & 63) & 1) != 0;
        }

        /// <summary>
        /// Marks the blocks of a way over the pieces and those round them.
        /// </summary>
        public void MarkWay(Dictionary<int, (float Cost, int Parent, int Cell, bool Done)> seen, int piece)
        {
            foreach (int block in _marked) _way[block >> 6] = 0;
            _marked.Clear();
            for (; piece >= 0; piece = seen[piece].Parent)
            {
                int bx = (piece >> PieceBits) % BlockSide, bz = (piece >> PieceBits) / BlockSide;
                for (int z = Math.Max(0, bz - 1); z <= Math.Min(BlockSide - 1, bz + 1); z++)
                    for (int x = Math.Max(0, bx - 1); x <= Math.Min(BlockSide - 1, bx + 1); x++)
                    {
                        int block = z * BlockSide + x;
                        _way[block >> 6] |= 1UL << (block & 63);
                        _marked.Add(block);
                    }
            }
        }

        /// <summary>
        /// Clears cached shut-ground tests before a new rough search.
        /// </summary>
        public void ForgetShut() => _shutPieces.Clear();

        /// <summary>
        /// Returns whether <paramref name="piece"/> is shut, evaluating <paramref name="shut"/> at most once per rough search.
        /// </summary>
        public bool IsPieceShut(int piece, Func<bool> shut)
        {
            if (!_shutPieces.TryGetValue(piece, out bool known)) _shutPieces[piece] = known = shut();
            return known;
        }
    }
}
