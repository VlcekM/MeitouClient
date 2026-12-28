using System.Globalization;
using System.Numerics;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Reads the segment <see cref="WorldEventSend.Segment"/> made (docs/replication.md "World events") back into events, in the order they were
/// sent. The events keep their tick and their place; their audience is public (it was decided when they were sent). A floater's fixed phrase
/// is made here in this process's language (<see cref="Floater.Phrase"/>), a mod's loose sound is found by its id (<see cref="IModSoundAssets"/>;
/// one this installation does not have is left out). A hostile or damaged segment throws <see cref="WireException"/>. One thread at a time.
/// </summary>
public sealed class WorldEventDecoder(IModSoundAssets? assets = null)
{
    /// <summary>
    /// The least bits an event takes (its kind byte, its tick, its place flag), so a count the segment cannot hold is refused.
    /// </summary>
    const int MinEventBits = 17;

    /// <summary>
    /// Bounds the decoded objects allocated by a single segment before consumers can apply their own queue limits.
    /// </summary>
    const int MaxEvents = 65536;

    /// <summary>
    /// The reader, reused.
    /// </summary>
    readonly WireReader _reader = new() { Strict = true };

    /// <summary>
    /// The tick the segment's events count back from.
    /// </summary>
    long _sendTick;

    /// <summary>
    /// The events of <paramref name="segment"/>.
    /// </summary>
    public IReadOnlyList<WorldEvent> Decode(ReadOnlyMemory<byte> segment)
    {
        _reader.Reset(segment);
        int count = _reader.ReadCount(MinEventBits);
        if (count > MaxEvents) throw new WireException("Too many world events.");

        _sendTick = _reader.ReadVarInt();
        var events = new List<WorldEvent>(count);
        for (int i = 0; i < count; i++)
        {
            int before = _reader.Remaining;
            if (ReadEvent() is not { } e) continue;

            e.WireBytes = before - _reader.Remaining;
            events.Add(e);
        }
        if (!_reader.IsAtEnd) throw new WireException("A world event segment has bytes left over.");

        return events;
    }

    /// <summary>
    /// One event; null for one that is left out (a loose sound this installation does not have), whose bytes are read all the same.
    /// </summary>
    WorldEvent? ReadEvent()
    {
        var r = _reader;
        var kind = (WorldEventKind)r.ReadByte();
        long tick = _sendTick - r.ReadVarInt();
        var at = r.ReadBit() ? r.ReadPosition() : (Vector3?)null;
        var audience = EventAudience.Public;
        return kind switch
        {
            WorldEventKind.Sound => ReadSound(tick, at),
            WorldEventKind.SoundStop => new SoundStopWorldEvent(tick, (uint)r.ReadVarUInt(), r.ReadFloat()),
            WorldEventKind.Blood => ReadBlood(tick, Placed(at)),
            WorldEventKind.BlockSpark => new SparkWorldEvent(tick, r.ReadCharacterId(), Placed(at)),
            WorldEventKind.Floater => ReadFloater(tick, Placed(at)),
            WorldEventKind.CombatHit => new HitWorldEvent(tick, WireCodecs.For<CombatHit>().Read(r)),
            WorldEventKind.Message => new MessageWorldEvent(tick, audience, r.ReadString() ?? ""),
            WorldEventKind.Said => ReadSaid(tick, at),
            WorldEventKind.Knockout => new KnockoutWorldEvent(tick, audience, ReadKnockout()),
            WorldEventKind.ModFault => new FaultWorldEvent(tick, r.ReadString() ?? ""),
            _ => throw new WireException($"Unknown world event kind {(byte)kind}."),
        };
    }

    /// <summary>
    /// The place of an event that has one; the sender writes it for every kind that needs it.
    /// </summary>
    static Vector3 Placed(Vector3? at) => at ?? throw new WireException("A world event has no place where its kind needs one.");

    /// <summary>
    /// A sound, with the place it was heard at (none for the interface's).
    /// </summary>
    SoundWorldEvent? ReadSound(long tick, Vector3? at)
    {
        var r = _reader;
        var kind = (SoundKind)r.ReadByte();
        bool heavy = r.ReadBit(), unarmed = r.ReadBit(), robot = r.ReadBit(), armoured = r.ReadBit(), fatal = r.ReadBit();
        bool hasSubject = r.ReadBit(), hasOther = r.ReadBit(), hasItem = r.ReadBit(), hasPosted = r.ReadBit(), loose = r.ReadBit(), hasHandle = r.ReadBit();
        var subject = hasSubject ? r.ReadCharacterId() : CharacterId.None;
        var other = hasOther ? r.ReadCharacterId() : CharacterId.None;
        string? item = hasItem ? r.ReadString() : null;
        int armour = kind == SoundKind.FedToMachine ? (int)r.ReadVarInt() : 0;
        int shootSound = kind == SoundKind.TurretShot ? (int)r.ReadVarInt() : 3;
        bool dropped = false;
        var posted = hasPosted ? ReadPosted(loose, out dropped) : null;
        uint handle = hasHandle ? (uint)r.ReadVarUInt() : 0;
        if (dropped) return null;

        var sound = new SoundEvent(kind, subject, other, at ?? default, heavy, unarmed, robot, armoured, fatal, item, armour, shootSound) { Posted = posted };
        return at is { } place
            ? new SoundWorldEvent(tick, EventAudience.Public, place, in sound, handle)
            : new SoundWorldEvent(tick, EventAudience.Public, in sound, handle);
    }

    /// <summary>
    /// A mod's posted sound; a loose file is looked up by its id, and <paramref name="dropped"/> says this installation has none.
    /// </summary>
    PostedSound ReadPosted(bool loose, out bool dropped)
    {
        var r = _reader;
        string name = r.ReadString() ?? "";
        string? group = r.ReadString();
        string? value = r.ReadString();
        float volume = loose ? r.ReadFloat() : 1;
        dropped = false;
        if (!loose) return new PostedSound(name, group, value);

        string? path = assets?.PathOf(name);
        dropped = path is null;
        return new PostedSound(path ?? name, group, value) { Volume = volume };
    }

    /// <summary>
    /// A blood mark at <paramref name="at"/>.
    /// </summary>
    BloodWorldEvent ReadBlood(long tick, Vector3 at)
    {
        var r = _reader;
        var kind = (BloodMarkKind)r.ReadByte();
        var who = r.ReadCharacterId();
        var direction = new Vector2((float)r.ReadHalf(), (float)r.ReadHalf());
        float amount = (float)r.ReadHalf();
        uint colour = r.ReadBits(24);
        bool hasRace = r.ReadBit(), hasAttacker = r.ReadBit();
        string? race = hasRace ? r.ReadString() : null;
        CharacterId? attacker = hasAttacker ? r.ReadCharacterId() : null;
        return new BloodWorldEvent(tick, new BloodMark(kind, who, at, direction, amount, colour, race, attacker));
    }

    /// <summary>
    /// A floater at <paramref name="at"/>, its words made here.
    /// </summary>
    FloaterWorldEvent ReadFloater(long tick, Vector3 at)
    {
        var r = _reader;
        var kind = (FloaterKind)r.ReadByte();
        var target = r.ReadCharacterId();
        bool targetIsPlayer = r.ReadBit(), sourceIsPlayer = r.ReadBit(), tempEnemy = r.ReadBit(), tempAlly = r.ReadBit(), noXp = r.ReadBit();
        var (arg, part, damage, absorbed) = ReadFloaterBody(kind, noXp);
        var floater = new Floater(kind, target, at, targetIsPlayer, sourceIsPlayer, part, damage, absorbed)
        {
            TargetTempEnemy = tempEnemy,
            TargetTempAlly = tempAlly,
            TextArg = arg,
            NoXp = noXp,
        };
        return new FloaterWorldEvent(tick, in floater);
    }

    /// <summary>
    /// What a floater's kind carries: the item argument of a phrase, the part (or its words) and the damage numbers.
    /// </summary>
    (string? Arg, string Part, HitDamage Damage, ArmourAbsorbed Absorbed) ReadFloaterBody(FloaterKind kind, bool noXp)
    {
        var r = _reader;
        switch (kind)
        {
            case FloaterKind.Damage:
                string part = r.ReadString() ?? "";
                var damage = new HitDamage(r.ReadFloat(), r.ReadFloat(), r.ReadFloat(), r.ReadFloat());
                return (null, part, damage, new ArmourAbsorbed(r.ReadFloat(), r.ReadFloat(), r.ReadFloat()));
            case FloaterKind.Label:
                return (null, r.ReadString() ?? "", default, default);
            case FloaterKind.Building or FloaterKind.Price:
                return (null, r.ReadVarInt().ToString(CultureInfo.InvariantCulture), default, default);
            default:
                return ReadPhrase(kind, noXp);
        }
    }

    /// <summary>
    /// A phrase floater: its words are the stock phrase made here unless the sender marked them as its own.
    /// </summary>
    (string? Arg, string Part, HitDamage Damage, ArmourAbsorbed Absorbed) ReadPhrase(FloaterKind kind, bool noXp)
    {
        var r = _reader;
        if (!Floater.IsPhrase(kind)) throw new WireException($"Unknown floater kind {(byte)kind}.");

        bool custom = r.ReadBit();
        string? arg = kind == FloaterKind.Text ? r.ReadString() : null;
        string part = custom ? r.ReadString() ?? "" : Floater.Phrase(kind, arg, noXp) ?? "";
        return (arg, part, default, default);
    }

    /// <summary>
    /// A dialogue line, at its speaker's place or for a faction (the place is the sender's choice of who gets it).
    /// </summary>
    SaidWorldEvent ReadSaid(long tick, Vector3? at)
    {
        var r = _reader;
        var line = new SaidLine(r.ReadString() ?? "", r.ReadString() ?? "", r.ReadBit());
        return at is { } place ? new SaidWorldEvent(tick, place, in line) : new SaidWorldEvent(tick, EventAudience.Public, in line);
    }

    /// <summary>
    /// A stealth knock-out notice.
    /// </summary>
    KnockoutNotice ReadKnockout()
    {
        var r = _reader;
        bool success = r.ReadBit(), noXp = r.ReadBit();
        var attacker = r.ReadCharacterId();
        string record = r.ReadString() ?? "", name = r.ReadString() ?? "";
        ulong lasting = r.ReadVarUInt();
        return new KnockoutNotice(attacker, record, name, lasting, r.ReadFloat(), success, noXp);
    }
}
