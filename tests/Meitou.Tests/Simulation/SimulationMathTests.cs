using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Meitou.Data;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The simulation's math is platform-independent: its rotations keep CoreMathSharp's rounding, and it calls no platform transcendental.
/// </summary>
public class SimulationMathTests
{
    /// <summary>
    /// The name prefixes of the System.Math and MathF functions that come from the platform's C library.
    /// </summary>
    static readonly string[] Transcendentals = ["Sin", "Cos", "Tan", "Asin", "Acos", "Atan", "Exp", "Log", "Pow"];

    /// <summary>
    /// The axis matrices hold the correctly rounded sine and cosine of the angle bit for bit, at signed zero, single-precision pi and the largest
    /// finite float.
    /// </summary>
    [Theory]
    [InlineData(0x80000000u, 0x80000000u, 0x3f800000u)]
    [InlineData(0x40490fdbu, 0xb3bbbd2eu, 0xbf800000u)]
    [InlineData(0x7f7fffffu, 0xbf0599b3u, 0x3f5a5f96u)]
    public void Axis_matrices_preserve_the_rounded_sine_and_cosine(uint angle, uint sin, uint cos)
    {
        float radians = BitConverter.UInt32BitsToSingle(angle);
        var x = SimRotation.AroundX(radians);
        var y = SimRotation.AroundY(radians);
        var z = SimRotation.AroundZ(radians);

        foreach (float value in new[] { x.M23, y.M31, z.M12 })
            Assert.Equal(sin, BitConverter.SingleToUInt32Bits(value));
        foreach (float value in new[] { x.M32, y.M13, z.M21 })
            Assert.Equal(sin ^ 0x80000000u, BitConverter.SingleToUInt32Bits(value));
        foreach (float value in new[] { x.M22, x.M33, y.M11, y.M33, z.M11, z.M22 })
            Assert.Equal(cos, BitConverter.SingleToUInt32Bits(value));
    }

    /// <summary>
    /// The compiled simulation references no platform transcendental and no System.Numerics rotation built from an angle.
    /// </summary>
    [Fact]
    public void Simulation_assembly_uses_portable_transcendentals()
    {
        using var stream = File.OpenRead(typeof(global::Meitou.Simulation.World).Assembly.Location);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var calls = new List<string>();

        foreach (var handle in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(handle);
            if (member.Parent.Kind != HandleKind.TypeReference) continue;

            var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
            string ns = metadata.GetString(type.Namespace);
            string owner = metadata.GetString(type.Name);
            string name = metadata.GetString(member.Name);
            if (IsPlatformMath(ns, owner, name)) calls.Add(owner + "." + name);
        }

        Assert.Empty(calls);
    }

    /// <summary>
    /// Whether <paramref name="owner"/>.<paramref name="name"/> evaluates a transcendental with the platform's math.
    /// </summary>
    static bool IsPlatformMath(string ns, string owner, string name)
    {
        if (ns == "System.Numerics" && owner is "Matrix4x4" or "Quaternion")
            return name is "CreateFromAxisAngle" or "CreateFromYawPitchRoll" or "CreateRotationX" or "CreateRotationY" or "CreateRotationZ"
                or "Slerp";

        if (ns != "System" || owner is not ("MathF" or "Math" or "Single" or "Double" or "Half")) return false;

        return name is "Cbrt" or "RootN" or "Hypot"
            || Transcendentals.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal));
    }
}
