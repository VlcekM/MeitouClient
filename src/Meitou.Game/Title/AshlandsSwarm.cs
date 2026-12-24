using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Overlays;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Population;

namespace Meitou.Game.Title;

/// <summary>
/// The Ashlands title fight. Each group starts with one Tech Hunter surrounded by five Thralls.
/// </summary>
sealed class AshlandsSwarm
{
    /// <summary>
    /// Attackers per hunter.
    /// </summary>
    internal const int Thralls = 5;

    /// <summary>
    /// Distance from a hunter at which a Thrall starts its attack and closes back in after a lunge.
    /// </summary>
    internal const float Reach = 21;

    /// <summary>
    /// Contiguous fighter slots in one melee, with the hunter first.
    /// </summary>
    internal const int GroupSize = Thralls + 1;

    /// <summary>
    /// Screen positions on the snow between the ruin, the ridge and the tree, back to front.
    /// </summary>
    static readonly Vector2[] Clearings =
    [
        new(.615f, .490f), new(.646f, .500f), new(.692f, .504f), new(.720f, .477f),
        new(.630f, .534f), new(.667f, .540f), new(.717f, .558f), new(.754f, .521f),
        new(.612f, .578f), new(.649f, .600f), new(.694f, .598f), new(.737f, .611f),
        new(.603f, .639f), new(.643f, .656f), new(.677f, .646f), new(.715f, .666f),
        new(.579f, .678f), new(.625f, .699f), new(.665f, .720f), new(.703f, .741f),
    ];

    /// <summary>
    /// The installed beard attachment comes from the title's database.
    /// </summary>
    readonly GameDatabase _database;

    /// <summary>
    /// One costume per fighter look for the life of the title battle.
    /// </summary>
    readonly Dictionary<CharacterAppearance, CharacterAppearance> _costumes = new();

    /// <summary>
    /// Current local Santa hats setting.
    /// </summary>
    internal bool Hats { get; set; }

    /// <summary>
    /// Ground anchors for the twenty groups.
    /// </summary>
    internal IReadOnlyList<Vector3> Centres { get; }

    /// <summary>
    /// Project the clearings once with the same lens as the title.
    /// </summary>
    internal AshlandsSwarm(GameDatabase database, Func<float, float, float> ground)
    {
        _database = database;
        var camera = new WorldCamera();
        TitleComposition.Place(camera);
        Centres = Clearings
            .Select(p => TitleComposition.GroundUnder(camera, p, ground))
            .ToArray();
    }

    /// <summary>
    /// Roll the ordinary Tech Hunter's appearance and equipment for each defender. Stagger the first swings.
    /// </summary>
    internal void Spawn(World world, PopulationSystem population, TitleBattle.Side hunters, TitleBattle.Side thralls)
    {
        foreach (var centre in Centres)
        {
            var at = new Vector2(centre.X, centre.Z);
            float facing = Random.Shared.NextSingle() * MathF.Tau;
            var hunter = population.SpawnSandbox(world, hunters.Record, at, false, facing, Random.Shared.Next(1, int.MaxValue), hunters.Faction);

            for (int i = 0; i < Thralls; i++)
            {
                float angle = facing + i * MathF.Tau / Thralls;
                var point = at + new Vector2(MathF.Sin(angle), MathF.Cos(angle)) * Reach;
                var thrall = population.SpawnSandbox(world, thralls.Record, point, false, angle + MathF.PI, i + 1, thralls.Faction);

                world.Commands.Enqueue(new AttackOrder([thrall], hunter) { Tick = Random.Shared.Next(24) });
                if (i == 0) world.Commands.Enqueue(new AttackOrder([hunter], thrall) { Tick = Random.Shared.Next(12) });
            }
        }
    }

    /// <summary>
    /// Dress the hunters in Santa jackets and white beards. Thralls use the Santa hats switch.
    /// </summary>
    internal CharacterAppearance Look(int index, CharacterSnapshot fighter)
    {
        bool hunter = index % GroupSize == 0;
        var look = fighter.Appearance!;
        if (!hunter && !Hats) return look;
        if (_costumes.TryGetValue(look, out var dressed)) return dressed;

        dressed = hunter
            ? KenshmasOutfits.HunterSuit(look, _database)
            : KenshmasOutfits.ThrallHat(look);

        _costumes.Add(look, dressed);

        return dressed;
    }
}
