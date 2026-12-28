using Meitou.Data.Gameplay.Bodies;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The units a character's <see cref="CharacterSnapshot.Hud"/> is sent in (docs/replication.md "Zone chunks and overlays"): its scalars, and each of its
/// lists and views on its own, so that a delta carries only the part of the panel that changed (a hunger figure is not the whole stats window again).
/// The view crosses as the core unit, which says whether there is one, and the parts, which a reader that has none reads and drops.
/// </summary>
internal static class HudUnits
{
    /// <summary>
    /// A view with every member at its default: the one a part is written from when the character has none, and the one the reader starts from.
    /// </summary>
    static readonly HudView Blank = new(0, 0, 0, 0, []);

    /// <summary>
    /// The extended tips with every member at its default, as <see cref="Blank"/> is for the view.
    /// </summary>
    static readonly ExtendedTips BlankTips = new([], [], [], [], 0, 0, 0, null);

    /// <summary>
    /// The units of the HUD view: the core and the parts, in wire order.
    /// </summary>
    public static CharacterUnit[] All() =>
    [
        Core(),
        Elements("HudStats", static h => h.Stats, static (h, v) => h with { Stats = v }, patchRows: true),
        Part("HudExtended", static h => h.Extended, static (h, v) => h with { Extended = v }),
        TipsCore(),
        TipsRows("HudTipsAthletics", static t => t.Athletics, static (t, v) => t with { Athletics = v }),
        TipsRows("HudTipsStrength", static t => t.Strength, static (t, v) => t with { Strength = v }),
        TipsRows("HudTipsToughness", static t => t.Toughness, static (t, v) => t with { Toughness = v }),
        TipsRows("HudTipsHunger", static t => t.Hunger, static (t, v) => t with { Hunger = v }),
        Part("HudSkill", static h => h.Skill, static (h, v) => h with { Skill = v }),
        Elements("HudStatReadouts", static h => h.StatReadouts, static (h, v) => h with { StatReadouts = v }),
        Elements("HudEffectiveSkills", static h => h.EffectiveSkills, static (h, v) => h with { EffectiveSkills = v }),
    ];

    /// <summary>
    /// The core unit: a presence bit and, for a view, its scalar members. Its copy hands over the whole view, the parts' copies none.
    /// </summary>
    static CharacterUnit Core()
    {
        var number = WireCodecs.For<float>();
        var optionalNumber = WireCodecs.For<float?>();
        var text = WireCodecs.For<string?>();

        void Write(WireWriter w, CharacterSnapshot c, WireTables _)
        {
            w.WriteBit(c.Hud is not null);
            if (c.Hud is not { } hud) return;

            number.Write(w, hud.Blood);
            number.Write(w, hud.BloodCapacity);
            number.Write(w, hud.Bleeding);
            number.Write(w, hud.Encumbrance);
            number.Write(w, hud.BleedRate);
            number.Write(w, hud.Fed);
            number.Write(w, hud.RaceHungerRate);
            w.WriteBit(hud.Robot);
            optionalNumber.Write(w, hud.KoPoint);
            number.Write(w, hud.BloodDownBelow);
            optionalNumber.Write(w, hud.StarvationKoPoint);
            text.Write(w, hud.RaceName);
        }

        void Read(WireReader r, CharacterSnapshot c, WireTables _)
        {
            if (!r.ReadBit())
            {
                c.Hud = null;
                return;
            }

            var held = c.Hud ?? Blank;
            float blood = number.Read(r), capacity = number.Read(r), bleeding = number.Read(r), encumbrance = number.Read(r);
            float bleedRate = number.Read(r), fed = number.Read(r), hungerRate = number.Read(r);
            bool robot = r.ReadBit();
            float? ko = optionalNumber.Read(r);
            float downBelow = number.Read(r);
            float? starvationKo = optionalNumber.Read(r);

            c.Hud = held with
            {
                Blood = blood, BloodCapacity = capacity, Bleeding = bleeding, Encumbrance = encumbrance, BleedRate = bleedRate, Fed = fed,
                RaceHungerRate = hungerRate, Robot = robot, KoPoint = ko, BloodDownBelow = downBelow, StarvationKoPoint = starvationKo,
                RaceName = text.Read(r),
            };
        }

        return new CharacterUnit
        {
            Name = "Hud",
            Members = ["Hud"],
            Write = Write,
            Read = Read,
            Copy = static (from, to) => to.Hud = from.Hud,
            Unchanged = static (a, b) => ReferenceEquals(a.Hud, b.Hud),
        };
    }

    /// <summary>
    /// A unit of one member of the view by its codec. A character without a view writes the blank view's member; a reader without one (the core said
    /// there is none) drops what it reads.
    /// </summary>
    static CharacterUnit Part<T>(string name, Func<HudView, T> get, Func<HudView, T, HudView> with)
    {
        var codec = WireCodecs.For<T>();

        return new CharacterUnit
        {
            Name = name,
            Members = ["Hud"],
            Write = (w, c, _) => codec.Write(w, get(c.Hud ?? Blank)),
            Read = (r, c, _) =>
            {
                var value = codec.Read(r);
                if (c.Hud is { } hud) c.Hud = with(hud, value);
            },
            Copy = static (_, _) => { },
            Unchanged = typeof(T).IsValueType
                ? static (a, b) => ReferenceEquals(a.Hud, b.Hud)
                : (a, b) => ReferenceEquals(get(a.Hud ?? Blank), get(b.Hud ?? Blank)),
        };
    }

    /// <summary>
    /// A unit of one collection member of the view, sent element by element (<see cref="ElementUnits"/>). As <see cref="Part{T}"/>, a character without
    /// a view writes the blank view's collection and a reader without one drops what it reads.
    /// </summary>
    static CharacterUnit Elements<T>(string name, Func<HudView, T?> get, Func<HudView, T, HudView> with, bool patchRows = false)
        where T : class =>
        ElementUnits.Of<T>(name, ["Hud"], c => get(c.Hud ?? Blank), (c, v) =>
        {
            if (c.Hud is { } hud) c.Hud = with(hud, v);
        }, static (_, _) => { }, patchRows);

    /// <summary>
    /// The extended tips' core unit: a presence bit and, for tips, their scalar members. Written for a view that has none as absent; a reader that
    /// has no view drops it.
    /// </summary>
    static CharacterUnit TipsCore()
    {
        var number = WireCodecs.For<float>();
        var cap = WireCodecs.For<float?>();

        void Write(WireWriter w, CharacterSnapshot c, WireTables _)
        {
            w.WriteBit(c.Hud?.ExtendedTips is not null);
            if (c.Hud?.ExtendedTips is not { } tips) return;

            number.Write(w, tips.StoredAthletics);
            number.Write(w, tips.LegFactor);
            number.Write(w, tips.RoboticLegs);
            number.Write(w, tips.Gear);
            cap.Write(w, tips.SneakCap);
        }

        void Read(WireReader r, CharacterSnapshot c, WireTables _)
        {
            ExtendedTips? tips = null;

            if (r.ReadBit())
            {
                float stored = number.Read(r), legs = number.Read(r), robotic = number.Read(r), gear = number.Read(r);
                tips = (c.Hud?.ExtendedTips ?? BlankTips) with
                {
                    StoredAthletics = stored, LegFactor = legs, RoboticLegs = robotic, Gear = gear, SneakCap = cap.Read(r),
                };
            }

            if (c.Hud is { } hud) c.Hud = hud with { ExtendedTips = tips };
        }

        return new CharacterUnit
        {
            Name = "HudTips",
            Members = ["Hud"],
            Write = Write,
            Read = Read,
            Copy = static (_, _) => { },
            Unchanged = static (a, b) => ReferenceEquals(a.Hud?.ExtendedTips, b.Hud?.ExtendedTips),
        };
    }

    /// <summary>
    /// A unit of one list of the extended tips' rows, sent element by element (<see cref="Elements{T}"/>); dropped by a reader whose tips are absent.
    /// </summary>
    static CharacterUnit TipsRows(string name, Func<ExtendedTips, IReadOnlyList<(string Key, string Value)>> get,
        Func<ExtendedTips, IReadOnlyList<(string Key, string Value)>, ExtendedTips> with) =>
        Elements(name, h => get(h.ExtendedTips ?? BlankTips), (h, v) => h.ExtendedTips is { } tips ? h with { ExtendedTips = with(tips, v) } : h);
}
