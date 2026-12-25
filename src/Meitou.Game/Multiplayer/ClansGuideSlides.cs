using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Session;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Onboarding slides shown beside the server's MOTD when joining a Clans server (<see cref="MotdPrompt"/>, <see cref="MeitouMotdWindow"/>):
/// each slide pairs an embedded in-game screenshot with a title and short description covering one headline Clans feature.
/// </summary>
static class ClansGuideSlides
{
    #region Catalogue

    /// <summary>
    /// Texture-name prefix in <see cref="UiTextureStore"/> for Clans guide screenshots.
    /// </summary>
    public const string TexturePrefix = "meitou:clans-guide:";

    /// <summary>
    /// One slide in the Clans mode guide.
    /// </summary>
    /// <param name="Id">Stable slide identifier.</param>
    /// <param name="ResourceName">Embedded resource name in <c>Meitou.Game</c>.</param>
    /// <param name="TextureKey">Texture key in <see cref="UiTextureStore"/>.</param>
    /// <param name="Title">Localised slide heading.</param>
    /// <param name="Description">Localised slide body shown below the screenshot.</param>
    public readonly record struct Slide(string Id, string ResourceName, string TextureKey, string Title, string Description);

    /// <summary>
    /// Static slide resource metadata (order matches the slides returned by <see cref="Build"/>).
    /// </summary>
    static readonly (string Id, string ResourceName, string TextureKey)[] SlideAssets =
    [
        ("factions", "clans-slide-factions.jpg", TexturePrefix + "factions"),
        ("clans", "clans-slide-clans.jpg", TexturePrefix + "clans"),
        ("trade", "clans-slide-trade.jpg", TexturePrefix + "trade"),
        ("market", "clans-slide-market.jpg", TexturePrefix + "market"),
        ("renting", "clans-slide-renting.jpg", TexturePrefix + "renting"),
        ("property", "clans-slide-property.jpg", TexturePrefix + "property"),
        ("coalitions", "clans-slide-coalitions.jpg", TexturePrefix + "coalitions"),
        ("pvp", "clans-slide-pvp.jpg", TexturePrefix + "pvp"),
        ("bossloot", "clans-slide-bossloot.jpg", TexturePrefix + "bossloot"),
        ("chat", "clans-slide-chat.jpg", TexturePrefix + "chat"),
        ("rules", "clans-slide-rules.jpg", TexturePrefix + "rules"),
        ("recovery", "clans-slide-recovery.jpg", TexturePrefix + "recovery"),
    ];

    /// <summary>
    /// Builds the ordered Clans mode guide slides tailored to the server's active <paramref name="rules"/>.
    /// </summary>
    public static IReadOnlyList<Slide> Build(WorldRules rules)
    {
        int cap = rules.CharactersPerPlayer > 0 ? rules.CharactersPerPlayer : ServerScaling.DefaultCharactersPerPlayer;

        return
        [
            new(SlideAssets[0].Id, SlideAssets[0].ResourceName, SlideAssets[0].TextureKey,
                Loc.Tr("Factions & Character Limits"),
                Loc.Tr("Every player starts their own faction in a shared world. Your faction's character cap scales with its human players ({1} per player on this server). Owners can also delegate per-squad control to teammates from the Squads tab.", cap)),
            new(SlideAssets[1].Id, SlideAssets[1].ResourceName, SlideAssets[1].TextureKey,
                Loc.Tr("Clans, Roles & Invites"),
                Loc.Tr("Open the Clan tab to invite other players into your faction, promote leaders who can manage diplomacy and trade, or split off with selected characters to found a new clan. Right-click another player's character to trade or invite.")),
            new(SlideAssets[2].Id, SlideAssets[2].ResourceName, SlideAssets[2].TextureKey,
                Loc.Tr("Direct Player Trade"),
                Loc.Tr("Right-click another player's character and choose Trade to open a two-sided barter window. Offer Cats and items from nearby characters or drag items straight from your inventory, then both factions click Accept to settle the exchange.")),
            new(SlideAssets[3].Id, SlideAssets[3].ResourceName, SlideAssets[3].TextureKey,
                Loc.Tr("Player Shops, Market & Buy Orders"),
                Loc.Tr("Build an indoor Shop Counter to sell items or post Buy Orders, link nearby storages as Shop Stock, and hang a Shop Sign outside. Open the Market tab to browse player shops, active Buy Orders, and houses for sale or rent worldwide.")),
            new(SlideAssets[4].Id, SlideAssets[4].ResourceName, SlideAssets[4].TextureKey,
                Loc.Tr("House & Inn Renting"),
                Loc.Tr("List bought town houses or outpost plots for daily rent on the Market, giving tenants full use of doors, storages, and outpost gates. You can also set daily rent on beds and linked chests for an inn, or configure four-tier building access.")),
            new(SlideAssets[5].Id, SlideAssets[5].ResourceName, SlideAssets[5].TextureKey,
                Loc.Tr("Property Transfers & Town Rules"),
                PropertyGuide(rules)),
            new(SlideAssets[6].Id, SlideAssets[6].ResourceName, SlideAssets[6].TextureKey,
                Loc.Tr("Coalitions, Wars & Pings"),
                Loc.Tr("Form temporary Coalitions on the Faction tab to share allies, Coalition chat, live map pins, four-tier building access, and boss loot claims without merging bases. Hold Alt and drag in the world to drop Rally, Target, Defend, or Medic pings.")),
            new(SlideAssets[7].Id, SlideAssets[7].ResourceName, SlideAssets[7].TextureKey,
                Loc.Tr("PvP, War Declarations & Consent"),
                Loc.Tr("Declare war or propose peace with other clans from the Faction tab. Servers with Mutual War require both sides to agree, while a PvP Zone allows open combat without a war. Right-click a friendly player to offer a consensual pick-up instead of hostile kidnapping.")),
            new(SlideAssets[8].Id, SlideAssets[8].ResourceName, SlideAssets[8].TextureKey,
                Loc.Tr("Bosses"),
                Loc.Tr("By default, one fighter at a time can attack a boss in melee. If either side strays more than 500 m from the boss’s home, the boss and guards break off and run home, keeping their injuries and ignoring new fights. Servers can change both limits and enable respawns. Deal over half the total damage as a faction or Coalition to get temporary exclusive rights to loot or carry the fallen boss.")),
            new(SlideAssets[9].Id, SlideAssets[9].ResourceName, SlideAssets[9].TextureKey,
                Loc.Tr("Chat, Channels & Proximity Voice"),
                Loc.Tr("Switch between Global, Faction, Coalition, and Local chat, mention players with @name, or share map locations in chat. Proximity voice chat carries nearby players' voices with distance falloff; type /players to open the roster and mute anyone.")),
            new(SlideAssets[10].Id, SlideAssets[10].ResourceName, SlideAssets[10].TextureKey,
                Loc.Tr("Offline Protection & World Rules"),
                Loc.Tr("Servers can freeze your characters while offline, block offline base raids, and open offline cages so you are never trapped while logged out. Game speed is shared by vote, and server rules can enable vendor, boss, nest, and loot respawns, per-player vendor Cats, and blueprint recovery.")),
            new(SlideAssets[11].Id, SlideAssets[11].ResourceName, SlideAssets[11].TextureKey,
                Loc.Tr("Unstuck & Clan Restart"),
                Loc.Tr("Type /unstuck in chat to move selected characters out of terrain or another player's walled outpost to the nearest safe walkable spot. If your clan is wiped out or you want a fresh start, use Restart Clan from the pause menu to begin anew.")),
        ];
    }

    /// <summary>
    /// Show enabled city charges and refunds first, using the connected server's rates.
    /// </summary>
    static string PropertyGuide(WorldRules rules)
    {
        var lines = new List<string>(3);
        if (rules.TownPropertyUpkeepPercent > 0)
            lines.Add(Loc.Tr("Houses in NPC towns cost {1,num}% of their assessed value per game day in upkeep.", rules.TownPropertyUpkeepPercent));

        if (rules.TownHouseBuybackPercent > 0)
            lines.Add(Loc.Tr("In Properties, sell a house back to the city for {1,num}% of its current city price.", rules.TownHouseBuybackPercent));

        lines.Add(Loc.Tr("Select any house or outpost you own and click Give to transfer or sell it directly to another clan. Servers can cap how many houses one clan may own per town, and towns can reclaim unused houses via eminent domain with compensation after the notice period."));

        return string.Join("\n\n", lines);
    }

    #endregion

    #region Textures

    /// <summary>
    /// Uploads every embedded slide screenshot into <paramref name="textures"/> once (no-op when already uploaded or without a texture store).
    /// </summary>
    public static void EnsureImages(UiTextureStore? textures)
    {
        if (textures is null) return;

        foreach (var (_, resource, key) in SlideAssets)
            textures.EnsureEmbeddedImage(key, resource, srgb: false);
    }

    /// <summary>
    /// Resolves <paramref name="textureKey"/> in <paramref name="textures"/> to its sampled GPU texture and pixel size.
    /// </summary>
    public static (SampledTexture Sampled, int Width, int Height)? TextureOf(UiTextureStore? textures, string textureKey) =>
        textures?.TryGetTextureSampled(textureKey);

    #endregion
}
