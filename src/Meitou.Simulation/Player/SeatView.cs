namespace Meitou.Simulation.Player;

/// <summary>
/// The viewer's own identity and standing as its interface shows them (<see cref="WorldSnapshot.Viewer"/>): its seat, the faction it plays (index, id,
/// shown name), whether a game has started for it, its money, the creation races and the debug switches the interface reads. Made again each publish
/// and kept as the same object while nothing in it moves.
/// </summary>
public sealed record SeatView
{
    /// <summary>
    /// What a viewer with no seat and no faction has: no game started, nothing owned.
    /// </summary>
    public static readonly SeatView None = new();

    /// <summary>
    /// The seat's number (<see cref="PlayerSeat.Id"/>; 0: the host's).
    /// </summary>
    public int SeatId { get; init; }

    /// <summary>
    /// The faction's place in the world's faction list (<see cref="PlayerFaction.Index"/>, -1 before a game starts): what an owner is compared with.
    /// </summary>
    public int Faction { get; init; } = -1;

    /// <summary>
    /// The faction's string id (a FACTION record's, a clan's own); "" without one: what placement rules take (<c>PlacementRules.TownBlock</c>).
    /// </summary>
    public string FactionId { get; init; } = "";

    /// <summary>
    /// The name its players gave the faction (<see cref="PlayerFaction.FactionName"/>); null for the record's.
    /// </summary>
    public string? FactionName { get; init; }

    /// <summary>
    /// How the session's seats share the world (<see cref="PlayerRoster.Mode"/>): the overview's Clan tab works in
    /// <see cref="PlayerMode.FreeClans"/>.
    /// </summary>
    public PlayerMode Mode { get; init; }

    /// <summary>
    /// Characters the viewer brought on joining who are away from the world and therefore absent from the leave picker.
    /// </summary>
    public int DepartedJoined { get; init; }

    /// <summary>
    /// Whether any of the viewer's characters would stay in the world on disconnect (in combat, on the combat logout timer, near enemies, carried
    /// or imprisoned, with no other connected teammate covering their squad).
    /// </summary>
    public bool CharactersStayOnLeave { get; init; }

    /// <summary>
    /// The pending invitations the seat gave or was given (<see cref="ClanInvites.Involving"/>), oldest first; made again only when they change.
    /// </summary>
    public IReadOnlyList<ClanInvite> Invites { get; init; } = [];

    /// <summary>
    /// The pending property offers the seat's faction made or was made (<see cref="Construction.PropertyOffers.Involving"/>), oldest first; made
    /// again only when they change.
    /// </summary>
    public IReadOnlyList<Construction.PropertyOffer> PropertyOffers { get; init; } = [];

    /// <summary>
    /// Private trade panel.
    /// </summary>
    public Trading.ExchangeView? Exchange { get; init; }

    /// <summary>
    /// Server shop restriction.
    /// </summary>
    public bool NoPlayerShops { get; init; }

    /// <summary>
    /// The pending peace offers the seat's faction made or was made (<see cref="Factions.PeaceOffers.Involving"/>), oldest first; made again only
    /// when they change.
    /// </summary>
    public IReadOnlyList<Factions.PeaceOffer> PeaceOffers { get; init; } = [];

    /// <summary>
    /// The pending pick-up offers involving the seat's faction (<see cref="Carrying.CarryOffers.Involving"/>), oldest first; made again only when
    /// they change.
    /// </summary>
    public IReadOnlyList<Carrying.CarryOffer> CarryOffers { get; init; } = [];

    /// <summary>
    /// Cross-clan sparring for this session.
    /// </summary>
    public bool SparringEnabled { get; init; }

    /// <summary>
    /// Whether a game has started for the faction (<see cref="PlayerFaction.Exists"/>).
    /// </summary>
    public bool Exists { get; init; }

    /// <summary>
    /// The faction's money (cats).
    /// </summary>
    public long Money { get; init; }

    /// <summary>
    /// The faction is in the character editor's creation (<see cref="PlayerFaction.InCreation"/>).
    /// </summary>
    public bool InCreation { get; init; }

    /// <summary>
    /// The first character of a joining or starting player's creation editor; none otherwise.
    /// </summary>
    public CharacterId Starter { get; init; } = CharacterId.None;

    /// <summary>
    /// The characters spawned for a joining or starting player's own squad(s) while their creation editor is open; empty otherwise.
    /// </summary>
    public IReadOnlyList<CharacterId> CreationMembers { get; init; } = [];

    /// <summary>
    /// Starting towns offered to this creator, the normal start first. Empty when there is no choice.
    /// </summary>
    public IReadOnlyList<string> SpawnTowns { get; init; } = [];

    /// <summary>
    /// Whether no living character of the faction is left anywhere (<see cref="PlayerFaction.NobodyLeft"/>): a clans server's player is then
    /// offered a new clan, whatever its snapshot holds.
    /// </summary>
    public bool NobodyLeft { get; init; }

    /// <summary>
    /// The races the creation offers (<see cref="PlayerFaction.CreationRaces"/>).
    /// </summary>
    public IReadOnlyList<string> CreationRaces { get; init; } = [];

    /// <summary>
    /// Debug: a left click teleports the selection (<see cref="PlayerFaction.InstantMove"/>).
    /// </summary>
    public bool InstantMove { get; init; }

    /// <summary>
    /// Debug: stats at 1000 (<see cref="PlayerFaction.StatsTo1000"/>).
    /// </summary>
    public bool StatsTo1000 { get; init; }

    /// <summary>
    /// Debug: wounds heal at once (<see cref="PlayerFaction.AutoHeal"/>).
    /// </summary>
    public bool AutoHeal { get; init; }

    /// <summary>
    /// Debug: one punch kills (<see cref="PlayerFaction.OnePunch"/>).
    /// </summary>
    public bool OnePunch { get; init; }

    /// <summary>
    /// Debug: no stumbling (<see cref="PlayerFaction.NoStumble"/>).
    /// </summary>
    public bool NoStumble { get; init; }

    /// <summary>
    /// Debug: a build takes a second (<see cref="PlayerFaction.FastBuild"/>).
    /// </summary>
    public bool FastBuild { get; init; }

    /// <summary>
    /// Debug: a craft takes a second (<see cref="PlayerFaction.FastCraft"/>).
    /// </summary>
    public bool FastCraft { get; init; }

    /// <summary>
    /// Debug: building needs no materials (<see cref="PlayerFaction.FreeBuild"/>).
    /// </summary>
    public bool FreeBuild { get; init; }

    /// <summary>
    /// Debug: admin seat hides its player name from overhead nametags and co-selector labels (<see cref="PlayerSeat.HideName"/>).
    /// </summary>
    public bool HideName { get; init; }

    /// <summary>
    /// Debug: admin seat may select and order non-player characters (<see cref="PlayerSeat.ControlNpcs"/>).
    /// </summary>
    public bool ControlNpcs { get; init; }

    /// <summary>
    /// Debug: guard mode (<see cref="PlayerFaction.Guard"/>), its radius and whether it guards animals.
    /// </summary>
    public bool Guard { get; init; }

    /// <summary>
    /// The guard radius (see <see cref="Guard"/>).
    /// </summary>
    public float GuardRadius { get; init; } = 30;

    /// <summary>
    /// Guard mode guards animals too (see <see cref="Guard"/>).
    /// </summary>
    public bool GuardAnimals { get; init; }

    /// <summary>
    /// Whether the faction's bandits loot the dead (<see cref="PlayerFaction.BanditsLoot"/>).
    /// </summary>
    public bool BanditsLoot { get; init; } = true;

    /// <summary>
    /// The maps the faction has read under Learn in place (<see cref="PlayerFaction.MapsRead"/>), for the map's tooltip.
    /// </summary>
    public IReadOnlyList<string> MapsRead { get; init; } = [];

    /// <summary>
    /// Pending coalition invitations addressed to the viewer's faction.
    /// </summary>
    public IReadOnlyList<Factions.CoalitionInviteView> CoalitionInvites { get; init; } = [];

    /// <summary>
    /// Pending coalition invitations the viewer's faction's coalition has sent.
    /// </summary>
    public IReadOnlyList<Factions.CoalitionInviteView> CoalitionInvitesSent { get; init; } = [];

    /// <summary>
    /// Pending N-to-N war proposals involving the viewer's faction.
    /// </summary>
    public IReadOnlyList<Factions.WarProposalView> WarProposals { get; init; } = [];

    /// <summary>
    /// Pending bloc or separate peace offers in wars involving the viewer's faction.
    /// </summary>
    public IReadOnlyList<Factions.WarPeaceOfferView> WarPeaceOffers { get; init; } = [];

    /// <summary>
    /// Pending mid-war reinforcement requests involving the viewer's faction or its led wars.
    /// </summary>
    public IReadOnlyList<Factions.WarJoinRequestView> WarJoinRequests { get; init; } = [];

    /// <summary>
    /// The view of <paramref name="seat"/> and its faction in <paramref name="roster"/>; <paramref name="factionId"/> is the faction's string id.
    /// </summary>
    internal static SeatView Of(PlayerSeat seat, string factionId, PlayerRoster roster, long tick = 0)
    {
        var faction = seat.Faction;

        return new SeatView
        {
            SeatId = seat.Id,
            Faction = faction.Index,
            FactionId = factionId,
            FactionName = faction.FactionName,
            Mode = roster.Mode,
            Invites = roster.Invites.Involving(seat.Id),
            NoPlayerShops = roster.Exchange.Disabled,
            Exchange = roster.Exchange.View(seat),
            PropertyOffers = roster.Offers.Involving(faction.Index),
            PeaceOffers = roster.Peace.Involving(faction.Index),
            SparringEnabled = roster.Sparring.Enabled,
            CarryOffers = roster.Sparring.Banners(roster.CarryOffers.Involving(faction.Index), faction.Index),
            CoalitionInvites = roster.Coalitions.InvitesForReadOnly(faction.Index, tick),
            CoalitionInvitesSent = roster.Coalitions.InvitesSentByReadOnly(faction.Index, tick),
            WarProposals = roster.Wars.ProposalsForReadOnly(faction.Index, tick),
            WarPeaceOffers = roster.Wars.PeaceOffersForReadOnly(faction.Index, tick),
            WarJoinRequests = roster.Wars.JoinRequestsForReadOnly(faction.Index, tick),
            Exists = faction.Exists,
            Money = faction.Money,
            InCreation = faction.InCreation,
            Starter = seat.Starter,
            SpawnTowns = seat.SpawnTowns?.Names ?? [],
            CreationMembers = seat.CreationMembers ?? (IReadOnlyList<CharacterId>)[],
            NobodyLeft = faction.NobodyLeft,
            CreationRaces = faction.CreationRaces,
            InstantMove = faction.InstantMove,
            StatsTo1000 = faction.StatsTo1000,
            AutoHeal = faction.AutoHeal,
            OnePunch = faction.OnePunch,
            NoStumble = faction.NoStumble,
            FastBuild = faction.FastBuild,
            FastCraft = faction.FastCraft,
            FreeBuild = faction.FreeBuild,
            HideName = seat.HideName,
            ControlNpcs = seat.ControlNpcs,
            Guard = faction.Guard,
            GuardRadius = faction.GuardRadius,
            GuardAnimals = faction.GuardAnimals,
            BanditsLoot = faction.BanditsLoot,
            MapsRead = faction.MapsRead,
        };
    }
}
