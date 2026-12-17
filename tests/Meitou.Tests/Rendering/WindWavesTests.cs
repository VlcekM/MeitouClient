using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Water;
using Meitou.Game.Rendering.Water.WindWaves;


namespace Meitou.Tests.Rendering;

/// <summary>
/// The wind waves (<see cref="WindWavesSimulation"/>, the WaveWorks port) and what the water's shaders need of them.
/// </summary>
public class WindWavesTests
{
    /// <summary>
    /// Per cascade, x, y and z (metres) of the texels <see cref="TexelAt"/> names after one step of <see cref="Settings"/>: the port's output
    /// on ARM64, where its harness found it bit-identical to the original library.
    /// </summary>
    static readonly float[][] Reference =
    [
        [-0.017349243f, -0.053009033f, 0.62890625f, -0.47314453f, -0.09313965f, -0.41748047f, 0.46533203f, 0.1619873f, 0.84375f, 0.005962372f, 0.099487305f, 0.22192383f, 0.18371582f, 0.13464355f, 0.8461914f, 0.16320801f, 0.08703613f, -0.6035156f],
        [-0.43823242f, -0.07720947f, 0.048034668f, 0.15124512f, -0.010826111f, 0.26708984f, -0.2154541f, -0.17712402f, -0.08959961f, -0.034484863f, 0.029205322f, 0.12005615f, 0.23095703f, 0.2310791f, 0.30810547f, -0.12878418f, -0.11773682f, -0.13916016f],
        [0.028823853f, 0.072509766f, 0.019104004f, 0.0071868896f, 0.045043945f, 0.02079773f, -0.047943115f, -0.0072021484f, 0.034851074f, 0.07562256f, 0.052001953f, -0.06262207f, 0.011756897f, 0.016281128f, 0.08520508f, 0.008583069f, 0.020324707f, 0.04663086f],
        [0.012649536f, 0.0024528503f, -0.014671326f, -0.014762878f, 0.009506226f, 0.0050964355f, -6.2823296E-05f, -0.003648758f, -0.0007214546f, -0.00818634f, 0.0040397644f, -0.014312744f, -0.006263733f, -0.0060539246f, 0.019332886f, -0.0064468384f, 0.0046539307f, -0.0042762756f],
    ];

    /// <summary>
    /// Beaufort force 5 from the south-west-west over WaveWorks' own 1000 m period, at 123.5 s.
    /// </summary>
    static WindWavesSettings Settings(double time = 123.5)
    {
        var spectrum = new SpectrumSettings
        {
            WindDirection = Vector2.Normalize(new Vector2(3, 1)),
            WindSpeed = 5,
            WindDistance = 100,
            WindDependency = 1,
            SpectrumPeaking = 3.3f,
            AmplitudeMultiplier = 1,
        };
        var foam = new FoamSettings { WhitecapsThreshold = 0.5f, GenerationThreshold = 0.37f, GenerationRate = 6, SpreadSpeed = 2.34f, RetentionPerSecond = 0.47f };

        return new WindWavesSettings
        {
            BaseSpectrum = spectrum,
            SwellSpectrum = spectrum with { AmplitudeMultiplier = 0 },
            Foam = foam,
            Quality = WindWavesQuality.High,
            UseBeaufortScale = true,
            SimulationPeriod = 1000,
            LateralMultiplier = 1,
            GlobalTime = time,
        };
    }

    /// <summary>
    /// The texel the <paramref name="k"/>-th reference value was taken from.
    /// </summary>
    static int TexelAt(int k, int n) => (k * 7919 + 13) % (n * n);

    /// <summary>
    /// A copy of every cascade's displacement halves.
    /// </summary>
    static ushort[][] Displacements(WindWavesSimulation simulation)
    {
        var all = new ushort[WindWavesParameters.CascadeCount][];
        for (int c = 0; c < all.Length; c++)
        {
            Assert.Equal(WindWavesResult.Success, simulation.GetDisplacements(c, out var texels));
            all[c] = texels.ToArray();
        }

        return all;
    }

    [Fact]
    public void A_step_gives_the_original_librarys_displacements()
    {
        var simulation = new WindWavesSimulation(WindWavesQuality.High);
        Assert.Equal(WindWavesResult.Success, simulation.SetSettings(Settings()));
        simulation.RunStep();

        var texels = Displacements(simulation);
        int n = simulation.CascadeResolution(0);
        for (int c = 0; c < Reference.Length; c++)
        {
            // Other processors and C runtimes round the spectrum's sines and exponentials differently: within 0.2 % of the cascade's largest value.
            float tolerance = 2e-3f * Reference[c].Max(MathF.Abs);
            for (int i = 0; i < Reference[c].Length; i++)
            {
                float value = WindWavesMath.HalfToFloat(texels[c][TexelAt(i / 3, n) * 4 + i % 3]);
                Assert.InRange(value, Reference[c][i] - tolerance, Reference[c][i] + tolerance);
            }
        }
    }

    [Fact]
    public void The_thread_pools_step_and_each_task_run_once_by_hand_give_the_plain_steps_texels()
    {
        var plain = new WindWavesSimulation(WindWavesQuality.High);
        var pooled = new WindWavesSimulation(WindWavesQuality.High);
        var byHand = new WindWavesSimulation(WindWavesQuality.High);
        using var steps = new WindWaveSteps();
        foreach (double time in new[] { 123.5, 123.6 })
        {
            foreach (var simulation in new[] { plain, pooled, byHand })
                Assert.Equal(WindWavesResult.Success, simulation.SetSettings(Settings(time)));

            plain.RunStep();
            steps.Run(pooled);
            var stages = byHand.BeginStep().ToArray();
            for (int stage = 0; stage < stages.Length; stage++)
            {
                Assert.False(byHand.IsStepComplete);
                for (int task = stages[stage].TaskCount - 1; task >= 0; task--)
                    Assert.Equal(WindWavesResult.Success, byHand.RunTask(stage, task));
            }

            Assert.True(pooled.IsStepComplete);
            Assert.True(byHand.IsStepComplete);
            Assert.Equal(Displacements(plain), Displacements(pooled));
            Assert.Equal(Displacements(plain), Displacements(byHand));
        }
    }

    [Fact]
    public void A_step_allocates_nothing()
    {
        // Unoptimised code allocates in a step (24 bytes a task), the shipped build must not.
        var debuggable = typeof(WindWavesSimulation).Assembly.GetCustomAttribute<System.Diagnostics.DebuggableAttribute>();
        Assert.SkipWhen(debuggable?.IsJITOptimizerDisabled == true, "needs an optimised build (-c Release)");

        var simulation = new WindWavesSimulation(WindWavesQuality.High);
        var settings = Settings();
        for (int warm = 0; warm < 60; warm++) Step(simulation, ref settings);   // the runtime's tiers allocate while they recompile the step

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 5; i++) Step(simulation, ref settings);

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    /// <summary>
    /// The next step, a thirtieth of a second on, on this thread alone.
    /// </summary>
    static void Step(WindWavesSimulation simulation, ref WindWavesSettings settings)
    {
        settings.GlobalTime += 1 / 30.0;
        settings.ElapsedTime = 1 / 30f;
        simulation.SetSettings(settings);
        simulation.RunStep(parallel: false);
    }

    [Fact]
    public void The_waters_constants_lie_where_std140_puts_the_shaders_block()
    {
        var members = Regex.Matches(WaterRenderer.ConstantsBlock, @"^\s*(vec4|mat4|uint)\s+(\w+);", RegexOptions.Multiline);
        var fields = typeof(WaterRenderer.WaterConstants)
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .ToDictionary(f => f.Name, f => f.GetCustomAttribute<FieldOffsetAttribute>()!.Value, StringComparer.OrdinalIgnoreCase);

        int offset = 0;
        foreach (Match member in members)
        {
            (int align, int size) = member.Groups[1].Value switch { "uint" => (4, 4), "mat4" => (16, 64), _ => (16, 16) };
            offset = (offset + align - 1) / align * align;
            Assert.Equal(offset, fields[member.Groups[2].Value]);
            offset += size;
        }

        Assert.Equal(fields.Count, members.Count);
        Assert.Equal((offset + 15) / 16 * 16, Marshal.SizeOf<WaterRenderer.WaterConstants>());
    }

    [Fact]
    public void The_legacy_waves_are_a_launch_option_alone()
    {
        Assert.False(WorldOptions.Parse([])!.WaterLegacyWaves);
        Assert.True(WorldOptions.Parse(["--water-legacy-waves"])!.WaterLegacyWaves);

        // What is saved is a setting of the menu's: none is the legacy waves'.
        var options = new WorldOptions { WaterLegacyWaves = true };
        var names = WorldFrame.LiveSwitches(options, () => null, () => null, () => null).Select(e => e.Name);
        Assert.DoesNotContain(names, name => name.Contains("legacy", StringComparison.OrdinalIgnoreCase));
    }
}
