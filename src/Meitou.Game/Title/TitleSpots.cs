using System.Numerics;
using Meitou.Data.Save;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Title;

/// <summary>
/// The Meitou main menu's scene from the save Continue loads ("Main menu scene: Where you left off", off by default): the title view is the
/// nearest of <see cref="Spots"/> to where the player's squad stood in that save, else one of its region, else Okran's Pride
/// (<see cref="TitleComposition.OkransPride"/>). The save's <c>quick.save</c> alone is read, before the world loads round the view.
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
        /// Clear default title sky with morning dust.
        /// </summary>
        None,

        /// <summary>
        /// Red rain (<c>Kenshi_red_rain</c>).
        /// </summary>
        RedRain,

        /// <summary>
        /// Ashlands falling ash (<c>Kenshi_Ash-Flakes</c>).
        /// </summary>
        AshFlakes,

        /// <summary>
        /// Light rain (<c>light rain</c>).
        /// </summary>
        LightRain,
    }

    /// <summary>
    /// A title view: the BIOME_GROUP name of its region (as the save's region banner names it, CAMERA <c>area</c>), its camera code, and optional
    /// presentation overrides (hour of day, forced weather and strength, interior building key to open with bar NPCs, or distant Leviathans).
    /// </summary>
    internal sealed record Spot(
        string Region,
        string Code,
        float? Hour = null,
        TitleWeather Weather = TitleWeather.None,
        float WeatherStrength = 1,
        string? InteriorBuilding = null,
        bool Leviathans = false);

    /// <summary>
    /// The views a save's place can pick, framed for the title in the game's regions (the wanderer and ridge are staged in each outdoor view as at
    /// Okran's Pride; the road fight and staged watchtower are in Okran's Pride only).
    /// </summary>
    internal static readonly Spot[] Spots =
    [
        new("Stobe's Garden", "016AE5BE47A4211F435353044792B7B53F4D5474BC0080D443"),
        new("Venge", "015017C14650048E44DCAA8F4693B9F8BFB88E2E3E0000FA44"),
        new("Obedience", "0141658DC72A904943ED0364C72C5420C05DBF1BBE87885043"),
        new("The Swamp", "01F81335C716F77F43C62F41476131753EAA5BDD3BDD9B7142"),
        new("Fog Islands", "01BAABA7C78541CF44CFA002C71F4CCF3F206CA83CF15E8143", Hour: 22.25f),
        new("Ashlands", "01116CC4475B22994503B7F3473F47D1BF131B793E297E6343", Weather: TitleWeather.AshFlakes),
        new("The Great Desert", "012B7682473314B6440F568CC731490AC0AAD89EBC3E329C44"),
        new("The Great Desert", "01854882474186A74428FF8CC782B2E5BFF419A53D3E128044"),
        new("Spine Canyon", "0134E0D546A068A844600B56C730E227C0EAC340BD00F0EB44"),
        new("Skimsands", "01C562D346B53FCC4421132BC779C303C0E67BF63D0000FA44"),
        new("Vain", "0141BBD6C7FBAE00433A8F43C5995E163F8BFAE9BCF19D7941"),
        new("Deadlands", "010080FB4500401D4400A04CC678D072BFB9C2343DECABE242", Hour: 2f, InteriorBuilding: "33.29:748-Newwworld-INGAME"),
        new("The Eye", "01632E0047FFF3864438B8C9C6E6800BC0C70F39BD40EC0544"),
        new("Floodlands", "01A4A65CC71CDD7B435DA3A6C77CE475BEE65138BD0000FA44", Hour: 12f, Weather: TitleWeather.LightRain),
        new("Shem", "011B8581C669318043C9CAAA46BD5205BFF1FC333D00A03E44"),
        new("Flats Lagoon", "0117689C467481C743B8D6384741DD0F402AD2E03BE1622543", Hour: 22.5f),
        new("Bonefields", "016DF007C653EDDB438A579E47F0852FC0EC804EBE10E48343"),
        new("Border Zone", "015FEE47C76AE1C444460842457E3E2040EEF8523E6614BB44"),
        new("The Crater", "01C484A0C7C45F9D44598F9E4748E3843F38CD4C3DE986F944"),
        new("Arach", "0106A5DEC740D01B436F306A47BBD12B40510C1C3D00802244", Weather: TitleWeather.RedRain),
        new("Bast", "019BC1B545CBC007443E94C0C7E3D6C13FBDE2803D0000FA44"),
        new("Burning Forest", "011F077EC6A6812F44CC8F2C47B9798EBFE931BA3C00A0A544"),
        new("Cannibal Plains", "01465165C7BE806044B7CDDCC7A6DA0C3F3259AF3C0000FA44", Weather: TitleWeather.LightRain, WeatherStrength: 0.45f),
        new("Leviathan Coast", "01E7B483C720AAC943074B02C880EFF63F9BE3723C00D0CF44", Hour: 22.5f, Leviathans: true),
        new("Stobe's Gamble", "01759D644767830E4318E85247EF9E1DBFD0BCB93DEEBC3E43"),
        new("The Shrieking Forest", "01CB4198C70C548B44773299C72C0A07407469103E0000FA44"),
        new("The Shrieking Forest", "0195FF9AC7941C6244552796C7BFD9DB3F9B1E3F3E00C0C144"),
        new("The Swamp", "01E7FE12C73EB7D542341E2D47F9D232BB2A30743EA6292F44"),
        new("The Crags", "019C03B94701132844E4FF5B47F8A363BEC34A823E00C0C144"),
        new("The Outlands", "010EF1C447F9552143458CF04398FF3740D0F92F3D0000FA44"),
        new("Stenn Desert", "01D5E0B4C7F6E59C44FC9F5046E8C9EDBFAC1AFF3D00E07644"),
        new("Purple Sands", "01BD13A5C7C3649944BFBBB1C723363640C8CD163E00E0DD44"),
        new("Skinner's Roam", "0105A9C4C6AAE2774443C858C622D8233F778F283E00F0EB44"),
        new("Royal Valley", "01225B0247B8B9AA44FCBBC94762B929C0680DF9BDEFC00542"),
        new("Rebirth", "01688B2CC7F26097442E1D5CC76C1C01402857203C6AB84B43"),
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
    /// When booting to the Meitou main menu with "Where you left off" and the command line names no place: the title view from the save
    /// Continue loads, and the world placed round it. A save that does not read, or no view that fits, keeps Okran's Pride.
    /// </summary>
    internal static void UseLastSave(GameOptions game, WorldOptions world, Content.GameInstall install, UserConfig config)
    {
        if (!game.BootsToTitle || !config.MeitouMainMenu || !config.MainMenuSceneFromSave) return;
        if ((world.X, world.Z) != TitleComposition.Focus || world.Town is not null || world.Zone is not null) return;
        if (config.ContinueFolder(install) is not { Length: > 0 } folder) return;

        try
        {
            if (Choose(folder) is not { } spot) return;
            TitleComposition.Spot = spot.Code;
            (world.X, world.Z) = TitleComposition.Focus;
            Console.WriteLine($"title     main menu scene: {spot.Region} {spot.Code} (where the squad was in {folder})");
        }
        catch (Exception e) when (SaveCatalog.IsReadError(e))
        {
            Console.Error.WriteLine($"title     main menu scene: {folder}: did not read ({e.Message}); Okran's Pride");
        }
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
            .Where(p => player.Length > 0 && p.FactionId == player && IsLiveAndPlaced(p))
            .ToList();
        Vector3? camera = game.Camera.Record.Vector3S.TryGetValue("pos", out var pos) && Finite(pos) && pos != Vector3.Zero ? pos : null;
        if (squads.Count == 0) return camera;

        if (camera is { } c)
        {
            var near = squads.MinBy(p => Flat(p.Position, c))!;
            if (Flat(near.Position, c) <= LookedAtReach) return near.Position;
        }

        return squads.OrderBy(p => p.Record.Ints.GetValueOrDefault("squad index", int.MaxValue)).First().Position;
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
    /// Whether a squad of the save is alive, has members and stands somewhere real (finite, off the origin).
    /// </summary>
    static bool IsLiveAndPlaced(SavePlatoon p) => !p.IsDead && p.CharCount > 0 && Finite(p.Position) && p.Position != Vector3.Zero;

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
