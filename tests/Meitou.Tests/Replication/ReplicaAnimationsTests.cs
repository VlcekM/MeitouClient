using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Session;

namespace Meitou.Tests.Replication;

/// <summary>
/// Unit tests for <see cref="ReplicaAnimations"/> remote shadow animation speed and held-clip selection.
/// </summary>
public sealed class ReplicaAnimationsTests
{
    const uint New = 0x10;
    const float TickSeconds = 0.05f;

    static FcsRecord Record(string id, string name, FcsRecordType type) =>
        new() { StringId = id, Flags = New, Name = name, RecordType = type };

    static (AnimationLibrary Library, AnimationLengths Lengths, int RunClip, int RideClip) MakeLibrary()
    {
        var run = Record("1-anim.mod", "run lower", FcsRecordType.Animation);
        run.Strings["anim name"] = "run_lower";
        run.Strings["layer"] = "lower";
        run.Floats["move speed"] = 80;
        run.Floats["min speed"] = 1;
        run.Floats["max speed"] = 200;
        run.Floats["play speed"] = 1;
        run.Floats["L leg damage min"] = 0;
        run.Floats["L leg damage max"] = 100;
        run.Floats["R leg damage min"] = 0;
        run.Floats["R leg damage max"] = 100;
        run.Bools["loop"] = true;
        run.Bools["unarmed"] = true;
        run.Ints["is combat mode"] = 2;
        run.Ints["stealth mode"] = 2;
        run.Ints["has weapon L"] = 2;
        run.Ints["has weapon R"] = 2;

        var ride = Record("2-anim.mod", "ride stance", FcsRecordType.Animation);
        ride.Strings["anim name"] = "ride_stance";
        ride.Strings["layer"] = "all";
        ride.Floats["play speed"] = 1;
        ride.Bools["loop"] = true;
        ride.Bools["unarmed"] = true;
        ride.Ints["is combat mode"] = 2;
        ride.Ints["stealth mode"] = 2;
        ride.Ints["has weapon L"] = 2;
        ride.Ints["has weapon R"] = 2;

        var file = new FcsFile();
        file.Records.Add(run);
        file.Records.Add(ride);

        var db = new GameDatabase();
        db.Apply(file, "test.mod");

        var library = AnimationLibrary.FromDatabase(db);
        var lengths = new AnimationLengths().Add("run_lower", 0.8f).Add("ride_stance", 1.2f);
        return (library, lengths, library.IndexOf("run lower"), library.IndexOf("ride stance"));
    }

    static WorldSnapshot Frame(long tick, params CharacterSnapshot[] characters) =>
        new(tick, characters)
        {
            Clock = new ClockView { TickSeconds = TickSeconds },
        };

    [Fact]
    public void Moving_remote_character_with_drawn_pose_or_held_clip_keeps_held_clip_instead_of_sprint_gait()
    {
        var (library, lengths, runClip, rideClip) = MakeLibrary();
        Assert.True(runClip >= 0 && rideClip >= 0);

        var driver = new ReplicaAnimations(library, lengths, rigs: null);
        var riderId = new CharacterId(0, 1);
        var heldId = new CharacterId(1, 1);
        var walkerId = new CharacterId(2, 1);

        var rideIntent = new AnimationIntent { HeldClip = rideClip, HeldRate = 1 };
        var walkIntent = new AnimationIntent();

        WorldSnapshot Step(long tick, float x) => Frame(
            tick,
            new CharacterSnapshot
            {
                Id = riderId,
                Position = new Vector3(x, 0, 0),
                DrawnPose = new ModClipPose(new Vector3(x, 1, 0), Quaternion.Identity),
                AnimationIntent = rideIntent,
            },
            new CharacterSnapshot
            {
                Id = heldId,
                Position = new Vector3(x, 0, 5),
                HeldBy = CarrierId.Of("mod.vehicle", 1),
                AnimationIntent = rideIntent,
            },
            new CharacterSnapshot
            {
                Id = walkerId,
                Position = new Vector3(x, 0, 10),
                AnimationIntent = walkIntent,
            });

        // Advance several ticks at 80 units/s (4 units per 0.05s tick) so smoothed velocity settles well above MovingSpeed.
        var prev = Step(0, 0);
        WorldSnapshot shown = prev;
        for (int t = 1; t <= 10; t++)
        {
            var cur = Step(t, t * 4f);
            shown = driver.Take(cur, prev);
            prev = cur;
        }

        var rider = shown.Characters.Single(c => c.Id == riderId);
        var held = shown.Characters.Single(c => c.Id == heldId);
        var walker = shown.Characters.Single(c => c.Id == walkerId);

        Assert.Contains(rider.Animations, l => l.Definition == rideClip && l.Weight > 0.5f);
        Assert.DoesNotContain(rider.Animations, l => l.Definition == runClip);

        Assert.Contains(held.Animations, l => l.Definition == rideClip && l.Weight > 0.5f);
        Assert.DoesNotContain(held.Animations, l => l.Definition == runClip);

        Assert.Contains(walker.Animations, l => l.Definition == runClip && l.Weight > 0.5f);
        Assert.DoesNotContain(walker.Animations, l => l.Definition == rideClip);
    }

    [Fact]
    public void Boarding_while_sprinting_immediately_clears_smoothed_speed_for_held_clip()
    {
        var (library, lengths, runClip, rideClip) = MakeLibrary();
        var driver = new ReplicaAnimations(library, lengths, rigs: null);
        var id = new CharacterId(0, 1);

        var prev = Frame(0, new CharacterSnapshot { Id = id, Position = Vector3.Zero, AnimationIntent = new AnimationIntent() });
        WorldSnapshot shown = prev;
        for (int t = 1; t <= 8; t++)
        {
            var cur = Frame(t, new CharacterSnapshot { Id = id, Position = new Vector3(t * 4f, 0, 0), AnimationIntent = new AnimationIntent() });
            shown = driver.Take(cur, prev);
            prev = cur;
        }

        Assert.Contains(shown.Characters[0].Animations, l => l.Definition == runClip && l.Weight > 0.5f);

        // Next tick: character boards a moving carrier with DrawnPose + HeldClip while still moving at 80 units/s.
        var mounted = Frame(9, new CharacterSnapshot
        {
            Id = id,
            Position = new Vector3(36f, 0, 0),
            DrawnPose = new ModClipPose(new Vector3(36f, 1, 0), Quaternion.Identity),
            AnimationIntent = new AnimationIntent { HeldClip = rideClip, HeldRate = 1 },
        });
        shown = driver.Take(mounted, prev);

        Assert.Contains(shown.Characters[0].Animations, l => l.Definition == rideClip && l.Weight > 0);
    }
}
