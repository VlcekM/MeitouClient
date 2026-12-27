using System.Diagnostics;
using System.Globalization;
using Meitou.Data.Ui;

namespace Meitou.Game.Ui;

/// <summary>
/// Tracks the top-center PvP zone banner (<see cref="Simulation.Session.WorldRules.PvpZone"/>, docs/simulation.md "PvP zone"): stays visible while
/// the camera pivot is inside the server's PvP zone, and briefly shows a leaving notice when it moves back out. Real time, like
/// <see cref="BiomeBanner"/>; it changes nothing in the game.
/// </summary>
sealed class PvpZoneBanner(PlayerInterface player)
{
    #region State

    /// <summary>
    /// Seconds the leaving notice holds at full opacity before fading out, and its fade rates per second.
    /// </summary>
    const float LeaveHoldSeconds = 3.5f, FadeInRate = 4f, FadeOutRate = 1.2f;

    /// <summary>
    /// Epoch of the world currently tracked.
    /// </summary>
    long _worldEpoch;

    /// <summary>
    /// Raw <c>WorldRules.PvpZone</c> string from which <see cref="_zoneNames"/> was parsed.
    /// </summary>
    string _zoneSpec = "";

    /// <summary>
    /// Parsed biome group names belonging to the server's PvP zone (case-insensitive).
    /// </summary>
    readonly HashSet<string> _zoneNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the camera pivot was inside the PvP zone on the previous poll; null until the first valid poll of the world.
    /// </summary>
    bool? _wasInside;

    /// <summary>
    /// Remaining hold time (in seconds) of the leaving notice.
    /// </summary>
    float _leavingHold;

    /// <summary>
    /// Timestamp of the last <see cref="Poll"/> call; 0 before the first.
    /// </summary>
    long _lastAt;

    /// <summary>
    /// Whether the camera pivot is currently inside the PvP zone.
    /// </summary>
    internal bool Inside { get; private set; }

    /// <summary>
    /// Current biome group name while inside, or the name of the zone just left while the leaving notice shows.
    /// </summary>
    internal string ZoneName { get; private set; } = "";

    /// <summary>
    /// Current banner opacity (<c>0..1</c>).
    /// </summary>
    internal float Alpha { get; private set; }

    /// <summary>
    /// Whether the banner is visible right now.
    /// </summary>
    internal bool Shown => Alpha > 0.005f;

    /// <summary>
    /// Whether the banner is currently fading or counting down (so the Faithful HUD refreshes every frame).
    /// </summary>
    internal bool Animating => Inside ? Alpha < 0.999f : Shown;

    #endregion

    #region Frame

    /// <summary>
    /// Updates the banner state from the server's PvP zone rules and the biome group under the camera pivot.
    /// </summary>
    internal void Poll()
    {
        float dt = ElapsedSeconds();
        if (player.TitleOpen || player.CharacterEditor.EditorOpen || player.BiomeBanner.RegionAt is not { } regionAt)
        {
            Reset();
            return;
        }

        var snapshot = player.Session.CurrentSnapshot;
        string spec = snapshot.Viewer.Mode == Simulation.Player.PlayerMode.FreeClans ? snapshot.Rules.PvpZone : "";
        if (string.IsNullOrWhiteSpace(spec))
        {
            Reset();
            return;
        }

        SyncZoneNames(spec);
        if (_worldEpoch != player.Session.Epoch)
        {
            ResetForWorld(player.Session.Epoch);
        }

        var pivot = player.Session.Camera.Current.Target;
        if (regionAt(pivot.X, pivot.Z) is not { } here) return;

        StepState(here.Name, dt, spec);
    }

    /// <summary>
    /// Advances inside/leaving state and opacity for the region name <paramref name="regionName"/> under the camera pivot.
    /// </summary>
    void StepState(string regionName, float dt, string spec)
    {
        bool inside = _zoneNames.Contains(regionName);
        if (inside)
        {
            Inside = true;
            ZoneName = regionName;
            _leavingHold = 0f;
            _wasInside = true;
            Alpha = player.NoAnimations ? 1f : MathF.Min(1f, Alpha + dt * FadeInRate);
            return;
        }

        if (_wasInside == true)
        {
            Inside = false;
            if (ZoneName.Length == 0) ZoneName = spec;
            _leavingHold = LeaveHoldSeconds;
            Alpha = player.NoAnimations ? 1f : 0f;
        }

        _wasInside = false;
        if (_leavingHold > 0f)
        {
            _leavingHold -= dt;
            Alpha = player.NoAnimations ? 1f : MathF.Min(1f, Alpha + dt * FadeInRate);
        }
        else if (Alpha > 0f)
        {
            Alpha = player.NoAnimations ? 0f : MathF.Max(0f, Alpha - dt * FadeOutRate);
        }
    }

    /// <summary>
    /// Refreshes <see cref="_zoneNames"/> whenever <paramref name="spec"/> changes.
    /// </summary>
    void SyncZoneNames(string spec)
    {
        if (string.Equals(_zoneSpec, spec, StringComparison.Ordinal)) return;

        _zoneSpec = spec;
        _zoneNames.Clear();
        foreach (string entry in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            _zoneNames.Add(entry);
    }

    /// <summary>
    /// Real seconds since the previous poll, clamped so frame stalls do not skip fades.
    /// </summary>
    float ElapsedSeconds()
    {
        long now = Stopwatch.GetTimestamp();
        float dt = _lastAt == 0 ? 0f : MathF.Min((float)Stopwatch.GetElapsedTime(_lastAt, now).TotalSeconds, 0.25f);
        _lastAt = now;
        return dt;
    }

    /// <summary>
    /// Clears banner state when entering a new world epoch so spawning outside never fires a leaving notice.
    /// </summary>
    void ResetForWorld(long epoch)
    {
        _worldEpoch = epoch;
        _wasInside = null;
        Inside = false;
        ZoneName = "";
        _leavingHold = 0f;
        Alpha = 0f;
    }

    /// <summary>
    /// Clears all displayed state (title screen, character editor, or no PvP zone configured).
    /// </summary>
    void Reset()
    {
        _wasInside = null;
        Inside = false;
        ZoneName = "";
        _leavingHold = 0f;
        Alpha = 0f;
    }

    #endregion

    #region Faithful banner

    /// <summary>
    /// The Faithful banner's widget names (<see cref="Multiplayer.MultiplayerLayouts.PvpZoneBanner"/>).
    /// </summary>
    const string BannerRoot = "PvpZoneBanner", BannerTitle = "PvpZoneTitle";

    /// <summary>
    /// Text colours used on the dark <c>Kenshi_FloatingPanelSkin</c> plate.
    /// </summary>
    const string InsideInk = "0.88 0.39 0.30", LeavingInk = "0.66 0.72 0.45";

    /// <summary>
    /// The Faithful banner's layout, expanded once.
    /// </summary>
    MyGuiLayout? _bannerLayout;

    /// <summary>
    /// Adds the click-through Faithful HUD banner at <paramref name="nextY"/> when shown and advances <paramref name="nextY"/>.
    /// </summary>
    internal void AddBanner(List<UiControl> controls, ref float nextY)
    {
        if (!Shown) return;

        _bannerLayout ??= MyGuiTemplates.Expand(Multiplayer.MultiplayerLayouts.PvpZoneBanner(), player.UiResources);
        var b = new UiBindings();
        if (_bannerLayout.Find(BannerRoot) is { } rootWidget)
        {
            b.RelativePositions[rootWidget] = rootWidget.Position with { Y = nextY };
            b.Properties[BannerRoot] = new Dictionary<string, string>
            {
                ["Alpha"] = Math.Clamp(Alpha, 0f, 1f).ToString(CultureInfo.InvariantCulture),
                ["NeedMouse"] = "false",
            };
        }

        b.Text[BannerTitle] = Inside
            ? Loc.Tr("PvP zone: {1}", ZoneName)
            : Loc.Tr("Left PvP zone: {1}", ZoneName);
        b.Properties[BannerTitle] = new Dictionary<string, string>
        {
            ["NeedMouse"] = "false",
            ["TextColour"] = Inside ? InsideInk : LeavingInk,
        };

        var arranged = MyGuiPresentation.Arrange(_bannerLayout, player.Width, player.Height, b, player.UiResources.Layers);
        controls.AddRange(arranged.Select(c => c with { Pickable = false }));
        if (_bannerLayout.Find(BannerRoot) is { } placed) nextY += placed.Position.Height + CarryOfferBanner.FaithfulBannerGap;
    }

    #endregion
}
