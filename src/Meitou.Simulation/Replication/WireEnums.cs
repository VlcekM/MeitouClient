using Meitou.Data.Gameplay.Ai;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The check of an enum value a strict reader (<see cref="WireReader.Strict"/>) makes: the value is one the enum has, and of a flags enum one made of
/// its flags.
/// </summary>
internal static class WireEnums
{
    /// <summary>
    /// <paramref name="value"/>, or a throw when <paramref name="reader"/> is strict and it is not a value of <typeparamref name="T"/>.
    /// </summary>
    public static T Checked<T>(T value, WireReader reader) where T : struct, Enum
    {
        if (reader.Strict && !EnumValues<T>.Has(value) && !ModTaskType(value)) throw new WireException(value + " is not a " + typeof(T).Name + ".");

        return value;
    }

    /// <summary>
    /// Whether <paramref name="value"/> is a task type in the code mods' range (<see cref="SimulationExtensions.FirstModCode"/> and up): a mod's job
    /// or goal type (docs/modding.md "Mod jobs") is no value of the enum, and a joined player's order naming one, such as a building's offered job, is
    /// tested by the system that applies it.
    /// </summary>
    static bool ModTaskType<T>(T value) where T : struct, Enum =>
        typeof(T) == typeof(TaskType) && (int)(object)value >= SimulationExtensions.FirstModCode;

    /// <summary>
    /// What <typeparamref name="T"/>'s values are, worked out once.
    /// </summary>
    static class EnumValues<T> where T : struct, Enum
    {
        /// <summary>
        /// Whether the enum is a set of flags.
        /// </summary>
        static readonly bool IsFlags = typeof(T).IsDefined(typeof(FlagsAttribute), false);

        /// <summary>
        /// The bits of all the enum's values together.
        /// </summary>
        static readonly ulong Bits = Enum.GetValues<T>().Aggregate(0ul, (all, v) => all | BitsOf(v));

        /// <summary>
        /// Whether <paramref name="value"/> is a value of the enum (of a flags enum, made of its flags).
        /// </summary>
        public static bool Has(T value)
        {
            if (!IsFlags) return Enum.IsDefined(value);

            return (BitsOf(value) & ~Bits) == 0;
        }

        /// <summary>
        /// The bits of <paramref name="value"/> (a negative number of a signed enum is its two's complement).
        /// </summary>
        static ulong BitsOf(T value) => unchecked((ulong)Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
    }
}
