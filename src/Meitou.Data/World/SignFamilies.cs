namespace Meitou.Data.World;

/// <summary>
/// How a sign BUILDING (<c>is sign</c>) is mounted, by the folder of its parts' meshes: the wall brackets of <c>data\buildings\signs</c>, the
/// signboards of <c>data\buildings\misc</c> and the banners of the furniture. <b>Verified</b> (base game exterior layouts, 2026-12-14, listing every
/// sign of Outpost s-III's layouts): each family is placed at its own angle on the same wall (the signboards turned about 90 degrees from the
/// brackets), so a sign stands right only at a spot made for its family. The brackets' arms reach out of the wall along their +X; the police sign
/// faces both ways and is set either way round. docs/simulation.md "Shop signs".
/// </summary>
public static class SignFamilies
{
    /// <summary>
    /// The family of <paramref name="sign"/>: the folder of its first part's mesh, lower case with forward slashes; "" when no part has a mesh.
    /// </summary>
    public static string Of(GameDatabase db, GameRecord sign)
    {
        foreach (var part in sign.GetReferences("parts"))
        {
            if (db.Find(part.TargetStringId)?.GetPath("phs or mesh") is not { Length: > 0 } mesh) continue;

            string folder = Path.GetDirectoryName(mesh.Replace('\\', '/')) ?? "";
            return folder.Replace('\\', '/').TrimStart('.', '/').ToLowerInvariant();
        }

        return "";
    }
}
