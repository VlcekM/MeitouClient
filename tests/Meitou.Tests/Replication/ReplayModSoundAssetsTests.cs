using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replays;

namespace Meitou.Tests.Replication;

/// <summary>
/// Single-player instant replay and replay playback must share <see cref="IModSoundAssets"/> so loose <c>.wav</c> mod sounds are not dropped by
/// <see cref="WorldEventCollector"/> and resolve back to their file paths on playback (#4507, #4691).
/// </summary>
public class ReplayModSoundAssetsTests
{
    sealed class FakeModSoundAssets(string fullPath, string wireId) : IModSoundAssets
    {
        public string? IdOf(string path) => string.Equals(path, fullPath, StringComparison.OrdinalIgnoreCase) ? wireId : null;
        public string? PathOf(string id) => string.Equals(id, wireId, StringComparison.Ordinal) ? fullPath : null;
    }

    [Fact]
    public void Recorder_wires_mod_sound_assets_and_round_trips_loose_wav_through_replay_decoder()
    {
        string wavPath = Path.Combine(Path.GetTempPath(), "pza_test_mod", "sounds", "beep.wav");
        var assets = new FakeModSoundAssets(wavPath, "pza.test/sounds/beep.wav");

        using var scene = new ReplicaScene();
        scene.Perform(1);
        scene.World.RunTicks(1);

        var buffer = new ReplayBuffer();
        using var recorder = new WorldReplayRecorder(buffer) { BufferEnabled = true, SoundAssets = assets };

        // First capture attaches the collector and sets its Assets.
        recorder.CaptureIfDue(scene.World);
        Assert.NotNull(scene.World.EventCollector);
        Assert.Same(assets, scene.World.EventCollector!.Assets);

        // Post a loose .wav mod sound and capture the next tick.
        scene.World.PostSound(new PostedSound(wavPath), CharacterId.None, new Vector3(10f, 0f, 20f));
        scene.World.RunTicks(1);
        recorder.CaptureIfDue(scene.World);

        using var source = buffer.Snapshot(new ReplayMetadata { Name = "Test", SeatId = scene.First.Id });
        Assert.NotNull(source);
        Assert.True(source!.FrameCount >= 2);

        var decoder = new ReplayDecoder(source, records: null, soundAssets: assets);
        var decodedSounds = new List<SoundWorldEvent>();
        for (int i = 0; i < source.FrameCount; i++)
        {
            foreach (var ev in decoder.DecodeTo(i, collectEvents: true))
                if (ev is SoundWorldEvent s) decodedSounds.Add(s);
        }

        Assert.Contains(decodedSounds, s => s.Sound.Posted is { } p && string.Equals(p.Event, wavPath, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Recorder_preserves_existing_collector_assets_when_already_set()
    {
        string wavPath = Path.Combine(Path.GetTempPath(), "pza_test_mod", "sounds", "beep.wav");
        var existingAssets = new FakeModSoundAssets(wavPath, "pza.hub/sounds/beep.wav");
        var recorderAssets = new FakeModSoundAssets(wavPath, "pza.replay/sounds/beep.wav");

        using var scene = new ReplicaScene();
        scene.Perform(1);
        scene.World.RunTicks(1);

        var collector = new WorldEventCollector(scene.World) { Assets = existingAssets };
        var buffer = new ReplayBuffer();
        using var recorder = new WorldReplayRecorder(buffer) { BufferEnabled = true, SoundAssets = recorderAssets };

        recorder.CaptureIfDue(scene.World);

        Assert.Same(collector, scene.World.EventCollector);
        Assert.Same(existingAssets, scene.World.EventCollector!.Assets);
    }
}
