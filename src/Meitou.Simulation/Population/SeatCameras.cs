using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Population;

/// <summary>
/// The seats' cameras on a server (docs/simulation.md "Server scaling", <b>Engine</b>): where each seat last looked (<see cref="FocusCommand"/>
/// carries the seat), and which of them count. A camera counts while it is within <see cref="ServerScaling.CameraLeash"/> of a character of its
/// own seat's faction; one beyond it loads nothing and keeps no spawn away.
/// </summary>
sealed class SeatCameras
{
    /// <summary>
    /// One seat's camera: where it looked last, the zone its 3 x 3 block is centred on, and whether it counted at the last look.
    /// </summary>
    sealed class Camera
    {
        /// <summary>
        /// The last focus the seat sent.
        /// </summary>
        public Vector3 Focus;

        /// <summary>
        /// The zone the seat's block is centred on (null: none yet); it moves as the original's does (<see cref="ZoneActivation.Recentres"/>).
        /// </summary>
        public ZoneCoordinate? Centre;

        /// <summary>
        /// Whether the camera was within the leash at the last <see cref="Look"/>.
        /// </summary>
        public bool Counts;
    }

    /// <summary>
    /// The cameras by seat.
    /// </summary>
    readonly Dictionary<int, Camera> _cameras = [];

    /// <summary>
    /// The foci of the cameras that counted at the last look.
    /// </summary>
    readonly List<Vector3> _counting = [];

    /// <summary>
    /// The zones the counting cameras are in.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _viewZones = [];

    /// <summary>
    /// The foci of the cameras that counted at the last <see cref="Look"/>.
    /// </summary>
    public IReadOnlyList<Vector3> Counting => _counting;

    /// <summary>
    /// Notes where <paramref name="seat"/>'s camera looks.
    /// </summary>
    public void Note(int seat, Vector3 focus)
    {
        if (!_cameras.TryGetValue(seat, out var camera)) _cameras[seat] = camera = new Camera();

        camera.Focus = focus;
    }

    /// <summary>
    /// Where <paramref name="seat"/>'s camera looked last (null: it has sent no focus).
    /// </summary>
    public Vector3? FocusOf(int seat) => _cameras.TryGetValue(seat, out var camera) ? camera.Focus : null;

    /// <summary>
    /// Whether a seat of faction <paramref name="faction"/> has sent a focus since the world was made or loaded.
    /// </summary>
    public bool Looked(World world, int faction)
    {
        foreach (int seatId in _cameras.Keys)
        {
            if (world.Players.Seat(seatId) is { } seat && seat.Faction.Exists && seat.Faction.Index == faction) return true;
        }

        return false;
    }

    /// <summary>
    /// Works out which cameras count: those within <paramref name="leash"/> of a character of their seat's faction (<paramref name="anchors"/>).
    /// </summary>
    public void Look(World world, ZoneAnchors anchors, float leash)
    {
        _counting.Clear();
        _viewZones.Clear();
        foreach (var (seatId, camera) in _cameras)
        {
            camera.Counts = world.Players.Seat(seatId) is { } seat && seat.Faction.Exists && anchors.NearOwn(seat.Faction.Index, camera.Focus, leash);
            if (!camera.Counts) continue;

            _counting.Add(camera.Focus);
            _viewZones.Add(WorldLayout.ZoneOf(camera.Focus.X, camera.Focus.Z));
        }
    }

    /// <summary>
    /// Whether seat <paramref name="seat"/>'s camera counted at the last look.
    /// </summary>
    public bool Counts(int seat) => _cameras.TryGetValue(seat, out var camera) && camera.Counts;

    /// <summary>
    /// Whether a counting camera is in <paramref name="zone"/>: the sector in view, where nothing is made.
    /// </summary>
    public bool InView(ZoneCoordinate zone) => _viewZones.Contains(zone);

    /// <summary>
    /// Freeze the current camera exclusions for sector builds on the population worker.
    /// </summary>
    internal HashSet<ZoneCoordinate> CopyViewZones() => new(_viewZones);

    /// <summary>
    /// Adds the 3 x 3 block round each counting camera but seat <paramref name="exceptSeat"/>'s to <paramref name="zones"/>, each block centred as the
    /// original's is (it moves once its camera strays <see cref="ZoneActivation.RecentreDistance"/> from the centre).
    /// </summary>
    public void AddBlocks(int exceptSeat, HashSet<ZoneCoordinate> zones)
    {
        foreach (var (seatId, camera) in _cameras)
        {
            if (seatId == exceptSeat || !camera.Counts) continue;

            if (ZoneActivation.Recentres(camera.Centre, camera.Focus)) camera.Centre = WorldLayout.ZoneOf(camera.Focus.X, camera.Focus.Z);

            var centre = camera.Centre!.Value;
            for (int x = centre.X - 1; x <= centre.X + 1; x++)
            {
                for (int y = centre.Y - 1; y <= centre.Y + 1; y++)
                    zones.Add(new ZoneCoordinate(x, y));
            }
        }
    }
}
