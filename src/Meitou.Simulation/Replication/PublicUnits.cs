using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Weather;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The units of a character's public members (<see cref="SnapshotBucket.Public"/>) and the two non-public values a character has for every viewer
/// that does not single it out: an NPC's <see cref="CharacterSnapshot.IsTrader"/> and a human character's <see cref="CharacterSnapshot.Activity"/>
/// (<see cref="CharacterSnapshot.CloneNeutral"/>). The hot ones are written by hand: position, yaw, animations, the flags as bits and the record id by
/// the string table; the others go through the generic codec of their type.
/// </summary>
internal static class PublicUnits
{
    #region Table

    /// <summary>
    /// The units, in wire order.
    /// </summary>
    public static readonly UnitTable Table = Complete(new UnitTable(Build(), Frequent));

    /// <summary>
    /// The range animation times are quantised over (seconds) and its bits: a step of 4 ms.
    /// </summary>
    const float AnimationTimeMax = 256f;

    /// <summary>
    /// The bits of an animation time.
    /// </summary>
    const int AnimationTimeBits = 16;

    /// <summary>
    /// The range animation weights are quantised over, and its bits: a step of 2 ms.
    /// </summary>
    const float AnimationWeightMax = 2f;

    /// <summary>
    /// The bits of an animation weight.
    /// </summary>
    const int AnimationWeightBits = 10;

    /// <summary>
    /// Keep moving characters' pose, status and animation bytes apart from their identity and equipment.
    /// </summary>
    static bool Frequent(string name) => name is "Position" or "Yaw" or "DrawYaw" or "Animations" or "Flags" or "Body" or "Build"
        or "Knockdown" or "DrawnPose" or "Task" or "LookAt" or "Stealth" or "Light" or "Bar" or "AnimationIntent" or "Activity";

    /// <summary>
    /// The units of the public members.
    /// </summary>
    static CharacterUnit[] Build() =>
    [
        PositionUnit.Definition,
        Hot("Yaw", static (w, c, _) => w.WriteYaw(c.Yaw), static (r, c, _) => c.Yaw = r.ReadYaw(), static (from, to) => to.Yaw = from.Yaw,
            static (a, b) => BitConverter.SingleToInt32Bits(a.Yaw) == BitConverter.SingleToInt32Bits(b.Yaw)),
        Hot("DrawYaw", WriteDrawYaw, ReadDrawYaw, static (from, to) => to.DrawYaw = from.DrawYaw,
            static (a, b) => BitConverter.SingleToInt32Bits(a.DrawYaw) == BitConverter.SingleToInt32Bits(b.DrawYaw)),
        Hot("Animations", WriteAnimations, ReadAnimations, static (from, to) => to.Animations = from.Animations),
        CharacterUnit.Flags("Flags", Flags()),
        Hot("Name", static (w, c, _) => w.WriteString(c.Name), static (r, c, _) => c.Name = r.ReadString() ?? "",
            static (from, to) => to.Name = from.Name, static (a, b) => ReferenceEquals(a.Name, b.Name)),
        Hot("RecordId", static (w, c, t) => w.WriteVarUInt((ulong)t.StringId(c.RecordId)),
            static (r, c, t) => c.RecordId = t.StringAt((int)r.ReadVarUInt()) ?? "",
            static (from, to) => to.RecordId = from.RecordId, static (a, b) => ReferenceEquals(a.RecordId, b.RecordId)),
        AppearanceUnit(),
        ..Generic(),
    ];

    /// <summary>
    /// <paramref name="table"/>, once every public member of a character has its unit in it: one left out would silently never reach a client.
    /// </summary>
    static UnitTable Complete(UnitTable table)
    {
        var sent = table.Members.Append(nameof(CharacterSnapshot.Id)).ToHashSet();
        foreach (var member in typeof(CharacterSnapshot).GetProperties())
        {
            if (SnapshotBucketAttribute.Of(member) == SnapshotBucket.Public && !sent.Contains(member.Name))
                throw new InvalidOperationException($"CharacterSnapshot.{member.Name} is public but has no unit in PublicUnits.");
        }

        return table;
    }

    /// <summary>
    /// A hand-written unit of one member.
    /// </summary>
    static CharacterUnit Hot(string name, Action<WireWriter, CharacterSnapshot, WireTables> write, Action<WireReader, CharacterSnapshot, WireTables> read,
        Action<CharacterSnapshot, CharacterSnapshot> copy, Func<CharacterSnapshot, CharacterSnapshot, bool>? unchanged = null) =>
        new() { Name = name, Members = [name], Write = write, Read = read, Copy = copy, Unchanged = unchanged };

    #endregion

    #region Hand-written units

    /// <summary>
    /// The facing the body is drawn at: a presence bit (NaN: none yet) and a yaw.
    /// </summary>
    static void WriteDrawYaw(WireWriter w, CharacterSnapshot c, WireTables tables)
    {
        w.WriteBit(!float.IsNaN(c.DrawYaw));
        if (!float.IsNaN(c.DrawYaw)) w.WriteYaw(c.DrawYaw);
    }

    /// <summary>
    /// Reads <see cref="WriteDrawYaw"/>.
    /// </summary>
    static void ReadDrawYaw(WireReader r, CharacterSnapshot c, WireTables tables) => c.DrawYaw = r.ReadBit() ? r.ReadYaw() : float.NaN;

    /// <summary>
    /// The animation layers: a count, then each layer's clip (a table id), its time and its weight, quantised.
    /// </summary>
    static void WriteAnimations(WireWriter w, CharacterSnapshot c, WireTables tables)
    {
        var layers = c.Animations;
        w.WriteVarUInt((ulong)layers.Count);

        for (int i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            w.WriteVarUInt((ulong)tables.ClipId(layer));
            w.WriteQuantised(layer.Time, 0, AnimationTimeMax, AnimationTimeBits);
            w.WriteQuantised(layer.Weight, 0, AnimationWeightMax, AnimationWeightBits);
        }
    }

    /// <summary>
    /// Reads <see cref="WriteAnimations"/>.
    /// </summary>
    static void ReadAnimations(WireReader r, CharacterSnapshot c, WireTables tables)
    {
        int count = r.ReadCount(1 + AnimationTimeBits + AnimationWeightBits);
        var layers = new AnimationLayer[count];

        for (int i = 0; i < count; i++)
        {
            var clip = tables.ClipAt((int)r.ReadVarUInt());
            float time = r.ReadQuantised(0, AnimationTimeMax, AnimationTimeBits);
            float weight = r.ReadQuantised(0, AnimationWeightMax, AnimationWeightBits);
            layers[i] = clip with { Time = time, Weight = weight };
        }

        c.Animations = layers;
    }

    /// <summary>
    /// The boolean members as bits. A faction shop's trader flag is the faction's, so only an NPC's is public
    /// (<see cref="CharacterSnapshot.CloneNeutral"/>).
    /// </summary>
    static FlagBit[] Flags() =>
    [
        new("WeaponDrawn", static c => c.WeaponDrawn, static (c, v) => c.WeaponDrawn = v),
        new("RangedDrawn", static c => c.RangedDrawn, static (c, v) => c.RangedDrawn = v),
        new("BackDrawn", static c => c.BackDrawn, static (c, v) => c.BackDrawn = v),
        new("HasFlies", static c => c.HasFlies, static (c, v) => c.HasFlies = v),
        new("IsPlayer", static c => c.IsPlayer, static (c, v) => c.IsPlayer = v),
        new("IsTrader", static c => c.IsTrader && !c.IsPlayer, static (c, v) => c.IsTrader = v),
        new("TradesWithoutTalk", static c => c.TradesWithoutTalk, static (c, v) => c.TradesWithoutTalk = v),
        new("IsDiplomat", static c => c.IsDiplomat, static (c, v) => c.IsDiplomat = v),
        new("PickingLock", static c => c.PickingLock, static (c, v) => c.PickingLock = v),
        new("WorkingShackles", static c => c.WorkingShackles, static (c, v) => c.WorkingShackles = v),
        new("Engineering", static c => c.Engineering, static (c, v) => c.Engineering = v),
        new("InBed", static c => c.InBed, static (c, v) => c.InBed = v),
        new("Imprisoned", static c => c.Imprisoned, static (c, v) => c.Imprisoned = v),
        new("CageOpen", static c => c.CageOpen, static (c, v) => c.CageOpen = v),
        new("StayingLow", static c => c.StayingLow, static (c, v) => c.StayingLow = v),
        new("InCombat", static c => c.InCombat, static (c, v) => c.InCombat = v),
        new("Threatened", static c => c.Threatened, static (c, v) => c.Threatened = v),
        new("Attacking", static c => c.Attacking, static (c, v) => c.Attacking = v),
        new("CombatMode", static c => c.CombatMode, static (c, v) => c.CombatMode = v),
        new("NoLootGuilt", static c => c.NoLootGuilt, static (c, v) => c.NoLootGuilt = v),
        new("Shackled", static c => c.Shackled, static (c, v) => c.Shackled = v),
        new("Asleep", static c => c.Asleep, static (c, v) => c.Asleep = v),
        new("Down", static c => c.Down, static (c, v) => c.Down = v),
        new("Conscious", static c => c.Conscious, static (c, v) => c.Conscious = v),
        new("Standing", static c => c.Standing, static (c, v) => c.Standing = v),
        new("Animal", static c => c.Animal, static (c, v) => c.Animal = v),
        new("WantsToTalk", static c => c.WantsToTalk, static (c, v) => c.WantsToTalk = v),
        new("CanOpenInventory", static c => c.CanOpenInventory, static (c, v) => c.CanOpenInventory = v),
        new("ModOpensInventory", static c => c.ModOpensInventory, static (c, v) => c.ModOpensInventory = v),
        new("CarriedByConsent", static c => c.CarriedByConsent, static (c, v) => c.CarriedByConsent = v),
        new("IsSquadLeader", static c => c.IsSquadLeader, static (c, v) => c.IsSquadLeader = v),
        new("Dormant", static c => c.Dormant, static (c, v) => c.Dormant = v),
    ];

    #endregion

    #region Appearance

    /// <summary>
    /// The encoded appearances, by the object (<see cref="CharacterAppearance"/> is built once for a look and never changed: a character gets a new
    /// one when its looks change), so the 3 KB an appearance takes are written once however many sends hold it.
    /// </summary>
    static readonly ConditionalWeakTable<CharacterAppearance, byte[]> Appearances = [];

    /// <summary>
    /// What no appearance is: a presence bit of 0.
    /// </summary>
    static readonly byte[] NoAppearance = [0];

    /// <summary>
    /// The unit of the look: a presence bit and the appearance, shared between the sends that hold it.
    /// </summary>
    static CharacterUnit AppearanceUnit() => AppearanceUnit("Appearance", static c => c.Appearance, static (c, v) => c.Appearance = v);

    /// <summary>
    /// A unit for an optional <see cref="CharacterAppearance"/> member: a presence bit and the appearance, shared between the sends that hold it.
    /// </summary>
    internal static CharacterUnit AppearanceUnit(string name, Func<CharacterSnapshot, CharacterAppearance?> get,
        Action<CharacterSnapshot, CharacterAppearance?> set)
    {
        return new CharacterUnit
        {
            Name = name,
            Members = [name],
            Write = (_, _, _) => throw new InvalidOperationException("The appearance's bytes are shared, not written."),
            Read = (r, c, _) => set(c, r.ReadBit() ? AppearanceWire.Read(r) : null),
            Copy = (from, to) => set(to, get(from)),
            Shared = c => get(c) is { } look ? Appearances.GetValue(look, EncodeAppearance) : NoAppearance,
        };
    }

    /// <summary>
    /// The bytes of an appearance: a presence bit and the appearance unit's record.
    /// </summary>
    static byte[] EncodeAppearance(CharacterAppearance look)
    {
        using var w = new WireWriter(4096);
        w.WriteBit(true);
        AppearanceWire.Write(w, look);
        return w.ToArray();
    }

    /// <summary>
    /// Whether two looks cross the wire as the same bytes (a replica's two decodes of one look; each one's bytes are kept with it).
    /// </summary>
    internal static bool SameLook(CharacterAppearance a, CharacterAppearance b) =>
        Appearances.GetValue(a, EncodeAppearance).AsSpan().SequenceEqual(Appearances.GetValue(b, EncodeAppearance));

    #endregion

    #region Generic units

    /// <summary>
    /// Whether <paramref name="v"/> has all IEEE-754 zero bits (not negative zero).
    /// </summary>
    static bool IsPositiveZero(float v) => BitConverter.SingleToInt32Bits(v) == 0;

    /// <summary>
    /// Whether all three components of <paramref name="v"/> have IEEE-754 positive-zero bits.
    /// </summary>
    static bool IsPositiveZero(Vector3 v) =>
        (BitConverter.SingleToInt32Bits(v.X) | BitConverter.SingleToInt32Bits(v.Y) | BitConverter.SingleToInt32Bits(v.Z)) == 0;

    /// <summary>
    /// Whether two floats have identical IEEE-754 bits (distinguishing -0f from +0f for exact wire-byte reuse).
    /// </summary>
    static bool SameBits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

    /// <summary>
    /// Bit-exact equality for <see cref="BodyStatus"/>.
    /// </summary>
    static bool SameBody(BodyStatus a, BodyStatus b) =>
        a == b && SameBits(a.Blood, b.Blood) && SameBits(a.WorstPart, b.WorstPart) && SameBits(a.Hunger, b.Hunger) && SameBits(a.KoTimer, b.KoTimer);

    /// <summary>
    /// Bit-exact equality for <see cref="BodyBuild"/>.
    /// </summary>
    static bool SameBuild(BodyBuild a, BodyBuild b) =>
        SameBits(a.Muscle, b.Muscle) && SameBits(a.Definition, b.Definition) && SameBits(a.Starvation, b.Starvation)
        && SameBits(a.ShapeMuscle, b.ShapeMuscle) && SameBits(a.ShapeStarvation, b.ShapeStarvation);

    /// <summary>
    /// Bit-exact equality for <see cref="PrisonView"/>.
    /// </summary>
    static bool SamePrison(PrisonView a, PrisonView b) =>
        a == b && SameBits(a.Sentence, b.Sentence) && BitConverter.DoubleToInt64Bits(a.HoursLeft) == BitConverter.DoubleToInt64Bits(b.HoursLeft);

    /// <summary>
    /// The units of the other public members, each through the generic codec of its type.
    /// </summary>
    static CharacterUnit[] Generic() =>
    [
        CharacterUnit.Value("Faction", static c => c.Faction, static (c, v) => c.Faction = v, unchanged: static (a, b) => a.Faction == b.Faction),
        CharacterUnit.Value("SquadId", static c => c.SquadId, static (c, v) => c.SquadId = v, unchanged: static (a, b) => a.SquadId == b.SquadId),
        CharacterUnit.Value("Orders", static c => c.Orders, static (c, v) => c.Orders = v, static c => c.Orders == 0),
        CharacterUnit.Value("RunSpeed", static c => c.RunSpeed, static (c, v) => c.RunSpeed = v, static c => c.RunSpeed == SpeedMode.Free),
        CharacterUnit.Value("CrossbowShots", static c => c.CrossbowShots, static (c, v) => c.CrossbowShots = v, static c => c.CrossbowShots == 0),
        CharacterUnit.Value("StuckBolts", static c => c.StuckBolts, static (c, v) => c.StuckBolts = v, static c => c.StuckBolts.Count == 0,
            static (a, b) => ReferenceEquals(a.StuckBolts, b.StuckBolts)),
        CharacterUnit.Value("Jobs", static c => c.Jobs, static (c, v) => c.Jobs = v, static c => c.Jobs.Count == 0,
            static (a, b) => ReferenceEquals(a.Jobs, b.Jobs)),
        CharacterUnit.Value("JobsStuck", static c => c.JobsStuck, static (c, v) => c.JobsStuck = v, static c => c.JobsStuck.Count == 0,
            static (a, b) => ReferenceEquals(a.JobsStuck, b.JobsStuck)),
        RecordDeltaUnits.Of("Body", static c => c.Body, static (c, v) => c.Body = v, SameBody),
        RecordDeltaUnits.Of("Build", static c => c.Build, static (c, v) => c.Build = v, SameBuild),
        CharacterUnit.Value("Slave", static c => c.Slave, static (c, v) => c.Slave = v, static c => c.Slave is null),
        CharacterUnit.Value("LimbBits", static c => c.LimbBits, static (c, v) => c.LimbBits = v, static c => c.LimbBits == 0),
        CharacterUnit.Value("HiddenRegions", static c => c.HiddenRegions, static (c, v) => c.HiddenRegions = v,
            static c => c.HiddenRegions == BodyRegions.None),
        CharacterUnit.Value("ShownRegions", static c => c.ShownRegions, static (c, v) => c.ShownRegions = v,
            static c => c.ShownRegions == BodyRegions.None),
        CharacterUnit.Value("BloodAmounts", static c => c.BloodAmounts, static (c, v) => c.BloodAmounts = v, static c => c.BloodAmounts == 0),
        CharacterUnit.Value("Knockdown", static c => c.Knockdown, static (c, v) => c.Knockdown = v, static c => IsPositiveZero(c.Knockdown)),
        CharacterUnit.Value("CarriedBy", static c => c.CarriedBy, static (c, v) => c.CarriedBy = v, static c => c.CarriedBy.IsNone),
        CharacterUnit.Value("HeldBy", static c => c.HeldBy, static (c, v) => c.HeldBy = v, static c => c.HeldBy == default),
        CharacterUnit.Value("Carry", static c => c.Carry, static (c, v) => c.Carry = v, static c => c.Carry is null),
        CharacterUnit.Value("Lean", static c => c.Lean, static (c, v) => c.Lean = v, static c => c.Lean is null),
        CharacterUnit.Value("HeldFloor", static c => c.HeldFloor, static (c, v) => c.HeldFloor = v, static c => c.HeldFloor is null,
            static (a, b) => a.HeldFloor == b.HeldFloor),
        CharacterUnit.Value("Anchor", static c => c.Anchor, static (c, v) => c.Anchor = v, static c => c.Anchor is null),
        CharacterUnit.Value("BedPosition", static c => c.BedPosition, static (c, v) => c.BedPosition = v, static c => c.BedPosition is null),
        CharacterUnit.Value("DrawnPose", static c => c.DrawnPose, static (c, v) => c.DrawnPose = v, static c => c.DrawnPose is null),
        CharacterUnit.Value("BoneMeshes", static c => c.BoneMeshes, static (c, v) => c.BoneMeshes = v, static c => c.BoneMeshes.Count == 0,
            static (a, b) => ReferenceEquals(a.BoneMeshes, b.BoneMeshes)),
        CharacterUnit.Value("HeldTool", static c => c.HeldTool, static (c, v) => c.HeldTool = v, static c => c.HeldTool is null,
            static (a, b) => ReferenceEquals(a.HeldTool, b.HeldTool)),
        CharacterUnit.Value("Mouth", static c => c.Mouth, static (c, v) => c.Mouth = v, static c => c.Mouth is null,
            static (a, b) => ReferenceEquals(a.Mouth, b.Mouth)),
        CharacterUnit.Value("MouthTone", static c => c.MouthTone, static (c, v) => c.MouthTone = v, static c => IsPositiveZero(c.MouthTone)),
        CharacterUnit.Value("WorkEvents", static c => c.WorkEvents, static (c, v) => c.WorkEvents = v, static c => c.WorkEvents is null),
        CharacterUnit.Value("Scale", static c => c.Scale, static (c, v) => c.Scale = v, static c => c.Scale == 1,
            static (a, b) => BitConverter.SingleToInt32Bits(a.Scale) == BitConverter.SingleToInt32Bits(b.Scale)),
        CharacterUnit.Value("TagHeight", static c => c.TagHeight, static (c, v) => c.TagHeight = v,
            static c => c.TagHeight == CharacterSnapshot.PersonTagHeight,
            static (a, b) => BitConverter.SingleToInt32Bits(a.TagHeight) == BitConverter.SingleToInt32Bits(b.TagHeight)),
        CharacterUnit.Value("DrawDistanceScale", static c => c.DrawDistanceScale, static (c, v) => c.DrawDistanceScale = v,
            static c => c.DrawDistanceScale == 1,
            static (a, b) => BitConverter.SingleToInt32Bits(a.DrawDistanceScale) == BitConverter.SingleToInt32Bits(b.DrawDistanceScale)),
        CharacterUnit.Value("Task", static c => c.Task, static (c, v) => c.Task = v, static c => c.Task == CharacterTask.Idle),
        CharacterUnit.Value("LookAt", static c => c.LookAt, static (c, v) => c.LookAt = v, static c => c.LookAt is null),
        CharacterUnit.Value("PortraitSerial", static c => c.PortraitSerial, static (c, v) => c.PortraitSerial = v, static c => c.PortraitSerial == 0),
        CharacterUnit.Value("LastingId", static c => c.LastingId, static (c, v) => c.LastingId = v, static c => c.LastingId.IsNone,
            static (a, b) => a.LastingId == b.LastingId),
        CharacterUnit.Value("Carrying", static c => c.Carrying, static (c, v) => c.Carrying = v, static c => c.Carrying.IsNone),
        CharacterUnit.Value("WeatherNotice", static c => c.WeatherNotice, static (c, v) => c.WeatherNotice = v,
            static c => c.WeatherNotice == WeatherNotice.None),
        CharacterUnit.Value("WeatherNoticeProtection", static c => c.WeatherNoticeProtection, static (c, v) => c.WeatherNoticeProtection = v,
            static c => IsPositiveZero(c.WeatherNoticeProtection)),
        CharacterUnit.Value("Stealth", static c => c.Stealth, static (c, v) => c.Stealth = v, static c => c.Stealth is null),
        CharacterUnit.Value("Light", static c => c.Light, static (c, v) => c.Light = v, static c => c.Light == 1,
            static (a, b) => BitConverter.SingleToInt32Bits(a.Light) == BitConverter.SingleToInt32Bits(b.Light)),
        CharacterUnit.Value("Bar", static c => c.Bar, static (c, v) => c.Bar = v, static c => c.Bar is null),
        CharacterUnit.Value("LockpickSkill", static c => c.LockpickSkill, static (c, v) => c.LockpickSkill = v,
            static c => IsPositiveZero(c.LockpickSkill)),
        RecordDeltaUnits.Of("Prison", static c => c.Prison, static (c, v) => c.Prison = v, SamePrison),
        CharacterUnit.Reference("Turret", static c => c.Turret, static (c, v) => c.Turret = v),
        CharacterUnit.Value("Watchers", static c => c.Watchers, static (c, v) => c.Watchers = v, static c => c.Watchers.Count == 0,
            static (a, b) => ReferenceEquals(a.Watchers, b.Watchers)),
        CharacterUnit.Reference("Ragdoll", static c => c.Ragdoll, static (c, v) => c.Ragdoll = v),
        CharacterUnit.Reference("RagdollInfo", static c => c.RagdollInfo, static (c, v) => c.RagdollInfo = v),
        CharacterUnit.Reference("AnimationIntent", static c => c.AnimationIntent, static (c, v) => c.AnimationIntent = v),
        CharacterUnit.Value("Activity", static c => c.IsPlayer ? c.Activity : null, static (c, v) => c.Activity = v,
            static c => !c.IsPlayer || c.Activity is null,
            static (a, b) => a.IsPlayer == b.IsPlayer && ReferenceEquals(a.Activity, b.Activity)),
    ];

    #endregion
}
