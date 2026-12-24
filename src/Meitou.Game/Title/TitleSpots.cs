using System.Numerics;
using Meitou.Data.Save;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Title;

/// <summary>
/// Selects the Meitou title location from the seasonal, region and Continue preferences.
/// </summary>
static class TitleSpots
{
    #region Spots

    /// <summary>
    /// Weather preset forced on a title spot (<see cref="Spot.Weather"/>).
    /// </summary>
    internal enum TitleWeather
    {
        /// <summary>
        /// The region’s scheduled weather at the title hour.
        /// </summary>
        Regional,

        /// <summary>
        /// Red rain (<c>Kenshi_red_rain</c>).
        /// </summary>
        RedRain,

        /// <summary>
        /// Light rain (<c>light rain</c>).
        /// </summary>
        LightRain,
    }

    /// <summary>
    /// A title view: the BIOME_GROUP name of its region (as the save's region banner names it, CAMERA <c>area</c>), its camera code, and optional
    /// presentation overrides (hour, weather, interior, Leviathans and the wanderer's footing in ridge-local X/Z).
    /// </summary>
    internal sealed record Spot(
        string Region,
        string Code,
        float? Hour = null,
        TitleWeather Weather = TitleWeather.Regional,
        float WeatherStrength = 1,
        string? InteriorBuilding = null,
        bool Leviathans = false,
        Vector2? RidgeFooting = null);

    /// <summary>
    /// One view per named base-game region except the default, <see cref="TitleComposition.OkransPride"/>.
    /// Each outdoor scene stages the wanderer and ridge. Only the default adds the road fight and watchtower.
    /// </summary>
    internal static readonly Spot[] Spots =
    [
        new("Arach", "0106A5DEC740D01B436F306A47BBD12B40510C1C3D00802244", Hour: 12f, Weather: TitleWeather.RedRain),
        new("Arm of Okran", "01C0DCC6C64AB0AA459958A7C7DF55ECBE9941793D0000E144", Hour: 6f),
        new("Ashlands", "01008BD247000082448062DC479A9999BF713D0A3E00E01245", Hour: 12f),
        new("Bast", "019BC1B545CBC007443E94C0C7E3D6C13FBDE2803D0000FA44"),
        new("Berserker Country", "0141B4C3C7D229164433DBA0C7EFBD10C09E2DF83D0000E144", Hour: 21.9f),
        new("Bonefields", "01138309C611C21A4464639E478A1F49C0709953BD10E48343", Hour: 20.5f),
        new("Border Zone", "015FEE47C76AE1C444460842457E3E2040EEF8523E6614BB44"),
        new("Burning Forest", "01036E72C624028544D51249479D988C3F3F793A3E0040A644", Hour: 7f),
        new("Cannibal Plains", "014E4174C7743A3B4402F3D8C7E852C5BFB876DB3D00809D44", Hour: 20.5f),
        new("Cheaters Run", "01182FD846A110D5438BCEF247C6F49B3F854EAD3D00809D44", Hour: 6.2f),
        new("Darkfinger", "01BA3C904494C12F440963EDC76965D93F62EA56BB00007544", Hour: 19f),
        new("Deadlands", "010080FB4500401D4400A04CC678D072BFB9C2343DECABE242", Hour: 2f, InteriorBuilding: "33.29:748-Newwworld-INGAME"),
        new("Dreg", "0172B89AC7646AD0449DC589C5F2BC034040950F3E00408344", Hour: 7.5f),
        new("Fishman Island", "01252401C60A2A7244CDCFED47F24F1E3F17A585BD0000AF44", Hour: 21.6f),
        new("Flats Lagoon", "01EA669A460B1AF843B0ED38472FC71A400EE3B13D00C0B744", Hour: 22.8f),
        new("Floodlands", "01A4A65CC71CDD7B435DA3A6C77CE475BEE65138BD0000FA44", Hour: 12f, Weather: TitleWeather.LightRain),
        new("Fog Islands", "019BA7A7C788ECE144897002C70B9EE73F12F2CD3DF15E8143", Hour: 5.1f),
        new("Forbidden Isle", "015725034860546944E3F087C6A8BA0D3E6250FB3D0080C044", Hour: 22.7f),
        new("Greenbeach", "01CAB0E747A42D7E448D7A35476965D93F925F4E3C00809D44", Hour: 17f),
        new("Grey Desert", "017C16E3460EE19744A1A926C6C0F6B5BF89CE01BE00007544", Hour: 21.4f),
        new("Greyshelf", "014B3D2D4776EB04452A7E904763FA3D40470D2A3E00809D44", Hour: 21.7f),
        new("Gut", "0189818C47B7088E4348D0A5C6E7787A3FD103A73B00008C44", Hour: 12f),
        new("Heng", "012AE63E478EE9CD4489CA27C7370C71BF947FF13D00C0B744", Hour: 21.7f),
        new("Hidden Forest", "015B6517C758958E448BE3A5C7C66101C03633C13D00806344", Hour: 9f),
        new("High Bonefields", "010DC676C5B4245B44B5E98147C0F6B5BF245D2ABE0000E144", Hour: 6f),
        new("Howler Maze", "01F869BF47502AB443891BC9C66DD13140E0CC013E00809D44", Hour: 21f),
        new("Iron Valleys", "016216F4442F131644CF0308C7EFBD10C08AAB50BB00005244", Hour: 6.4f),
        new("Leviathan Coast", "01E7B483C720AAC943074B02C880EFF63F9BE3723C00D0CF44", Hour: 22.5f, Leviathans: true),
        new("Northern Coast", "01F607C4C6DFBC0F44D143C9C7F24F1E3FB4C5013E00809D44", Hour: 18f),
        new("Obedience", "016E438BC7BE39A4435C5D62C76AD23EC0B147223E00804044", Hour: 7f),
        new("Okran's Gulf", "0174464EC776109D44E66A17C72FE962BE90532F3D00C0B744", Hour: 20f),
        new("Okran's Valley", "015DD4BAC6F8F8F244288089C76DD13140EF1C21BC0000AF44", Hour: 8f),
        new("Purple Sands", "01BD13A5C7C3649944BFBBB1C723363640C8CD163E00E0DD44"),
        new("Raptor Island", "01780BE6C7104E3B44BB5E73C7A1041540857D163E0000D244", Hour: 6f),
        new("Rebirth", "01688B2CC7F26097442E1D5CC76C1C01402857203C6AB84B43"),
        new("Royal Valley", "0115CF0547C87402459F47CC47E7787A3FA835753E00C0B744", Hour: 20f),
        new("Shem", "017A6B7CC629731344C0F9A446827F3940BCBCC63D0000E144", Hour: 16f),
        new("Shun", "01453907C837869B444AD28547E852C5BFED08CFBA00408344", Hour: 6.5f),
        new("Sinkuun", "01889BC7461181B7443415F9C79D988C3FDE3E143E00C09444", Hour: 17f),
        new("Skimsands", "013256D3469863EF44716D27C7046C18C00F1372BD00809D44", Hour: 7.5f),
        new("Skinner's Roam", "0105A9C4C6AAE2774443C858C622D8233F778F283E00F0EB44"),
        new("Sniper Valley", "01286C8247E1FE164414569647AADB4840A707BF3D00609044", Hour: 22f),
        new("Sonorous Dark", "0117B89D473784D7445D73A047562437C029D0473E0040C944", Hour: 22.4f),
        new("South Wetlands", "018F20ECC6E05D3044B085A54795C05B3FB440173E00C0DA44", Hour: 6.2f),
        new("Spider Plains", "01A690BFC7C2926B4449F32D47F229E9BF7A96193E00C0B744", Hour: 22.4f),
        new("Spine Canyon", "0174339C4600A4E34402F360C745E287BFF3662F3E0080C044", Hour: 20f),
        new("Stenn Desert", "01D5E0B4C7F6E59C44FC9F5046E8C9EDBFAC1AFF3D00E07644"),
        new("Stobe's Gamble", "01759D644767830E4318E85247EF9E1DBFD0BCB93DEEBC3E43"),
        new("Stobe's Garden", "016AE5BE47A4211F435353044792B7B53F4D5474BC0080D443"),
        new("Stormgap Coast", "0183776F47D146AB448CBE9645C66101C0E9642F3C0000E144", Hour: 20.5f),
        new("The Black Desert", "0153B97346E0AB9544520D0BC7EFBD10C0611DAA3D0000E144", Hour: 21.9f),
        new("The Crags", "01EE84B24748F2DD44BC4A564744083D3F72C3783D00609044", Hour: 22.5f),
        new("The Crater", "01C484A0C7C45F9D44598F9E4748E3843F38CD4C3DE986F944"),
        new("The Eye", "016A400047277B994466EDC9C6DCA907C02EE89D3B40EC0544", Hour: 22.7f),
        new("The Great Desert", "01034E84479599C744E8E78CC7AB48CEBF4700213E0000E144", Hour: 5.3f),
        new("The Grid", "0134DB8AC74766F144A1308947827F29404CB2D73D0000E144", Hour: 21.9f),
        new("The Hook", "01F1F46DC7D004F8439FC1B44795C05B3F937DD13D0000E144", Hour: 7.5f),
        new("The Iron Trail", "015B55C2C78E7FA34320FFEFC7DB0F09C08B1DAB3D0000E144", Hour: 22.3f),
        new("The Outlands", "017EBEA447423CD54466708B450EB061BF0063C33C0080C044", Hour: 5.4f),
        new("The Pits", "01D640D1471F89C343A8E39A470E434CC0CBCC723D00005244", Hour: 5.3f),
        new("The Pits East", "01C5A70A48A51067440B8354474009CA3F340EAC3E00809D44", Hour: 7f),
        new("The Shrieking Forest", "01999198C73E939544A6FB99C762EBF13FD0F8523E0000FA44", Hour: 21.7f),
        new("The Swamp", "0100C137C70000C84200DE3C47C3F500C01F85EB3E0040E744", Hour: 16f, RidgeFooting: new(-30, 155)),
        new("The Unwanted Zone", "01BB4CA44796FD254449A1A646939B33BF5052113E0000E144", Hour: 6.3f),
        new("Vain", "01E3EF00C86C72AD4369B1AAC62DC827C0905C00BE00008C44", Hour: 18f),
        new("Venge", "01C673B546F41AB1442CD88B4645E287BF7113033E00809D44", Hour: 21.5f),
        new("Watcher's Rim", "01C1BED3C778D8EB447EBC4B47181A20C0C43F343E00C0DA44", Hour: 8f),
        new("Wend", "013C0F0DC7553C544386F774C7F84D843E7E662FBC0040C944", Hour: 14f),
    ];

    /// <summary>
    /// The <see cref="Spot"/> matching camera code <paramref name="code"/>, or null for the default Okran's Pride scene or an unlisted code.
    /// </summary>
    internal static Spot? Find(string code) =>
        Spots.FirstOrDefault(s => string.Equals(s.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A squad this far (game units, 10 cm) from the camera pivot or nearer is the one the player looked at.
    /// </summary>
    internal const float LookedAtReach = 30000;

    /// <summary>
    /// A view whose target is this near the squad shows its place.
    /// </summary>
    internal const float NearReach = 10000;

    #endregion

    #region Choosing the view

    /// <summary>
    /// The scene for a remembered region. Okran's Pride has its own staging and also covers regions with no view.
    /// </summary>
    internal static string RegionCode(string region) =>
        Spots.FirstOrDefault(s => string.Equals(s.Region, region, StringComparison.OrdinalIgnoreCase))?.Code ?? TitleComposition.OkransPride;

    /// <summary>
    /// The seasonal view temporarily takes precedence over the remembered region.
    /// </summary>
    internal static bool ChristmasMenu(int parts) => (parts & Simulation.ChristmasState.AshlandsMenu) != 0;

    /// <summary>
    /// Choose the same location at startup, on return from play and after changing the seasonal setting.
    /// </summary>
    internal static string PreferredCode(UserConfig config, Content.GameInstall install, bool preview)
    {
        if (ChristmasMenu(config.ChristmasMask)) return RegionCode("Ashlands");
        if (preview || !config.MainMenuSceneFromSave) return TitleComposition.OkransPride;
        if (config.LastTitleRegion is { } region) return RegionCode(region);
        if (config.ContinueFolder(install) is not { Length: > 0 } folder) return TitleComposition.OkransPride;

        try
        {
            return Choose(folder)?.Code ?? TitleComposition.OkransPride;
        }
        catch (Exception e) when (SaveCatalog.IsReadError(e))
        {
            Console.Error.WriteLine($"title     main menu scene: {folder}: did not read ({e.Message}); Okran's Pride");
            return TitleComposition.OkransPride;
        }
    }

    /// <summary>
    /// Centre the initial world on the selected view unless the command line already names a place.
    /// </summary>
    internal static void PlaceTitle(GameOptions game, WorldOptions world, Content.GameInstall install, UserConfig config)
    {
        bool liveTitle = (game.MeitouMainMenu ?? config.MeitouMainMenu) || ChristmasMenu(config.ChristmasMask);
        if (!game.TitlePreview && (!game.BootsToTitle || !liveTitle)) return;
        if ((world.X, world.Z) != TitleComposition.Focus || world.Town is not null || world.Zone is not null) return;

        TitleComposition.Spot = PreferredCode(config, install, game.TitlePreview);
        (world.X, world.Z) = TitleComposition.Focus;
        Console.WriteLine($"title     main menu scene: {Find(TitleComposition.Spot)?.Region ?? "Okran's Pride"} {TitleComposition.Spot}");
    }

    /// <summary>
    /// The view for the save in <paramref name="folder"/>; null when it has no quick.save, no place or no view that fits.
    /// </summary>
    static Spot? Choose(string folder)
    {
        string quick = Path.Combine(folder, SaveFolder.QuickSaveName);
        if (!File.Exists(quick)) return null;

        var game = new SaveGame(SaveFile.Read(File.ReadAllBytes(quick)));
        if (SquadPlace(game) is not { } at) return null;

        return Choose(new Vector2(at.X, at.Z), game.Camera.Area, Spots);
    }

    /// <summary>
    /// Where the player's squad stood: of the player faction's live squads (members, not dead, off the origin), the one nearest the camera
    /// pivot within <see cref="LookedAtReach"/>, else the first in the squad order; with none, the camera pivot itself.
    /// </summary>
    internal static Vector3? SquadPlace(SaveGame game)
    {
        string player = game.PlayerFaction?.Id ?? "";
        var squads = game.Platoons
            .Where(p => player.Length > 0 && p.FactionId == player && !p.IsDead && p.CharCount > 0)
            .OrderBy(p => p.Record.Ints.GetValueOrDefault("squad index", int.MaxValue))
            .Select(p => p.Position);
        Vector3? camera = game.Camera.Record.Vector3S.TryGetValue("pos", out var pos) && Finite(pos) && pos != Vector3.Zero ? pos : null;

        return ClosestPlace(squads, camera) ?? camera;
    }

    /// <summary>
    /// The viewer's living characters only, including on a server where other clans also have player characters.
    /// </summary>
    internal static Vector3? LastPlace(PlayerInterface player)
    {
        var places = player.Session.CurrentSnapshot.Characters
            .Where(c => player.IsViewers(c) && c.Body is not { Dead: true })
            .Select(c => c.Position);

        return ClosestPlace(places, player.Session.Camera.Current.Target);
    }

    /// <summary>
    /// The place nearest the camera within viewing reach, otherwise the first valid place in the supplied order.
    /// </summary>
    static Vector3? ClosestPlace(IEnumerable<Vector3> places, Vector3? camera)
    {
        Vector3? first = null, nearest = null;
        float reach = LookedAtReach;
        foreach (var place in places)
        {
            if (!Finite(place) || place == Vector3.Zero) continue;
            first ??= place;
            if (camera is not { } target) continue;

            float distance = Flat(place, target);
            if (distance > reach || nearest.HasValue && distance == reach) continue;

            nearest = place;
            reach = distance;
        }

        return nearest ?? first;
    }

    /// <summary>
    /// The view for a place: the nearest within <see cref="NearReach"/>, else the nearest of its region (<paramref name="region"/>, the save's
    /// banner), else none. Ties go to the earlier view.
    /// </summary>
    internal static Spot? Choose(Vector2 at, string region, IReadOnlyList<Spot> spots)
    {
        Spot? near = null, regional = null;
        float nearDistance = NearReach, regionalDistance = float.PositiveInfinity;
        foreach (var spot in spots)
        {
            if (WorldCameraCode.Decode(spot.Code) is not { } pose) continue;

            float d = Vector2.Distance(new Vector2(pose.Target.X, pose.Target.Z), at);
            if (d <= nearDistance && (near is null || d < nearDistance)) (near, nearDistance) = (spot, d);
            bool sameRegion = region.Length > 0 && string.Equals(spot.Region, region, StringComparison.OrdinalIgnoreCase);
            if (sameRegion && d < regionalDistance) (regional, regionalDistance) = (spot, d);
        }

        return near ?? regional;
    }

    /// <summary>
    /// The ground distance (x, z) between two points.
    /// </summary>
    static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    /// <summary>
    /// Whether every component is finite.
    /// </summary>
    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    #endregion
}
