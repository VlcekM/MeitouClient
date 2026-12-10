using System.Globalization;
using Meitou.Simulation.Combat;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Writes one <see cref="WorldEvent"/> (docs/replication.md "World events"): its kind, how many ticks before the send's it happened, its place when
/// it has one (the one place the payload's own positions are made from), then its payload. The audience is not written: it decided who gets the
/// event. A floater's words are not written for the kinds that say a fixed phrase; the receiver makes them in its language
/// (<see cref="Floater.Phrase"/>), unless a mod made the floater with words of its own, which are sent as they are.
/// <see cref="WorldEventDecoder"/> reads it.
/// </summary>
public static class WorldEventEncoder
{
    /// <summary>
    /// The bits a sound's flags take: heavy, unarmed attacker, robot attacker, armoured, fatal, subject, other, item, posted, loose, handle.
    /// </summary>
    const int SoundFlagBits = 11;

    /// <summary>
    /// Writes <paramref name="e"/> for a send at <paramref name="sendTick"/>; a loose sound of a mod is named by <paramref name="assets"/>.
    /// </summary>
    public static void Write(WireWriter w, WorldEvent e, long sendTick, IModSoundAssets? assets)
    {
        w.WriteByte((byte)e.Kind);
        w.WriteVarInt(sendTick - e.Tick);
        w.WriteBit(e.Positional);
        if (e.Positional) w.WritePosition(e.Position);

        switch (e)
        {
            case SoundWorldEvent sound: WriteSound(w, sound, assets); break;
            case SoundStopWorldEvent stop: WriteStop(w, stop); break;
            case BloodWorldEvent blood: WriteBlood(w, blood.Mark); break;
            case SparkWorldEvent spark: w.WriteCharacterId(spark.Who); break;
            case FloaterWorldEvent floater: WriteFloater(w, floater.Floater); break;
            case HitWorldEvent hit: WireCodecs.For<CombatHit>().Write(w, hit.Hit); break;
            case MessageWorldEvent message: w.WriteString(message.Text); break;
            case SaidWorldEvent said: WriteSaid(w, said.Line); break;
            case KnockoutWorldEvent knockout: WriteKnockout(w, knockout.Notice); break;
            case FaultWorldEvent fault: w.WriteString(fault.Text); break;
            default: throw new WireException($"The world event {e.GetType().Name} has no codec.");
        }
    }

    /// <summary>
    /// A sound: its kind, the flags of what it carries, then those members.
    /// </summary>
    static void WriteSound(WireWriter w, SoundWorldEvent e, IModSoundAssets? assets)
    {
        var s = e.Sound;
        w.WriteByte((byte)s.Kind);
        w.WriteBit(s.Heavy);
        w.WriteBit(s.AttackerUnarmed);
        w.WriteBit(s.AttackerRobot);
        w.WriteBit(s.Armoured);
        w.WriteBit(s.Fatal);
        w.WriteBit(!s.Subject.IsNone);
        w.WriteBit(!s.Other.IsNone);
        w.WriteBit(s.Item is not null);
        w.WriteBit(s.Posted is not null);
        w.WriteBit(s.Posted is { Loose: true });
        w.WriteBit(e.HandleId != 0);
        if (!s.Subject.IsNone) w.WriteCharacterId(s.Subject);
        if (!s.Other.IsNone) w.WriteCharacterId(s.Other);
        if (s.Item is not null) w.WriteString(s.Item);
        if (s.Kind == SoundKind.FedToMachine) w.WriteVarInt(s.Armour);
        if (s.Kind == SoundKind.TurretShot) w.WriteVarInt(s.ShootSound);
        if (s.Posted is { } posted) WritePosted(w, posted, assets);
        if (e.HandleId != 0) w.WriteVarUInt(e.HandleId);
    }

    /// <summary>
    /// A mod's posted sound: a bank event by its name, a loose file by the id <paramref name="assets"/> gives it and its volume.
    /// </summary>
    static void WritePosted(WireWriter w, PostedSound posted, IModSoundAssets? assets)
    {
        w.WriteString(posted.Loose ? assets?.IdOf(posted.Event) : posted.Event);
        w.WriteString(posted.SwitchGroup);
        w.WriteString(posted.SwitchValue);
        if (posted.Loose) w.WriteFloat(posted.Volume);
    }

    /// <summary>
    /// A mod's stop of a sound.
    /// </summary>
    static void WriteStop(WireWriter w, SoundStopWorldEvent stop)
    {
        w.WriteVarUInt(stop.HandleId);
        w.WriteFloat(stop.Fade);
    }

    /// <summary>
    /// A blood mark: halves are exact enough for a direction and a size that are drawn; the colour is 24 bits.
    /// </summary>
    static void WriteBlood(WireWriter w, in BloodMark m)
    {
        w.WriteByte((byte)m.Kind);
        w.WriteCharacterId(m.Who);
        w.WriteHalf((Half)m.Direction.X);
        w.WriteHalf((Half)m.Direction.Y);
        w.WriteHalf((Half)m.Amount);
        w.WriteBits(m.Colour & 0xFFFFFF, 24);
        w.WriteBit(m.Race is not null);
        w.WriteBit(m.Attacker is not null);
        if (m.Race is not null) w.WriteString(m.Race);
        if (m.Attacker is { } attacker) w.WriteCharacterId(attacker);
    }

    /// <summary>
    /// A floater: its target and flags, then what its kind needs: the damage numbers (whole floats, which are shown cut to whole numbers), the
    /// part, the item eaten, a label, a number; the fixed phrases nothing.
    /// </summary>
    static void WriteFloater(WireWriter w, in Floater f)
    {
        w.WriteByte((byte)f.Kind);
        w.WriteCharacterId(f.Target);
        w.WriteBit(f.TargetIsPlayer);
        w.WriteBit(f.SourceIsPlayer);
        w.WriteBit(f.TargetTempEnemy);
        w.WriteBit(f.TargetTempAlly);
        w.WriteBit(f.NoXp);
        switch (f.Kind)
        {
            case FloaterKind.Damage: WriteDamage(w, in f); break;
            case FloaterKind.Label: w.WriteString(f.Part); break;
            case FloaterKind.Building or FloaterKind.Price: w.WriteVarInt(NumberOf(f.Part)); break;
            default: WritePhrase(w, in f); break;
        }
    }

    /// <summary>
    /// A phrase floater: the item eaten for the eating line, and its own words only when they are not the stock phrase (a mod's floater made with
    /// <see cref="Floater.Text"/> or the factories that take a text).
    /// </summary>
    static void WritePhrase(WireWriter w, in Floater f)
    {
        bool custom = f.Part != Floater.Phrase(f.Kind, f.TextArg, f.NoXp);
        w.WriteBit(custom);
        if (f.Kind == FloaterKind.Text) w.WriteString(f.TextArg);
        if (custom) w.WriteString(f.Part);
    }

    /// <summary>
    /// A damage floater: the part hit, the damage and what the armour stopped.
    /// </summary>
    static void WriteDamage(WireWriter w, in Floater f)
    {
        w.WriteString(f.Part);
        w.WriteFloat(f.Damage.Cut);
        w.WriteFloat(f.Damage.Blunt);
        w.WriteFloat(f.Damage.Pierce);
        w.WriteFloat(f.Damage.ExtraStun);
        w.WriteFloat(f.Absorbed.Cut);
        w.WriteFloat(f.Absorbed.Blunt);
        w.WriteFloat(f.Absorbed.Pierce);
    }

    /// <summary>
    /// The whole number a building's damage or a price floater holds as its text (0 when it is not one).
    /// </summary>
    static long NumberOf(string part) => long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : 0;

    /// <summary>
    /// A dialogue line: who, what, and whether the player's side said it.
    /// </summary>
    static void WriteSaid(WireWriter w, in SaidLine line)
    {
        w.WriteString(line.Owner);
        w.WriteString(line.Text);
        w.WriteBit(line.Player);
    }

    /// <summary>
    /// A stealth knock-out notice.
    /// </summary>
    static void WriteKnockout(WireWriter w, in KnockoutNotice k)
    {
        w.WriteBit(k.Success);
        w.WriteBit(k.NoXp);
        w.WriteCharacterId(k.Attacker);
        w.WriteString(k.RecordId);
        w.WriteString(k.Name);
        w.WriteVarUInt(k.LastingId);
        w.WriteFloat(k.Chance);
    }
}
