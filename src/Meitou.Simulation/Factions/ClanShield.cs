using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// What war rules keep human factions from doing to each other (<see cref="PlayerRoster.MutualWar"/>, Open War property/loot protection, and
/// <see cref="ServerScaling.NoOfflineWar"/>; docs/simulation.md "War and peace", "Mutual war", <b>Engine</b>): while two human factions are not at
/// war, neither's orders knock out, loot, kidnap or cage the other's characters, nor loot, pick, cut or bash the other's containers, research
/// benches and doors, nor steal its owned loose items; under mutual war (or against an offline clan with <c>--no-offline-war</c>), combat between
/// them is blocked as well. Picking a downed character up and healing it stay open, and a character carried under mutual war can be dropped at its
/// own faction's word. None of it holds inside the server's PvP zone (<see cref="PvpZone"/>): between two characters both standing in it, and for a
/// site whose harmer stands in it.
/// </summary>
static class ClanShield
{
    #region Rule

    /// <summary>
    /// Whether <paramref name="a"/> and <paramref name="b"/> are two different started, undissolved human factions not at war. Any thread.
    /// </summary>
    static bool NonWarClans(World world, PlayerFaction? a, PlayerFaction? b)
    {
        if (a == b) return false;
        if (a is not { Exists: true, Dissolved: false } || b is not { Exists: true, Dissolved: false }) return false;

        return world.SystemOf<PopulationSystem>() is { Data: var data } && data.Relations.Treaty(a.Index, b.Index) != FactionTreaty.War;
    }

    /// <summary>
    /// Whether mutual war keeps <paramref name="a"/> and <paramref name="b"/> apart: it is on, both are started, undissolved human factions, not the
    /// same one, and not at war. Any thread.
    /// </summary>
    internal static bool Shields(World world, PlayerFaction? a, PlayerFaction? b) => world.Players.MutualWar && NonWarClans(world, a, b);

    /// <summary>
    /// Both war modes let bolts pass through other clans at peace unless both characters stand in the PvP zone. Use the firing clan even if
    /// the shooter has since left, and never take a replacement in its slot for the shooter.
    /// </summary>
    internal static bool ShieldsFromBolt(World world, CharacterId shooter, PlayerFaction? clan, int other)
    {
        if (clan is null || !NonWarClans(world, clan, world.Players.OfCharacter(world.Characters.Cold(other)))) return false;

        return !world.Characters.IsAlive(shooter) || !PvpZone.HoldsBoth(world, shooter.Slot, other);
    }

    /// <summary>
    /// Whether mutual war keeps the character <paramref name="actor"/>, standing at <paramref name="at"/>, from the site or carried body of the faction
    /// at <paramref name="owner"/>: not inside the PvP zone.
    /// </summary>
    internal static bool Shields(World world, CharacterCold actor, int owner, Vector3 at)
    {
        if (!world.Players.MutualWar || world.PvpZone?.Holds(at) == true) return false;

        return NonWarClans(world, world.Players.OfCharacter(actor), world.Players.Of(owner));
    }

    /// <summary>
    /// Whether war rules keep <paramref name="actor"/>, standing at <paramref name="at"/>, from looting, picking or bashing the property of
    /// <paramref name="owner"/> without a war (both mutual war and Open War in free clans; lifted inside the PvP zone).
    /// </summary>
    internal static bool ShieldsProperty(World world, CharacterCold actor, int owner, Vector3 at)
    {
        if (world.Players.Mode != PlayerMode.FreeClans && !world.Players.MutualWar) return false;
        if (world.PvpZone?.Holds(at) == true) return false;

        return NonWarClans(world, world.Players.OfCharacter(actor), world.Players.Of(owner));
    }

    /// <summary>
    /// Whether war rules keep the character in <paramref name="slot"/>, where it stands now, from what the container or machine
    /// <paramref name="site"/> holds: the loot order's rule (<see cref="Refusal"/>), asked again where the goods are reached, as the walk there can
    /// leave the PvP zone it began in.
    /// </summary>
    internal static bool ShieldsLoot(World world, int slot, string site)
    {
        if (world.Characters.Cold(slot) is not { } actor || !SiteHarm(world, actor, site, TaskType.LootTarget)) return false;

        return ShieldsProperty(world, actor, SiteOwner(world, site), world.Characters.Next[slot].Position);
    }

    /// <summary>
    /// The one test of whether what a holder has stays with it, for every hand that takes something out: a container's or machine's while its base is
    /// suspended (<see cref="OfflineProtection.FrozenSite(World, string)"/>) or by <see cref="ShieldsLoot"/>, another character's by
    /// <see cref="ShieldsNonCombat"/>.
    /// </summary>
    internal static bool KeepsGoods(World world, CharacterId taker, Items.ItemOwner holder)
    {
        if (!world.Characters.TryResolveNext(taker, out int slot)) return false;

        return holder.Holder switch
        {
            Items.ItemHolder.Site => world.Offline.FrozenSite(world, holder.Site) || world.Offline.Frozen(SiteOwner(world, holder.Site))
                || ShieldsLoot(world, slot, holder.Site),
            Items.ItemHolder.Character => holder.Character != taker && world.Characters.TryResolveNext(holder.Character, out int body)
                && ShieldsNonCombat(world, slot, body),
            _ => false,
        };
    }

    /// <summary>
    /// Whether war rules keep <paramref name="actor"/> from looting or harming <paramref name="target"/> outside combat without a war (both mutual
    /// war and Open War in free clans; lifted when both stand in the PvP zone).
    /// </summary>
    internal static bool ShieldsNonCombat(World world, int actor, int target)
    {
        if (world.Players.Mode != PlayerMode.FreeClans && !world.Players.MutualWar) return false;

        var table = world.Characters;
        if (table.Cold(actor) is not { } a || table.Cold(target) is not { } t) return false;

        return NonWarClans(world, world.Players.OfCharacter(a), world.Players.OfCharacter(t)) && !PvpZone.HoldsBoth(world, actor, target);
    }

    /// <summary>
    /// Whether mutual war (or <c>--no-offline-war</c> against an offline clan) keeps the characters in slots <paramref name="actor"/> and
    /// <paramref name="target"/> from fighting: not when both stand in the PvP zone. Any thread.
    /// </summary>
    internal static bool Shields(World world, int actor, int target)
    {
        var table = world.Characters;
        if (table.Cold(actor) is not { } a || table.Cold(target) is not { } t) return false;

        var targetFaction = world.Players.OfCharacter(t);
        if (!world.Players.MutualWar && (targetFaction is null || !world.Offline.WarBlocked(targetFaction.Index))) return false;

        return NonWarClans(world, world.Players.OfCharacter(a), targetFaction) && !PvpZone.HoldsBoth(world, actor, target);
    }

    #endregion

    #region Orders

    /// <summary>
    /// The refusal of the order of the character in <paramref name="slot"/> when it would harm a human faction not at war without permission
    /// (non-combat hostile acts in Open War and mutual war; combat under mutual war or against an offline clan with <c>--no-offline-war</c>); null
    /// otherwise.
    /// </summary>
    internal static OrderCheck? Refusal(World world, int slot, OrderEntry order)
    {
        if (world.Players.Mode != PlayerMode.FreeClans && !world.Players.MutualWar) return null;

        var actor = world.Characters.Cold(slot)!;
        int victim = VictimOf(world, actor, order, out int body, out bool combat);
        if (victim < 0 || !NonWarClans(world, world.Players.OfCharacter(actor), world.Players.Of(victim))) return null;
        if (order.Row == TaskType.FocusedMeleeAttack && body >= 0 && world.Players.Sparring.Opponent(slot) == body) return null;
        if (PvpZone.Holds(world, slot) && (body < 0 || PvpZone.Holds(world, body))) return null;

        if (world.SystemOf<PopulationSystem>() is not { Data: var data } || world.Players.Of(victim) is not { } faction) return null;

        if (combat)
        {
            if (world.Players.MutualWar)
                return OrderCheck.Blocked(Loc.Tr("You are not at war with {1}.", ClanMembership.FactionLabel(data, faction)), posted: true);
            if (world.Offline.WarBlocked(victim))
                return OrderCheck.Blocked(Loc.Tr("{1} is offline.", ClanMembership.FactionLabel(data, faction)), posted: true);

            return null;
        }

        return OrderCheck.Blocked(Loc.Tr("You are not at war with {1}.", ClanMembership.FactionLabel(data, faction)), posted: true);
    }

    /// <summary>
    /// The faction an order would harm: the owner of the container or door a theft or lock order names, the owner of a loose ground item being
    /// stolen, the faction of the body a caging or a corpse disposal carries, or of the character an attack, knock-out, loot or kidnap names; -1
    /// for an order that harms no one. <paramref name="body"/>: the slot of the character it names, which the PvP zone must hold too; -1 for a site,
    /// loose item or carried body. <paramref name="combat"/>: true for direct combat orders, false for looting, locks, kidnapping and caging.
    /// </summary>
    static int VictimOf(World world, CharacterCold actor, OrderEntry order, out int body, out bool combat)
    {
        body = -1;
        combat = false;
        if (order.Site is { } site && SiteHarm(world, actor, site, order.Row)) return SiteOwner(world, site);
        if (order.Row == TaskType.Pickup && order.Detail is Items.GroundPick pick) return world.GroundItems.Find(pick.Id)?.OwnedBy ?? -1;
        if (order.Row is TaskType.PutInCage or TaskType.FindCageAndPutIn or TaskType.FeedCorpseIntoMachine) return FactionOf(world, actor.Carrying);
        if (order.Site is not null) return -1;

        combat = CombatHarm(order.Row);
        if (!combat && !NonCombatCharacterHarm(order.Row)) return -1;

        if (!world.Characters.TryResolveNext(order.Target, out body)) body = -1;
        return FactionOf(world, order.Target);
    }

    /// <summary>
    /// The rows that harm the owner of the site they name: a container's or bench's loot (unless its <see cref="Construction.BuildSite.UseAccess"/>
    /// permits <paramref name="actor"/>'s faction), a door bashed, or a lock picked, cut or broken other than a torture rack (peeler).
    /// </summary>
    static bool SiteHarm(World world, CharacterCold actor, string site, TaskType row) => row switch
    {
        TaskType.LootTarget => world.Buildings.Find(site) is not { } found || !world.Players.MayUse(actor, found),
        TaskType.BashDoorPlayerOrder => true,
        TaskType.PickLock or TaskType.CutLock or TaskType.BruteForceLock => world.Fixtures.Find(site) is not { Rack: true },
        _ => false,
    };

    /// <summary>
    /// The direct combat rows against the character they name.
    /// </summary>
    static bool CombatHarm(TaskType row) =>
        row is TaskType.FocusedMeleeAttack or TaskType.UnprovokedFocusedMeleeAttack or TaskType.MeleeAttack or TaskType.AttackEnemies
            or TaskType.ShootAtTarget;

    /// <summary>
    /// The non-combat rows that harm the character they name: knock-out, loot and kidnaps (a plain pick-up does not).
    /// </summary>
    static bool NonCombatCharacterHarm(TaskType row) =>
        row is TaskType.StealthKnockout or TaskType.LootTarget or TaskType.KidnapOrder or TaskType.LiftPersonSnatchingAllowed
            or TaskType.LiftPersonSnatchingAllowedInTownOnly or TaskType.EatTargetAlive;

    /// <summary>
    /// The owner of a fixture (a container, a door: a bought house's are its buyer's) or a building site (an inn-rented bed or chest counts as its
    /// tenant's); -1 for none.
    /// </summary>
    static int SiteOwner(World world, string site)
    {
        if (world.Players.InnRentals.TenantOfSite(site) is >= 0 and var tenant) return tenant;

        return world.Fixtures.Find(site)?.Owner ?? world.Buildings.Find(site)?.Owner ?? -1;
    }

    /// <summary>
    /// The human faction of the character <paramref name="id"/>; -1 for none or another faction's.
    /// </summary>
    static int FactionOf(World world, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int s) && world.Players.OfCharacter(world.Characters.Cold(s)) is { } f ? f.Index : -1;

    #endregion

    #region Switching on

    /// <summary>
    /// Ends the fights between every two human factions mutual war now keeps apart (it was just turned on).
    /// </summary>
    internal static void EndFights(World world)
    {
        if (world.SystemOf<Combat.CombatSystem>() is not { } combat) return;

        var factions = world.Players.Factions;
        for (int i = 0; i < factions.Count; i++)
        {
            for (int j = i + 1; j < factions.Count; j++)
            {
                if (Shields(world, factions[i], factions[j])) combat.EndFightsBetween(world, factions[i].Index, factions[j].Index);
            }
        }
    }

    #endregion

    #region Release

    /// <summary>
    /// Applies <paramref name="command"/>: the carrier of the seat's character lets it go when the character was picked up by consent
    /// (<see cref="CharacterCold.CarriedByConsent"/>), is carried by another human faction that is a tactical ally (permanent ally or coalition
    /// mate), or mutual war keeps the carrier's faction from the seat's (inputs phase).
    /// </summary>
    internal static void Release(World world, ReleaseCarriedCommand command)
    {
        var table = world.Characters;
        if (world.Players.SeatOf(command)?.Faction is not { Exists: true } own) return;
        if (!table.TryResolveNext(command.Character, out int body) || world.Players.OfCharacter(table.Cold(body)) != own) return;

        var bodyCold = table.Cold(body)!;
        if (!table.TryResolveNext(bodyCold.CarriedBy, out int carrier) || table.Cold(carrier) is not { } carrierCold) return;

        bool tacticalAlly = world.Players.OfCharacter(carrierCold) is { Exists: true, Dissolved: false } carrierFaction
            && carrierFaction != own
            && world.Players.Relations?.IsTacticalAlly(carrierFaction.Index, own.Index) == true;
        if (!bodyCold.CarriedByConsent && !tacticalAlly && !Shields(world, carrierCold, own.Index, table.Next[carrier].Position)) return;

        world.SystemOf<Carrying.CarrySystem>()?.LetGo(world, carrier);
    }

    #endregion
}
