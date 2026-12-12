using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Physics;
using Meitou.Data.World;

namespace Meitou.Data.Characters;

/// <summary>
/// A light a character carries (docs/formats/lights.md "Carried lanterns"): the bone it hangs from and the light at its binding-pose position
/// (model space).
/// </summary>
public sealed record CarriedLight(string Bone, WorldLight Light);

/// <summary>
/// The lanterns of worn records (docs/formats/lights.md "Carried lanterns"): a record's <c>physics attachment</c> (CHARACTER_PHYSICS_ATTACHMENT)
/// names a LIGHT in <c>light data</c>, a bone in <c>bone name</c> and a physics file whose bodies hang from that bone, with the lantern's meshes as
/// the bodies' points. The light sits at the hanging body (engine choice, <b>Observed</b>: the body the original lights is chosen from a list whose
/// filling is <b>Unknown</b>). The files pose the bodies away from where gravity leaves them (the belt lantern about 57 degrees forward of
/// straight down from its joint, the Garru Backpack's pole above its hinge's limit); the original's physics lets them fall and swing, and Meitou
/// holds them at their rest (<see cref="PhysicsRestPose"/>) without the swing (engine choice). Lit only at night, as every such light is created
/// with the night flag.
/// </summary>
public static class CarriedLights
{
    /// <summary>
    /// Each physics file by path (ignoring case) with its bodies' rest (<see cref="PhysicsRestPose.Of"/>); null when it does not read.
    /// </summary>
    static readonly ConcurrentDictionary<string, (PhysicsFile File, Matrix4x4[] RestTurns)?> FileCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The light <paramref name="worn"/> carries: its first <c>physics attachment</c>'s LIGHT at the attachment's settled hanging body (the female
    /// file when <paramref name="female"/> and set, else the male one), its power rolled with <paramref name="random"/>; null when any link is missing.
    /// </summary>
    public static CarriedLight? From(GameDatabase db, string installRoot, GameRecord worn, bool female, Random random)
    {
        if (worn.GetReferences("physics attachment") is not [var link, ..] || db.Find(link.TargetStringId) is not { } attachment)
            return null;
        if (attachment.GetReferences("light data") is not [var lightLink, ..]
                || db.Find(lightLink.TargetStringId) is not { Type: FcsRecordType.Light } light)
            return null;
        if (PhysicsOf(installRoot, attachment, female) is not { } physics || Hanging(physics.File) is not { } body) return null;
        var at = Vector3.Transform(physics.File.Actors[body].Position, physics.RestTurns[body]);

        // Power: brightness plus a roll in ±variance/2, as a building's lights (the original rolls when it creates the light).
        float power = light.GetFloat("brightness") + (random.NextSingle() - 0.5f) * light.GetFloat("variance");
        return new CarriedLight(attachment.GetString("bone name"),
            WorldLights.FromRecord(light, at, -Vector3.UnitY, power, WorldLightRule.Night, $"carried:{attachment.StringId}", worn.StringId));
    }

    /// <summary>
    /// The meshes of the lantern <paramref name="worn"/> carries: every point of its first <c>physics attachment</c>'s bodies that names a mesh (the
    /// Garru Backpack's pole and lamp, the belt lantern's lamp), held by the attachment's bone at the point's binding-pose placement and scale, its
    /// body at rest (engine choice, as the light: the bodies do not swing), in the attachment's <c>material</c> (the meshes' own material,
    /// <c>StaticObject</c>, has only a black texture). None when a link is missing.
    /// </summary>
    public static IEnumerable<CharacterPart> Meshes(GameDatabase db, string installRoot, GameRecord worn, bool female)
    {
        if (worn.GetReferences("physics attachment") is not [var link, ..] || db.Find(link.TargetStringId) is not { } attachment
                || PhysicsOf(installRoot, attachment, female) is not var (file, rest))
            yield break;

        string bone = attachment.GetString("bone name");
        var material = attachment.GetReferences("material") is [var m, ..] ? db.Find(m.TargetStringId) : null;
        for (int a = 0; a < file.Actors.Count; a++)
        {
            foreach (var point in file.Actors[a].Points.Where(p => p.Mesh.Length > 0))
            {
                var pose = Matrix4x4.CreateScale(point.Scale) * Matrix4x4.CreateFromQuaternion(point.Rotation)
                    * Matrix4x4.CreateTranslation(point.Position) * rest[a];
                yield return new CharacterPart
                {
                    Record = worn, Mesh = point.Mesh, Field = "physics attachment", Mode = AttachMode.Bone, BindPose = (bone, pose),
                    Material = material,
                };
            }
        }
    }

    /// <summary>
    /// The attachment's physics file (the female one when <paramref name="female"/> and set, else the male one); null when it names none or the file
    /// does not read.
    /// </summary>
    static (PhysicsFile File, Matrix4x4[] RestTurns)? PhysicsOf(string installRoot, GameRecord attachment, bool female)
    {
        string path = attachment.GetPath(female ? "file female" : "file male");
        if (path.Length == 0) path = attachment.GetPath("file male");
        if (path.Length == 0) return null;

        return FileCache.GetOrAdd(CharacterGenerator.Resolve(installRoot, path), static p =>
        {
            try
            {
                var file = PhysicsFile.ReadFile(p);
                return (file, PhysicsRestPose.Of(file));
            }
            catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException)
            {
                return null;
            }
        });
    }

    /// <summary>
    /// The body that hangs from a spherical joint (below its anchor, not the <c>root</c> body) of the last such joint; null when the file has none.
    /// </summary>
    static int? Hanging(PhysicsFile file)
    {
        int? found = null;
        foreach (var joint in file.Joints.Where(j => j.Type == PhysicsJointType.Spherical))
            foreach (int a in new[] { joint.Actor0, joint.Actor1 })
                if (a >= 0 && a < file.Actors.Count && file.Actors[a] is { Name: not "root" } body && body.Position.Y < joint.Anchor.Y)
                    found = a;
        return found;
    }
}
