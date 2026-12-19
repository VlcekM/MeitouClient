using Meitou.Data.Textures;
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
        ("market", "clans-slide-market.jpg", TexturePrefix + "market"),
        ("renting", "clans-slide-renting.jpg", TexturePrefix + "renting"),
        ("coalitions", "clans-slide-coalitions.jpg", TexturePrefix + "coalitions"),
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
                Loc.Tr("Player Shops, Market & Buy Orders"),
                Loc.Tr("Build an indoor Shop Counter to sell items or post Buy Orders, link nearby storages as Shop Stock, and hang a Shop Sign outside. Open the Market tab to browse player shops, active Buy Orders, and houses for sale or rent worldwide.")),
            new(SlideAssets[3].Id, SlideAssets[3].ResourceName, SlideAssets[3].TextureKey,
                Loc.Tr("House & Inn Renting"),
                Loc.Tr("List bought town houses or outpost plots for daily rent on the Market, giving tenants full use of doors, storages, and outpost gates. You can also set daily rent on beds and linked chests for an inn, or configure four-tier building access.")),
            new(SlideAssets[4].Id, SlideAssets[4].ResourceName, SlideAssets[4].TextureKey,
                Loc.Tr("Coalitions, Wars & Pings"),
                Loc.Tr("Form temporary Coalitions on the Faction tab to share allies, Coalition chat, live map pins, four-tier building access, and boss loot claims without merging bases. Hold Alt and drag in the world to drop Rally, Target, Defend, or Medic pings.")),
        ];
    }

    #endregion

    #region Textures

    /// <summary>
    /// Uploads every embedded slide screenshot into <paramref name="textures"/> once (no-op when already uploaded or without a texture store).
    /// </summary>
    public static void EnsureImages(UiTextureStore? textures)
    {
        if (textures is null) return;

        var assembly = typeof(ClansGuideSlides).Assembly;
        for (int i = 0; i < SlideAssets.Length; i++)
        {
            var (_, resource, key) = SlideAssets[i];
            if (textures.HasTexture(key)) continue;

            using var stream = assembly.GetManifestResourceStream(resource);
            if (stream is null) continue;

            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            textures.SetImage(key, TextureLoader.LoadImage(bytes.ToArray()), srgb: false);
        }
    }

    /// <summary>
    /// Resolves <paramref name="textureKey"/> in <paramref name="textures"/> to its sampled GPU texture and pixel size.
    /// </summary>
    public static (SampledTexture Sampled, int Width, int Height)? TextureOf(UiTextureStore? textures, string textureKey) =>
        textures?.TryGetTextureSampled(textureKey);

    #endregion
}
