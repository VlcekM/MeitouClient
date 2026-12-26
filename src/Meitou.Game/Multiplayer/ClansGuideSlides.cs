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
        ("clans", "clans-slide-clans.jpg", TexturePrefix + "clans"),
        ("market", "clans-slide-market.jpg", TexturePrefix + "market"),
        ("property", "clans-slide-property.jpg", TexturePrefix + "property"),
        ("outposts", "clans-slide-renting.jpg", TexturePrefix + "outposts"),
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
                Loc.Tr("Clans & Squads"),
                Loc.Tr("Each player leads their own faction ({1} characters per player on this server). Use the Clan tab to invite players, promote leaders, or split off with selected characters; delegate per-squad control in Squads.", cap)),
            new(SlideAssets[1].Id, SlideAssets[1].ResourceName, SlideAssets[1].TextureKey,
                Loc.Tr("Trade, Shops & Market"),
                Loc.Tr("Right-click another player to barter Cats and items directly. Build a Shop Counter with linked Shop Stock and a Shop Sign to sell or post Buy Orders, and browse worldwide shops, orders, and listings in the Market tab. Servers may expire idle orders, hide unfunded ones, or cap NPC prices.")),
            new(SlideAssets[2].Id, SlideAssets[2].ResourceName, SlideAssets[2].TextureKey,
                Loc.Tr("Renting & Property"),
                PropertyGuide(rules)),
            new(SlideAssets[3].Id, SlideAssets[3].ResourceName, SlideAssets[3].TextureKey,
                Loc.Tr("Outposts, Upkeep & Expiry"),
                OutpostsGuide(rules)),
            new(SlideAssets[4].Id, SlideAssets[4].ResourceName, SlideAssets[4].TextureKey,
                Loc.Tr("Coalitions & PvP"),
                Loc.Tr("Form Coalitions on the Faction tab to share allies, building repairs, Coalition chat, map pins, and boss loot claims; hold Alt and drag to drop world pings. Declare war or peace in Factions (Mutual War needs both sides; PvP zones allow open combat), or right-click a friendly player to spar or offer a consensual pick-up.")),
            new(SlideAssets[5].Id, SlideAssets[5].ResourceName, SlideAssets[5].TextureKey,
                Loc.Tr("Bosses"),
                Loc.Tr("By default, one fighter at a time attacks a boss in melee and bosses leash at 500 m from home. Deal over half the damage as a faction or Coalition for temporary exclusive loot and carry rights. Servers can adjust slots, leash, guards, respawns, re-gearing, and stealth-KO protection.")),
            new(SlideAssets[6].Id, SlideAssets[6].ResourceName, SlideAssets[6].TextureKey,
                Loc.Tr("Chat, Channels & Proximity Voice"),
                Loc.Tr("Switch between Global, Faction, Coalition, Local, and custom channels, mention players with @name, or share map pins; servers can allow Global opt-out and highlight Meitou-weapon carriers. Proximity voice carries nearby speech with distance falloff; use /players to mute anyone.")),
            new(SlideAssets[7].Id, SlideAssets[7].ResourceName, SlideAssets[7].TextureKey,
                Loc.Tr("Offline & World Rules"),
                Loc.Tr("On logout, characters leave at once in towns or your base, or after a combat timer elsewhere; servers can freeze offline factions, block offline raids and wars, and open offline cages. Game speed is voted, cameras default to faction leash, and servers can enable town recovery, daily restock, per-player vendor Cats, learn-in-place blueprints, and loot or nest respawns.")),
            new(SlideAssets[8].Id, SlideAssets[8].ResourceName, SlideAssets[8].TextureKey,
                Loc.Tr("Unstuck & Clan Restart"),
                Loc.Tr("Type /unstuck in chat to move selected characters out of terrain or another player's outpost to the nearest safe spot. If wiped out or starting over, use Restart Clan in the pause menu to found a fresh faction.")),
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

        lines.Add(Loc.Tr("List town houses, outpost plots, or inn beds and chests for daily rent, set four-tier building access, or click Give to transfer property. Inactive city houses and empty outposts can be reclaimed, and servers may cap houses per town or block road building."));

        return string.Join("\n\n", lines);
    }

    /// <summary>
    /// Show active outpost upkeep prices first, followed by standalone expiry and dismantling rules.
    /// </summary>
    static string OutpostsGuide(WorldRules rules)
    {
        var lines = new List<string>(2);
        if (rules.OutpostUpkeep is { } prices) lines.Add(Ui.UpkeepEstimate.Schedule(prices));

        lines.Add(Loc.Tr("Active player outposts pay daily upkeep by tier at midnight (no debt; check Plots -> Fee ledger). Standalone camp items, standalone furniture outside buildings or outposts, and empty build plans expire after 72 in-game hours once vacant, including containers and their contents. Dissolved clan ruins expire after 72 real hours if unclaimed, empty outposts are removed, and servers can auto-dismantle inactive solo factions' buildings into a claimable stash."));

        return string.Join("\n\n", lines);
    }

    #endregion

    #region Textures

    /// <summary>
    /// Uploads <paramref name="slide"/>'s embedded screenshot into <paramref name="textures"/> once (no-op when already uploaded or without a texture
    /// store).
    /// </summary>
    public static void EnsureImage(UiTextureStore? textures, Slide slide) =>
        textures?.EnsureEmbeddedImage(slide.TextureKey, slide.ResourceName, srgb: false);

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
