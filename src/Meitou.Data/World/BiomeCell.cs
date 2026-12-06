namespace Meitou.Data.World;

/// <summary>
/// One blend cell of the biome maps as the biome patches over and round it paint it (docs/game/map-patches.md, <see cref="BiomeLand"/>): its
/// slots, blend pixels and biome pixels (<see cref="Paint"/>: a pixel's largest weight names its biome, as in the base game's files), with its slot
/// masks (<see cref="BiomeLand"/> builds them by the files' rule, docs/formats/terrain.md). Pixels no patch owns keep the file's bytes and biome;
/// the file's slots keep their places. Whole-number arithmetic, so every process derives the same cell. Immutable.
/// </summary>
public sealed class BiomeCell
{
    /// <summary>
    /// A pixel's whole weight in the derivation's units (255², so a strength's share divides exactly).
    /// </summary>
    const int Full = 255 * 255;

    /// <summary>
    /// The slots' biome colours (0 unused).
    /// </summary>
    readonly uint[] _slots;

    /// <summary>
    /// The blend pixels, RGBA rows from −Z.
    /// </summary>
    readonly byte[] _blend;

    /// <summary>
    /// The biome colour (0xRRGGBB) of each pixel, rows from −Z.
    /// </summary>
    readonly uint[] _biome;

    /// <summary>
    /// The slot-mask quadtree as <see cref="BlendInfoFile.Nodes"/> holds a cell's.
    /// </summary>
    readonly byte[] _nodes;

    /// <summary>
    /// The cell of <paramref name="painting"/> with slot-mask <paramref name="nodes"/>.
    /// </summary>
    internal BiomeCell(Painting painting, byte[] nodes) =>
        (Painted, _slots, _blend, _biome, _nodes, Trimmed) = (painting, painting.Slots, painting.Blend, painting.Biome, nodes, painting.Trimmed);

    /// <summary>
    /// The cell before its slot masks, kept for a later derivation (<see cref="BiomeLand.Derive"/>).
    /// </summary>
    internal Painting Painted { get; }

    /// <summary>
    /// Whether the patches gave the cell more than <see cref="BlendInfoFile.SlotsPerCell"/> biomes, so the lightest were left out.
    /// </summary>
    public bool Trimmed { get; }

    /// <summary>
    /// Slot <paramref name="k"/>'s biome colour (0 unused).
    /// </summary>
    public uint Slot(int k) => _slots[k];

    /// <summary>
    /// The slot-mask nodes, as <see cref="BlendInfoFile.Nodes"/> holds a cell's.
    /// </summary>
    public ReadOnlySpan<byte> Nodes => _nodes;

    /// <summary>
    /// The blend pixels, RGBA rows from −Z.
    /// </summary>
    public ReadOnlySpan<byte> Blend => _blend;

    /// <summary>
    /// The biome colour (0xRRGGBB) of pixel (<paramref name="i"/>, <paramref name="j"/>) of the cell.
    /// </summary>
    public uint BiomeAt(int i, int j, int pixelsPerCell) => _biome[j * pixelsPerCell + i];

    #region Deriving

    /// <summary>
    /// A cell's slots, blend pixels (RGBA rows from −Z), biome colours and whether biomes were left out, before its slot masks.
    /// </summary>
    internal sealed record Painting(uint[] Slots, byte[] Blend, uint[] Biome, bool Trimmed)
    {
        /// <summary>
        /// The slots in use at blend pixel <paramref name="p"/> of the cell (slots 0..3 by their bytes, slot 4 by the remainder), as colours added to
        /// <paramref name="into"/>; their count.
        /// </summary>
        public int ColoursAt(int p, Span<uint> into) => BiomeCell.ColoursAt(Slots, Blend.AsSpan(p * 4, 4), into);
    }

    /// <summary>
    /// Cell (<paramref name="cx"/>, <paramref name="cz"/>) of <paramref name="files"/> painted by <paramref name="painted"/> (each patch with its
    /// biome's colour), oldest first.
    /// </summary>
    internal static Painting Paint(BiomeFiles files, int cx, int cz, IReadOnlyList<(MapPatch Patch, uint Colour)> painted)
    {
        var d = new Derivation(files, cx, cz, painted);
        d.Paint();
        d.AssignSlots();
        d.Quantize();
        return new Painting(d.Slots, d.BlendBytes, d.BiomeColours, d.Trimmed);
    }

    /// <summary>
    /// The file's cell (<paramref name="cx"/>, <paramref name="cz"/>) as a painting.
    /// </summary>
    internal static Painting FromFile(BiomeFiles files, int cx, int cz)
    {
        int side = files.PixelsPerCell;
        var slots = new uint[BlendInfoFile.SlotsPerCell];
        for (int k = 0; k < slots.Length; k++) slots[k] = files.Info.Slot(cx, cz, k);

        var blend = new byte[side * side * 4];
        var biome = new uint[side * side];
        for (int j = 0; j < side; j++)
        {
            int column = cx * side, row = cz * side + j;
            files.Blend.AsSpan((row * BiomeFiles.Grid + column) * 4, side * 4).CopyTo(blend.AsSpan(j * side * 4));
            for (int i = 0; i < side; i++) biome[j * side + i] = files.BiomePixel(column + i, row);
        }

        return new Painting(slots, blend, biome, false);
    }

    /// <summary>
    /// The colours of <paramref name="slots"/> with weight in one pixel's RGBA <paramref name="rgba"/> (slot 4 by the remainder) into
    /// <paramref name="into"/>; their count.
    /// </summary>
    internal static int ColoursAt(ReadOnlySpan<uint> slots, ReadOnlySpan<byte> rgba, Span<uint> into)
    {
        int n = 0, sum = 0;
        for (int k = 0; k < 4; k++)
        {
            sum += rgba[k];
            if (rgba[k] > 0 && slots[k] != 0) into[n++] = slots[k];
        }

        if (sum < 255 && slots[4] != 0) into[n++] = slots[4];
        return n;
    }

    /// <summary>
    /// One cell's painting (<see cref="Paint"/>): its steps share the cell's working arrays.
    /// </summary>
    sealed class Derivation
    {
        /// <summary>
        /// The files.
        /// </summary>
        readonly BiomeFiles _files;

        /// <summary>
        /// The patches with their colours, oldest first.
        /// </summary>
        readonly IReadOnlyList<(MapPatch Patch, uint Colour)> _painted;

        /// <summary>
        /// The cell's place, its first pixel's column and row and its side in pixels.
        /// </summary>
        readonly int _cx, _cz, _column0, _row0, _side;

        /// <summary>
        /// The file's slots.
        /// </summary>
        readonly uint[] _fileSlots = new uint[BlendInfoFile.SlotsPerCell];

        /// <summary>
        /// Every colour with weight in the cell: the file's slots' in slot order, then the patches' in order.
        /// </summary>
        readonly List<uint> _colours = [];

        /// <summary>
        /// Per pixel a patch owns, each colour's weight (<see cref="Full"/> a pixel), <c>pixel × colours + colour</c>; null for the others.
        /// </summary>
        int[]?[] _weights = [];

        /// <summary>
        /// Pixels whose bytes are worked out again (a patch owns them, a left-out biome or a newly used slot 4 reaches them).
        /// </summary>
        bool[] _again = [];

        /// <summary>
        /// The colours kept in the slots.
        /// </summary>
        readonly HashSet<uint> _kept = [];

        /// <summary>
        /// The cell's slots after the patches.
        /// </summary>
        public uint[] Slots { get; } = new uint[BlendInfoFile.SlotsPerCell];

        /// <summary>
        /// The blend pixels after the patches.
        /// </summary>
        public byte[] BlendBytes { get; private set; } = [];

        /// <summary>
        /// The biome colour of each pixel after the patches.
        /// </summary>
        public uint[] BiomeColours { get; private set; } = [];

        /// <summary>
        /// Whether biomes were left out (<see cref="BiomeCell.Trimmed"/>).
        /// </summary>
        public bool Trimmed { get; private set; }

        /// <summary>
        /// The derivation of cell (<paramref name="cx"/>, <paramref name="cz"/>).
        /// </summary>
        public Derivation(BiomeFiles files, int cx, int cz, IReadOnlyList<(MapPatch Patch, uint Colour)> painted)
        {
            (_files, _painted, _cx, _cz, _side) = (files, painted, cx, cz, files.PixelsPerCell);
            (_column0, _row0) = (cx * _side, cz * _side);
            for (int k = 0; k < _fileSlots.Length; k++)
            {
                _fileSlots[k] = files.Info.Slot(cx, cz, k);
                if (_fileSlots[k] != 0 && !_colours.Contains(_fileSlots[k])) _colours.Add(_fileSlots[k]);
            }

            foreach (var (_, colour) in painted)
                if (!_colours.Contains(colour)) _colours.Add(colour);
        }

        /// <summary>
        /// The pixels' count.
        /// </summary>
        int Count => _side * _side;

        /// <summary>
        /// Works out the weights of every pixel a patch owns: the file's, then each patch in order takes its strength's share.
        /// </summary>
        public void Paint()
        {
            _weights = new int[]?[Count];
            _again = new bool[Count];
            for (int p = 0; p < Count; p++)
            {
                int column = _column0 + p % _side, row = _row0 + p / _side;
                foreach (var (patch, colour) in _painted)
                {
                    if (!patch.TryGet(column, row, out uint strength)) continue;

                    var w = _weights[p] ??= FileWeights(p);
                    Take(w, _colours.IndexOf(colour), (int)strength);
                    _again[p] = true;
                }
            }
        }

        /// <summary>
        /// Pixel <paramref name="p"/>'s file weights by colour, scaled to <see cref="Full"/> over the slots in use (all 0 where none has weight).
        /// </summary>
        int[] FileWeights(int p)
        {
            var w = new int[_colours.Count];
            Span<int> bytes = stackalloc int[BlendInfoFile.SlotsPerCell];
            FileBytes(p, bytes);
            long total = 0;
            for (int k = 0; k < bytes.Length; k++)
            {
                if (_fileSlots[k] == 0 || bytes[k] == 0) continue;

                w[_colours.IndexOf(_fileSlots[k])] += bytes[k];
                total += bytes[k];
            }

            if (total > 0) Scale(w, total);
            return w;
        }

        /// <summary>
        /// Pixel <paramref name="p"/>'s file weights per slot: the blend bytes of slots 0..3, the remainder for slot 4.
        /// </summary>
        void FileBytes(int p, Span<int> bytes)
        {
            int o = PixelOffset(p);
            int sum = 0;
            for (int k = 0; k < 4; k++) sum += bytes[k] = _files.Blend[o + k];
            bytes[4] = Math.Max(0, 255 - sum);
        }

        /// <summary>
        /// The file blend map's byte offset of cell pixel <paramref name="p"/>.
        /// </summary>
        int PixelOffset(int p) => ((_row0 + p / _side) * BiomeFiles.Grid + _column0 + p % _side) * 4;

        /// <summary>
        /// Scales <paramref name="w"/> (summing to <paramref name="total"/>) to sum to <see cref="Full"/>, the rounding left on the first heaviest.
        /// </summary>
        static void Scale(int[] w, long total)
        {
            int sum = 0, heaviest = 0;
            for (int c = 0; c < w.Length; c++)
            {
                w[c] = (int)(w[c] * (long)Full / total);
                sum += w[c];
                if (w[c] > w[heaviest]) heaviest = c;
            }

            w[heaviest] += Full - sum;
        }

        /// <summary>
        /// Colour <paramref name="colour"/> takes <paramref name="strength"/> / 255 of pixel weights <paramref name="w"/>: the others keep the rest in
        /// their shares.
        /// </summary>
        static void Take(int[] w, int colour, int strength)
        {
            int others = 0;
            for (int c = 0; c < w.Length; c++)
            {
                if (c == colour) continue;

                w[c] = w[c] * (255 - strength) / 255;
                others += w[c];
            }

            w[colour] = Full - others;
        }

        /// <summary>
        /// Chooses the slots: the heaviest <see cref="BlendInfoFile.SlotsPerCell"/> colours over the cell stay (the file's in their slots, even one
        /// without weight while there is room), the new ones take the free slots, 0..3 first; the pixels a left-out colour or a slot 4 that changed
        /// colour reaches are worked out again.
        /// </summary>
        public void AssignSlots()
        {
            var totals = Totals();
            var order = Enumerable.Range(0, _colours.Count).Where(c => totals[c] > 0).OrderByDescending(c => totals[c]).ThenBy(c => c).ToList();
            Trimmed = order.Count > BlendInfoFile.SlotsPerCell;
            foreach (int c in order.Take(BlendInfoFile.SlotsPerCell)) _kept.Add(_colours[c]);

            for (int k = 0; k < Slots.Length; k++)
            {
                bool left = _fileSlots[k] != 0 && !_kept.Contains(_fileSlots[k]) && totals[_colours.IndexOf(_fileSlots[k])] > 0;
                Slots[k] = left ? 0 : _fileSlots[k];
            }

            foreach (uint colour in _colours.Where(c => _kept.Contains(c) && !Slots.Contains(c))) Slots[FreeSlot()] = colour;

            MarkAgain(newSlot4: Slots[4] != 0 && Slots[4] != _fileSlots[4]);
        }

        /// <summary>
        /// The first free slot, 0..3 before the remainder's slot 4, else the first holding a file colour without weight (one of the two is there: at
        /// most as many colours are kept as there are slots).
        /// </summary>
        int FreeSlot()
        {
            for (int k = 0; k < Slots.Length; k++)
                if (Slots[k] == 0) return k;

            for (int k = 0; k < Slots.Length; k++)
                if (!_kept.Contains(Slots[k])) return k;

            throw new InvalidOperationException("No free blend slot.");
        }

        /// <summary>
        /// Each colour's weight over the cell (a pixel no patch owns counts its file bytes, at the same scale).
        /// </summary>
        long[] Totals()
        {
            var totals = new long[_colours.Count];
            Span<int> bytes = stackalloc int[BlendInfoFile.SlotsPerCell];
            for (int p = 0; p < Count; p++)
            {
                if (_weights[p] is { } w)
                {
                    for (int c = 0; c < w.Length; c++) totals[c] += w[c];
                    continue;
                }

                FileBytes(p, bytes);
                for (int k = 0; k < bytes.Length; k++)
                    if (_fileSlots[k] != 0) totals[_colours.IndexOf(_fileSlots[k])] += bytes[k] * 255L;
            }

            return totals;
        }

        /// <summary>
        /// Marks for working out again each pixel no patch owns whose file bytes give weight to a left-out colour, or (when slot 4 took a colour the
        /// file's did not name) leave a remainder for slot 4; their weights are the file's.
        /// </summary>
        void MarkAgain(bool newSlot4)
        {
            Span<int> bytes = stackalloc int[BlendInfoFile.SlotsPerCell];
            for (int p = 0; p < Count; p++)
            {
                if (_again[p]) continue;

                FileBytes(p, bytes);
                bool reach = newSlot4 && bytes[4] > 0;
                for (int k = 0; k < bytes.Length && !reach; k++) reach = bytes[k] > 0 && _fileSlots[k] != 0 && !_kept.Contains(_fileSlots[k]);
                if (!reach) continue;

                _again[p] = true;
                _weights[p] = FileWeights(p);
            }
        }

        /// <summary>
        /// The blend and biome pixels: the file's, and for each pixel worked out again its weights in the slots, rounded to bytes summing to 255,
        /// the largest naming its biome.
        /// </summary>
        public void Quantize()
        {
            BlendBytes = new byte[Count * 4];
            BiomeColours = new uint[Count];
            Span<int> q = stackalloc int[BlendInfoFile.SlotsPerCell];
            for (int p = 0; p < Count; p++)
            {
                if (!_again[p])
                {
                    _files.Blend.AsSpan(PixelOffset(p), 4).CopyTo(BlendBytes.AsSpan(p * 4));
                    BiomeColours[p] = _files.BiomePixel(_column0 + p % _side, _row0 + p / _side);
                    continue;
                }

                SlotBytes(_weights[p]!, q);
                for (int k = 0; k < 4; k++) BlendBytes[p * 4 + k] = (byte)q[k];
                BiomeColours[p] = Slots[Heaviest(q)];
            }
        }

        /// <summary>
        /// Weights <paramref name="w"/> as bytes per slot summing to 255 (largest remainders rounded up; the slots in use only).
        /// </summary>
        void SlotBytes(int[] w, Span<int> q)
        {
            Span<long> share = stackalloc long[BlendInfoFile.SlotsPerCell];
            long total = 0;
            for (int k = 0; k < share.Length; k++)
            {
                share[k] = Slots[k] == 0 ? 0 : w[_colours.IndexOf(Slots[k])];
                total += share[k];
            }

            if (total == 0) share[Heaviest(Slots)] = total = 1;

            int sum = 0;
            for (int k = 0; k < q.Length; k++) sum += q[k] = (int)(share[k] * 255 / total);
            for (; sum < 255; sum++) q[LargestRemainder(share, q, total)]++;
        }

        /// <summary>
        /// The slot in use whose share lost the most to rounding down with <paramref name="q"/> as it stands (one rounded up has lost less than
        /// nothing), the first on a tie.
        /// </summary>
        int LargestRemainder(ReadOnlySpan<long> share, ReadOnlySpan<int> q, long total)
        {
            int best = -1;
            long bestLeft = -1;
            for (int k = 0; k < q.Length; k++)
            {
                if (Slots[k] == 0) continue;

                long left = share[k] * 255 - q[k] * total;
                if (left > bestLeft) (best, bestLeft) = (k, left);
            }

            return best;
        }

        /// <summary>
        /// The slot with the largest value in use, the first on a tie.
        /// </summary>
        int Heaviest(ReadOnlySpan<int> q)
        {
            int best = -1;
            for (int k = 0; k < q.Length; k++)
                if (Slots[k] != 0 && (best < 0 || q[k] > q[best])) best = k;

            return Math.Max(best, 0);
        }

        /// <summary>
        /// The first slot in use.
        /// </summary>
        static int Heaviest(uint[] slots) => Math.Max(0, Array.FindIndex(slots, s => s != 0));
    }

    #endregion
}
