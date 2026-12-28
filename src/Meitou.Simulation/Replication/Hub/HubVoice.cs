using System.Diagnostics;
using System.Numerics;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Where one speaker's voice frames go, as the tick thread last worked it out; the transport's thread relays by it between ticks.
/// </summary>
/// <param name="Identity">The speaker's identity, for the packet rate.</param>
/// <param name="Seat">The speaker's seat number.</param>
/// <param name="Tag">The speaker's sender tag.</param>
/// <param name="Speaker">The speaking character.</param>
/// <param name="Position">Where the character stood.</param>
/// <param name="Recipients">The links of the players who hear it.</param>
/// <param name="MadeAt">Stopwatch time the route was made.</param>
sealed record VoiceRoute(string Identity, int Seat, string Tag, CharacterId Speaker, Vector3 Position, IConnection[] Recipients, long MadeAt);

/// <summary>
/// The server's proximity voice relay (docs/replication.md "Proximity voice chat"). The tick thread works out who hears each speaker (seated, not
/// muted, in earshot, and faction privacy under camera leash in Clans mode) as a <see cref="VoiceRoute"/>; the transport's thread relays the opaque
/// Opus frames by it as they arrive, so a long tick does not hold speech back. A speaker without a route, or on a transport that only queues, is
/// relayed from the tick thread. Works while the world is paused.
/// </summary>
sealed class HubVoice(HubSettings settings, HubModeration moderation, HubChat chat) : IDisposable
{
    #region Relay

    /// <summary>
    /// Serialises each relayed voice frame once for all recipients (under <see cref="_relayGate"/>).
    /// </summary>
    readonly WireWriter _writer = new(768);

    /// <summary>
    /// Reads the frames taken on the transport's thread (under <see cref="_relayGate"/>).
    /// </summary>
    readonly WireReader _reader = new();

    /// <summary>
    /// Per-identity token buckets guarding against voice packet floods (under <see cref="_relayGate"/>).
    /// </summary>
    readonly Dictionary<string, (double Left, long At)> _rates = [];

    /// <summary>
    /// Guards the relay's buffers and rates between the tick thread and the transports' threads.
    /// </summary>
    readonly Lock _relayGate = new();

    /// <summary>
    /// Set by <see cref="Dispose"/>: a transport's thread may still hand over a frame after it.
    /// </summary>
    bool _disposed;

    /// <summary>
    /// Relays one voice frame from <paramref name="client"/> that came through the receive queue (tick thread), and routes the ones after it.
    /// </summary>
    public void Receive(World world, HubClient client, IReadOnlyList<HubClient> clients, ushort sequence, ReadOnlySpan<byte> payload)
    {
        var route = MakeRoute(world, client, clients);
        client.VoiceRoute = route;
        if (route is null) return;

        client.Connection.UnreliableReceived ??= message => RelayNow(client, message);
        lock (_relayGate) Relay(route, sequence, payload);
    }

    /// <summary>
    /// Relays a voice frame on the transport's thread; false (left to the receive queue) for anything else, an unreadable frame, or a speaker without
    /// a fresh route.
    /// </summary>
    bool RelayNow(HubClient client, ReadOnlySpan<byte> message)
    {
        if (message.Length == 0 || message[0] != (byte)ClientMessage.Voice) return false;
        if (client.VoiceRoute is not { } route || Stopwatch.GetElapsedTime(route.MadeAt).TotalSeconds > RouteSeconds) return false;

        using var copy = PooledMessage.Copy(message[1..]);
        lock (_relayGate)
        {
            try
            {
                _reader.Reset(copy.Memory);
                var (sequence, payload) = HubProtocol.ReadClientVoice(_reader);
                Relay(route, sequence, payload);
                return true;
            }
            catch (WireException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Sends one frame to the route's recipients unless its speaker sends too fast (caller holds <see cref="_relayGate"/>).
    /// </summary>
    void Relay(VoiceRoute route, ushort sequence, ReadOnlySpan<byte> payload)
    {
        if (_disposed || !TakeRate(route.Identity)) return;

        _spoke[route.Identity] = Stopwatch.GetTimestamp();
        _writer.Reset();
        HubProtocol.WriteServerVoice(_writer, route.Seat, route.Tag, route.Speaker, route.Position, sequence, payload);
        var frame = _writer.Written;
        foreach (var recipient in route.Recipients) recipient.TrySendUnreliable(frame);
    }

    /// <summary>
    /// Releases the wire buffer.
    /// </summary>
    public void Dispose()
    {
        lock (_relayGate)
        {
            _disposed = true;
            _writer.Dispose();
        }
    }

    #endregion

    #region Routes

    /// <summary>
    /// Seconds a route is relayed by without the tick thread renewing it (a stalled server keeps relaying that long).
    /// </summary>
    const double RouteSeconds = 5;

    /// <summary>
    /// Seconds after a speaker's last frame its route is no longer renewed.
    /// </summary>
    const double SpeakingSeconds = 2;

    /// <summary>
    /// Seconds between two renewals of the speakers' routes.
    /// </summary>
    const double RefreshSeconds = 0.05;

    /// <summary>
    /// Margin factor applied to camera view distance when deciding whether a recipient's camera is close enough to receive voice packets, so voices
    /// fade out smoothly at <see cref="HubSettings.VoiceRadius"/> rather than cutting off abruptly when panning.
    /// </summary>
    const float CameraMargin = 1.5f;

    /// <summary>
    /// When each identity's last frame was relayed (under <see cref="_relayGate"/>).
    /// </summary>
    readonly Dictionary<string, long> _spoke = [];

    /// <summary>
    /// Reusable set of nearby human faction indices for one route.
    /// </summary>
    readonly HashSet<int> _nearFactions = [];

    /// <summary>
    /// Stopwatch time the routes were last renewed.
    /// </summary>
    long _refreshedAt;

    /// <summary>
    /// Renews the routes of the players speaking now and drops the others' (tick thread, once a frame).
    /// </summary>
    public void Refresh(World world, IReadOnlyList<HubClient> clients)
    {
        long now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_refreshedAt, now).TotalSeconds < RefreshSeconds) return;

        _refreshedAt = now;
        foreach (var client in clients)
        {
            if (client.VoiceRoute is not { } route) continue;

            client.VoiceRoute = Speaking(route.Identity, now) ? MakeRoute(world, client, clients) : null;
        }
    }

    /// <summary>
    /// Forgets every route (the clients join another world).
    /// </summary>
    public static void DropRoutes(IReadOnlyList<HubClient> clients)
    {
        foreach (var client in clients) client.VoiceRoute = null;
    }

    /// <summary>
    /// Whether <paramref name="identity"/> had a frame relayed within <see cref="SpeakingSeconds"/>.
    /// </summary>
    bool Speaking(string identity, long now)
    {
        lock (_relayGate)
            return _spoke.TryGetValue(identity, out long at) && Stopwatch.GetElapsedTime(at, now).TotalSeconds <= SpeakingSeconds;
    }

    /// <summary>
    /// Who hears <paramref name="client"/> now; null when it may not speak or has no living character to speak from.
    /// </summary>
    VoiceRoute? MakeRoute(World world, HubClient client, IReadOnlyList<HubClient> clients)
    {
        if (!settings.VoiceEnabled || settings.VoiceRadius <= 0) return null;
        if (client.Phase != ClientPhase.Active || client.Seat is not { AwaitingRules: false } seat || client.PlayerId is not { } identity) return null;
        if (moderation.IsMuted(identity) || Speaker(world, seat) is not { } speaker) return null;

        bool enforceFaction = world.Players.Mode == PlayerMode.FreeClans && world.Settings.Server?.ForceCameraLeashFor(world.Players.Mode) == true;
        if (enforceFaction) FillNearFactions(world, speaker.Position, settings.VoiceRadius);

        float radiusSq = settings.VoiceRadius * settings.VoiceRadius;
        float camRadiusSq = radiusSq * (CameraMargin * CameraMargin);
        var recipients = new List<IConnection>();
        foreach (var other in HubChat.Seated(clients))
        {
            if (ReferenceEquals(other, client)) continue;
            if (CanHear(world, other, speaker.Position, radiusSq, camRadiusSq, enforceFaction)) recipients.Add(other.Connection);
        }

        return new VoiceRoute(identity, seat.Id, chat.TagOf(identity), speaker.Id, speaker.Position, [.. recipients], Stopwatch.GetTimestamp());
    }

    #endregion

    #region Proximity and rate

    /// <summary>
    /// Resolves the speaking character of <paramref name="seat"/>: its first living selected character (as <see cref="HubChat.Speaker"/>), falling
    /// back to the faction's first living character so momentarily deselecting does not cut off speech mid-sentence.
    /// </summary>
    static CharacterSnapshot? Speaker(World world, PlayerSeat seat)
    {
        if (HubChat.Speaker(world, seat) is { } selected) return selected;

        foreach (var c in world.Snapshot.Characters)
        {
            if (c.IsPlayer && c.Faction == seat.Faction.Index && HubChat.Living(world, c.Id)) return c;
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="recipient"/> should receive a voice frame originating at <paramref name="origin"/>: their camera or active speaker
    /// must be within earshot, and under camera leash in Clans mode non-admins must also have a living faction character within voice radius.
    /// </summary>
    bool CanHear(World world, HubClient recipient, Vector3 origin, float radiusSq, float camRadiusSq, bool enforceFaction)
    {
        var seat = recipient.Seat!;
        if (enforceFaction && !recipient.IsAdmin && !_nearFactions.Contains(seat.Faction.Index)) return false;

        var view = seat.ViewPosition ?? recipient.FallbackView;
        if (view is { } v && HorizontalDistanceSquared(v, origin) <= camRadiusSq) return true;

        var listener = Speaker(world, seat);
        return listener is not null && HorizontalDistanceSquared(listener.Position, origin) <= radiusSq;
    }

    /// <summary>
    /// Populates <see cref="_nearFactions"/> with every human faction that has a living player character within <paramref name="radius"/> (XZ) of
    /// <paramref name="origin"/>.
    /// </summary>
    void FillNearFactions(World world, Vector3 origin, float radius)
    {
        _nearFactions.Clear();
        float radiusSq = radius * radius;
        foreach (var c in world.Snapshot.Characters)
        {
            if (!c.IsPlayer || _nearFactions.Contains(c.Faction) || !HubChat.Living(world, c.Id)) continue;
            if (HorizontalDistanceSquared(c.Position, origin) <= radiusSq) _nearFactions.Add(c.Faction);
        }
    }

    /// <summary>
    /// Squared horizontal (XZ) distance between <paramref name="a"/> and <paramref name="b"/>.
    /// </summary>
    static float HorizontalDistanceSquared(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X, dz = a.Z - b.Z;
        return dx * dx + dz * dz;
    }

    /// <summary>
    /// Consumes one token from <paramref name="identity"/>'s voice rate bucket; false when sending faster than allowed (caller holds
    /// <see cref="_relayGate"/>).
    /// </summary>
    bool TakeRate(string identity)
    {
        long now = Stopwatch.GetTimestamp();
        double burst = Math.Max(1, settings.VoiceBurst);
        var (left, at) = _rates.GetValueOrDefault(identity, (burst, now));
        double refill = Stopwatch.GetElapsedTime(at, now).TotalSeconds * Math.Max(1, settings.VoiceRatePerSecond);
        left = Math.Min(burst, left + (double.IsFinite(refill) ? refill : burst));
        if (left < 1)
        {
            _rates[identity] = (left, now);
            return false;
        }

        _rates[identity] = (left - 1, now);
        return true;
    }

    #endregion
}
