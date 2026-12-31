using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The rough look before a search over the cells: the cells of a <see cref="Block"/> by <see cref="Block"/> square that can be walked between inside it
/// are one piece, and the pieces next to each other are linked where a step leads across. A way over the pieces exists exactly when one over the cells
/// does, and the cells are then searched beside it only.
/// </summary>
internal sealed partial class FineRoute
{
    /// <summary>
    /// The edge of a block in cells, the blocks along a zone's edge and along the world's.
    /// </summary>
    const int Block = 16, BlocksPerZone = PerZone / Block, BlockSide = Side / Block;

    /// <summary>
    /// The most pieces one rough search looks at; past that the cells are searched without it.
    /// </summary>
    const int MostPieces = 40_000;

    /// <summary>
    /// The cells looked at before the rough look: more than enough where nothing big is in the way.
    /// </summary>
    const int FirstLook = 3000;

    /// <summary>
    /// The most rough looks for a way with nothing on it.
    /// </summary>
    const int MostLooks = 8;

    /// <summary>
    /// The pieces of a block: each cell's, from 1 on (0: cannot be walked), and the steps to the pieces round it.
    /// </summary>
    sealed class Pieces(byte[] of)
    {
        public readonly byte[] Of = of;
        public Link[]? Links;
    }

    /// <summary>
    /// A step from a piece of a block to one of another: its two cells, in the middle of the places where there is one.
    /// </summary>
    readonly record struct Link(byte From, int To, int Out, int In);

    /// <summary>
    /// Each zone's blocks, worked out when a search first comes there.
    /// </summary>
    readonly Pieces?[]?[] _rough = new Pieces?[Zones * Zones][];

    void ForgetRough(Vector2 min, Vector2 max)
    {
        // A block's links reach into the zones round it.
        lock (_zones)
            for (int z = Math.Max(0, IndexOf(min.Y - Cell) / PerZone - 1); z <= Math.Min(Zones - 1, IndexOf(max.Y + Cell) / PerZone + 1); z++)
                for (int x = Math.Max(0, IndexOf(min.X - Cell) / PerZone - 1); x <= Math.Min(Zones - 1, IndexOf(max.X + Cell) / PerZone + 1); x++)
                    _rough[z * Zones + x] = null;
    }

    static int BlockOf(int cell) => cell / Side / Block * BlockSide + cell % Side / Block;

    static int InBlock(int cell) => cell / Side % Block * Block + cell % Side % Block;

    /// <summary>
    /// The pieces of a block. Two threads may both work them out: they find the same.
    /// </summary>
    Pieces PiecesOf(int block)
    {
        int zone = block / BlockSide / BlocksPerZone * Zones + block % BlockSide / BlocksPerZone;
        int inZone = block / BlockSide % BlocksPerZone * BlocksPerZone + block % BlockSide % BlocksPerZone;
        if (Volatile.Read(ref _rough[zone]) is { } known && Volatile.Read(ref known[inZone]) is { } kept) return kept;

        int version = Volatile.Read(ref _version);
        var of = new byte[Block * Block];
        int x0 = block % BlockSide * Block, z0 = block / BlockSide * Block;
        Span<int> ahead = stackalloc int[Block * Block];
        byte pieces = 0;
        for (int first = 0; first < of.Length; first++)
        {
            if (of[first] != 0 || (Ground(x0 + first % Block, z0 + first / Block) & Flat) == 0) continue;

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
                    if ((uint)nx >= Block || (uint)nz >= Block || of[nz * Block + nx] != 0 || !Steps(x0 + x, z0 + z, dx, dz)) continue;

                    of[nz * Block + nx] = pieces;
                    ahead[count++] = nz * Block + nx;
                }
            }
        }

        var made = new Pieces(of);
        lock (_zones)
            if (version == _version) Volatile.Write(ref (_rough[zone] ??= new Pieces?[BlocksPerZone * BlocksPerZone])[inZone], made);
        return made;
    }

    /// <summary>
    /// The steps from a block's pieces to those round it.
    /// </summary>
    Link[] LinksOf(int block, Pieces pieces)
    {
        if (Volatile.Read(ref pieces.Links) is { } known) return known;

        var steps = new Dictionary<(byte From, int To), List<(int Out, int In)>>();
        int x0 = block % BlockSide * Block, z0 = block / BlockSide * Block;
        for (int at = 0; at < Block * Block; at++)
        {
            int x = at % Block, z = at / Block;
            if (pieces.Of[at] == 0 || (x > 0 && x < Block - 1 && z > 0 && z < Block - 1)) continue;

            foreach (var (dx, dz) in CoarseRoute.Directions)
            {
                if (((uint)(x + dx) < Block && (uint)(z + dz) < Block) || !Steps(x0 + x, z0 + z, dx, dz)) continue;

                int next = (z0 + z + dz) * Side + x0 + x + dx, there = BlockOf(next);
                var key = (pieces.Of[at], there * 256 + PiecesOf(there).Of[InBlock(next)]);
                if (!steps.TryGetValue(key, out var places)) steps[key] = places = [];
                places.Add(((z0 + z) * Side + x0 + x, next));
            }
        }

        var links = steps.Select(s => new Link(s.Key.From, s.Key.To, s.Value[s.Value.Count / 2].Out, s.Value[s.Value.Count / 2].In)).ToArray();
        Volatile.Write(ref pieces.Links, links);
        return links;
    }

    /// <summary>
    /// Looks for a way over the pieces and marks the blocks beside it for the search over the cells. False: there is none; null: it gave up.
    /// </summary>
    bool? Roughly(Search search, int start, int goal, Span<float> wet, Hindrances hindrances)
    {
        var (seen, open) = (search.Seen2, search.Open);
        seen.Clear();
        open.Clear();
        search.ForgetShut();
        int first = BlockOf(start) * 256 + PiecesOf(BlockOf(start)).Of[InBlock(start)], last = BlockOf(goal) * 256 + PiecesOf(BlockOf(goal)).Of[InBlock(goal)];
        var (gx, gz) = (goal % Side, goal / Side);
        seen[first] = (0, -1, start, false);
        open.Enqueue(first, 0);
        int looked = 0;
        while (open.TryDequeue(out int piece, out _))
        {
            var (so, parent, cell, done) = seen[piece];
            if (piece == last)
            {
                search.MarkWay(seen, piece);
                return true;
            }

            if (done) continue;
            seen[piece] = (so, parent, cell, true);
            if (++looked > MostPieces) return null;

            Threading.SafePoint.Every(looked);
            int block = piece >> 8;
            foreach (var link in LinksOf(block, PiecesOf(block)))
            {
                if (link.From != (piece & 255)) continue;
                bool known = seen.TryGetValue(link.To, out var there);
                if (known && there.Done) continue;

                // From where the way came into this piece to where it goes into the next.
                float way = Left(cell % Side, cell / Side, link.In % Side, link.In / Side) * wet[Ground(link.In % Side, link.In / Side) >> 2];
                float cost = so + way;
                if (known && there.Cost <= cost) continue;

                cost += search.Costly.GetValueOrDefault(link.To);
                if (hindrances.Shut is { } shut && (!known || cost < there.Cost) && search.IsPieceShut(link.To, () => shut(At(link.In)))) cost += way * (CoarseRoute.ShutCost - 1);
                if (known && there.Cost <= cost) continue;

                seen[link.To] = (cost, piece, link.In, false);
                open.Enqueue(link.To, cost + HeuristicWeight * Left(link.In % Side, link.In / Side, gx, gz));
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a way over the cells, from the goal back, crosses anything that costs extra that was not known of its pieces yet.
    /// </summary>
    bool Hinders(Search search, List<int> cells, Hindrances hindrances)
    {
        bool found = false;
        for (int i = 1; i < cells.Count; i++)
        {
            int cell = cells[i - 1];
            float extra = hindrances.Between(CoarseOf(cells[i] % Side, cells[i] / Side), CoarseOf(cell % Side, cell / Side));
            if (hindrances.Shut is { } shut && IsShut(search, shut, cell)) extra += Block * (CoarseRoute.ShutCost - 1);
            if (extra <= 0) continue;

            int piece = BlockOf(cell) * 256 + PiecesOf(BlockOf(cell)).Of[InBlock(cell)];
            if (search.Costly.TryAdd(piece, extra)) found = true;
        }

        return found;
    }

    #region Memory

    /// <summary>
    /// The most zones whose ground is kept, some 40 KB each.
    /// </summary>
    const int MostGround = 256;

    /// <summary>
    /// When each zone was last asked for, by the count of zones worked out.
    /// </summary>
    readonly int[] _used = new int[Zones * Zones];
    int _worked, _held;

    /// <summary>
    /// Drops the ground of the zones no search has been to for the longest, when there are too many. The caller holds the lock.
    /// </summary>
    void DropOldest(int added)
    {
        _used[added] = ++_worked;
        _held = _zones.Count(z => z is not null);
        if (_held <= MostGround) return;

        foreach (int zone in Enumerable.Range(0, _zones.Length).Where(z => _zones[z] is not null).OrderBy(z => _used[z]).Take(MostGround / 4).ToArray())
            (_zones[zone], _rough[zone]) = (null, null);
    }

    #endregion

    sealed partial class Search
    {
        /// <summary>
        /// The pieces a rough search has come to: the cost, the piece before, the cell the way came in by, and whether its links were looked at.
        /// </summary>
        public Dictionary<int, (float Cost, int Parent, int Cell, bool Done)> Seen2 { get; } = [];

        /// <summary>
        /// The pieces where a way over the cells crossed something, and what that costs.
        /// </summary>
        public Dictionary<int, float> Costly { get; } = [];

        readonly Dictionary<int, bool> _shutPieces = [];
        readonly ulong[] _way = new ulong[BlockSide * BlockSide / 64];
        readonly List<int> _marked = [];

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
                int bx = (piece >> 8) % BlockSide, bz = (piece >> 8) / BlockSide;
                for (int z = Math.Max(0, bz - 1); z <= Math.Min(BlockSide - 1, bz + 1); z++)
                    for (int x = Math.Max(0, bx - 1); x <= Math.Min(BlockSide - 1, bx + 1); x++)
                    {
                        int block = z * BlockSide + x;
                        _way[block >> 6] |= 1UL << (block & 63);
                        _marked.Add(block);
                    }
            }
        }

        public void ForgetShut() => _shutPieces.Clear();

        public bool IsPieceShut(int piece, Func<bool> shut)
        {
            if (!_shutPieces.TryGetValue(piece, out bool known)) _shutPieces[piece] = known = shut();
            return known;
        }
    }
}
