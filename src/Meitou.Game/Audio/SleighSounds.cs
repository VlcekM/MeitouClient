using System.Numerics;
using Meitou.Data.Audio;
using Meitou.Simulation;

namespace Meitou.Game.Audio;

/// <summary>
/// One-shot Santa calls and intermittent sleigh bells within earshot of the team.
/// </summary>
sealed class SleighSounds
{
    /// <summary>
    /// Three laughs followed by the sleigh bell rhythm. Decode on first use.
    /// </summary>
    readonly WwisePcm?[] _clips = new WwisePcm?[4];

    /// <summary>
    /// Last call consumed, including calls outside listening range.
    /// </summary>
    int? _laugh;

    /// <summary>
    /// Seconds of moving flight until the next bells.
    /// </summary>
    double _delay = 4;

    /// <summary>
    /// Only advance the bell timer while travelling. Use wall time so accelerated gameplay cannot overlap cues.
    /// </summary>
    internal void Update(GameHost host, WwisePlayer player, Vector3 ears, double seconds)
    {
        var snapshot = host.Session.CurrentSnapshot;
        var state = snapshot.Rules.Christmas;
        bool call = _laugh.HasValue && _laugh != state.Laugh;
        _laugh = state.Laugh;
        int parts = host.Session.ChristmasParts;
        if (state.Rider is not { } rider || (parts & ChristmasState.Sleigh) == 0) return;
        if (host.Characters.CurrentOf(snapshot, rider) is not { } pilot) return;

        var delta = pilot.Position - ears;
        float reach = 2 * snapshot.Rules.ChatLocalRadius;
        float distance = new Vector2(delta.X, delta.Z).Length();
        if (distance >= reach) return;

        float gain = -Math.Max(0, distance / reach - .25f) * 40;
        if (call && (parts & ChristmasState.Calls) != 0) Play(player, Random.Shared.Next(3), gain);
        if ((parts & ChristmasState.Bells) == 0) return;
        if (host.Session.Simulation.IsPaused || state.Altitude == 0 || !host.Characters.SleighMoving(pilot)) return;

        _delay -= seconds;
        if (_delay > 0) return;

        Play(player, 3, gain - 5);
        _delay = Random.Shared.Next(7, 15);
    }

    /// <summary>
    /// The listener distance is already accounted for in the gain.
    /// </summary>
    void Play(WwisePlayer player, int index, float gain)
    {
        string key = $"Christmas.Sleigh{index}.wav";
        if (_clips[index] is null)
        {
            using var stream = typeof(SleighSounds).Assembly.GetManifestResourceStream(key);
            if (stream is null) return;

            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            _clips[index] = WwisePcm.TryRead(data);
        }

        if (_clips[index] is { } sound) player.PostLoose(key, sound, 0, gain, placed: false);
    }
}
