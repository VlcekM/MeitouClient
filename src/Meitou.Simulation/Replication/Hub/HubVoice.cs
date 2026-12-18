using System.Diagnostics;
using System.Numerics;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The server's proximity voice relay (docs/replication.md "Proximity voice chat"), on the tick thread beside <see cref="HubChat"/> (so it works
/// while the world is paused): verifies the sender is seated, not muted and within its packet rate, locates the speaker character, filters nearby
/// recipients by proximity (and faction privacy under camera leash in Clans mode), and relays opaque Opus frames unreliably.
/// </summary>
sealed class HubVoice(HubSettings settings, HubModeration moderation, HubChat chat) : IDisposable
{
    #region Relay

    /// <summary>
    /// Margin factor applied to camera view distance when deciding whether a recipient's camera is close enough to receive voice packets, so voices
    /// fade out smoothly at <see cref="HubSettings.VoiceRadius"/> rather than cutting off abruptly when panning.
    /// </summary>
    const float CameraMargin = 1.5f;

    /// <summary>
    /// Buffer used to serialise each relayed voice frame once for all recipients.
    /// </summary>
    readonly WireWriter _writer = new(768);

    /// <summary>
    /// Per-identity token buckets guarding against voice packet floods.
    /// </summary>
    readonly Dictionary<string, (double Left, long At)> _rates = [];

    /// <summary>
    /// Reusable set of nearby human faction indices for one relay call.
    /// </summary>
    readonly HashSet<int> _nearFactions = [];

    /// <summary>
    /// Relays one voice frame from <paramref name="client"/> to nearby seated recipients.
    /// </summary>
    public void Receive(World world, HubClient client, IReadOnlyList<HubClient> clients, ushort sequence, ReadOnlySpan<byte> payload)
    {
        if (!settings.VoiceEnabled || settings.VoiceRadius <= 0) return;
        if (client.Seat is not { } seat || client.PlayerId is not { } identity) return;
        if (moderation.IsMuted(identity) || !TakeRate(identity)) return;
        if (Speaker(world, seat) is not { } speaker) return;

        _writer.Reset();
        HubProtocol.WriteServerVoice(_writer, seat.Id, chat.TagOf(identity), speaker.Id, speaker.Position, sequence, payload);
        var frame = _writer.Written;

        bool enforceFaction = world.Players.Mode == PlayerMode.FreeClans && world.Settings.Server?.ForceCameraLeash == true;
        if (enforceFaction) FillNearFactions(world, speaker.Position, settings.VoiceRadius);

        float radiusSq = settings.VoiceRadius * settings.VoiceRadius;
        float camRadiusSq = radiusSq * (CameraMargin * CameraMargin);
        foreach (var other in HubChat.Seated(clients))
        {
            if (ReferenceEquals(other, client)) continue;
            if (!CanHear(world, other, speaker.Position, radiusSq, camRadiusSq, enforceFaction)) continue;

            other.Connection.TrySendUnreliable(frame);
        }
    }

    /// <summary>
    /// Releases the wire buffer.
    /// </summary>
    public void Dispose() => _writer.Dispose();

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
    /// Consumes one token from <paramref name="identity"/>'s voice rate bucket; false when sending faster than allowed.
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
