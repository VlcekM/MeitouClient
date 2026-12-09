using System.Numerics;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The biome banner has faded for <see cref="GroupId"/> (a BIOME_GROUP), or the host's 10 s retry while the squad stays in the group's area: the
/// active squad may banter about the area (<see cref="DialogueSystem"/>, "arrival dialog"). <see cref="Serial"/> numbers the try so the host can read
/// its result (<see cref="DialogueSystem.ArrivalResult"/>).
/// </summary>
public sealed record AreaArrival(string GroupId, int Serial = 0) : SimCommand;

/// <summary>
/// The arrival banter tries of <see cref="AreaArrival"/> and the result of the last one for the host; the banter itself is said as the dialogue
/// system's speech bubbles.
/// </summary>
sealed class AreaArrivalDialogue(DialogueSystem system, PopulationData data, DialogueDatabase dialogue)
{
    /// <summary>
    /// The last try's <see cref="AreaArrival.Serial"/> times 2, plus 1 when the host forgets the group.
    /// </summary>
    int _arrivalResult;

    /// <summary>
    /// <c>PlayerInterface::triggerAreaArrivalDialogue</c> (<c>FUN_1407ffe40</c>, docs/game/dialogue.md "Arrival banter"): with the active squad of at
    /// least 2, its members awake, not carried, not in a bed or cage, not animals, not fighting, not in a town and on screen are the candidates;
    /// nothing when a member senses an enemy; with 2 or more, the best-scoring dialogue of the group's <c>arrival dialog</c> is said between two of
    /// them (<see cref="Best"/>).
    /// </summary>
    public void Arrive(World world, AreaArrival a)
    {
        bool forget = TryArrive(world, a);
        Volatile.Write(ref _arrivalResult, a.Serial * 2 + (forget ? 1 : 0));
    }

    /// <summary>
    /// The result of the last arrival try: its <see cref="AreaArrival.Serial"/> and whether the host forgets the group (<c>FUN_140800eb0</c>: a
    /// non-zero result of the banter, squad of under 2 or a line started; an enemy sensed, under 2 candidates or no pair with a line keep the 10 s
    /// retry going).
    /// </summary>
    public (int Serial, bool Forget) ArrivalResult
    {
        get
        {
            int r = Volatile.Read(ref _arrivalResult);
            return (r >> 1, (r & 1) != 0);
        }
    }

    /// <summary>
    /// One try of <see cref="Arrive"/>; true: forget the group.
    /// </summary>
    bool TryArrive(World world, AreaArrival a)
    {
        var table = world.Characters;
        if (world.Players.SeatOf(a) is not { } seat || world.Squads.Find(seat.Squad) is not { Members.Count: >= 2 } squad) return true;
        if (data.Db.Find(a.GroupId) is not { } group) return false;
        var roots = group.GetReferences("arrival dialog")
            .Select(r => dialogue.Node(r.TargetStringId))
            .OfType<DialogueNode>()
            .Where(n => n.IsRoot)
            .ToList();
        if (roots.Count == 0) return false;
        var candidates = new List<CharacterId>();
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int s) || table.Cold(s) is not { } c) continue;

            // Only a member that is up, free, not an animal and out of melee counts for the enemy test, which aborts the whole arrival; the town
            // filter comes after it (FUN_1407ffe40 :100-121).
            if (!DialogueSystem.Awake(table, s) || !c.CarriedBy.IsNone || c.InSomething != Locks.HeldState.None
                || SquadRegistry.IsAnimal(c) || c.InCombat) continue;
            if (SensesEnemy(world, s, c)) return false;
            if (data.TownAt(table.Next[s].Position) >= 0 || !OnScreen(world, table.Next[s].Position)) continue;
            candidates.Add(id);
        }

        if (candidates.Count < 2) return false;
        if (Best(world, candidates, roots) is not { } best) return false;

        return system.StartBubbles(world, best.Speaker, best.Partner, best.Root, 0, checkRoot: true);
    }

    /// <summary>
    /// The banter to run (<c>FUN_1407ffe40</c> :160-200, <b>Verified</b>): every candidate (squad order) with every dialogue (data order) is scored
    /// (<see cref="DialogueSystem.ArrivalScore"/>) and the first with the highest score above -1 wins. The partner is the first other candidate
    /// the dialogue has a line with. Null: no candidate has a line.
    /// </summary>
    (CharacterId Speaker, CharacterId Partner, DialogueNode Root)? Best(World world, List<CharacterId> candidates, List<DialogueNode> roots)
    {
        (CharacterId, CharacterId, DialogueNode)? best = null;
        int bestScore = -1;
        foreach (var speaker in candidates)
        {
            foreach (var root in roots)
            {
                if (!MaySpeak(world, root, speaker)) continue;

                foreach (var partner in candidates)
                {
                    if (partner == speaker) continue;

                    int score = system.ArrivalScore(world, speaker, partner, root);
                    if (score < 0) continue;

                    if (score > bestScore) (best, bestScore) = ((speaker, partner, root), score);
                    break;
                }
            }
        }

        return best;
    }

    /// <summary>
    /// Whether <paramref name="speaker"/> may start <paramref name="root"/> (<c>FUN_14067e060</c>, <c>FUN_140684d70</c>, docs/game/dialogue.md
    /// "Arrival banter"): a character whose record says <c>dumb</c> only when the dialogue's <c>is character</c> names it (an empty list fails),
    /// another when the list is empty or names it.
    /// </summary>
    bool MaySpeak(World world, DialogueNode root, CharacterId speaker)
    {
        if (DialogueSystem.Cold(world, speaker) is not { } c) return false;
        return system.ListsSpeaker(root, c.RecordId);
    }

    /// <summary>
    /// The original's <c>numEnemies</c> &gt; 0: the character's senses count an enemy (<see cref="CharacterFacts.Senses"/>).
    /// </summary>
    static bool SensesEnemy(World world, int slot, CharacterCold c) => CharacterFacts.Senses(world, slot) is { Enemies: > 0 };

    /// <summary>
    /// The candidate's "on screen" test: inside the camera's view (<see cref="MedicalClock.OnScreen"/>), else within
    /// <see cref="MedicalTimeBudget.NpcRange"/> of <see cref="World.ViewPosition"/>; a world with no camera at all (headless) passes everyone. Without
    /// it a member travelling alone far from its squad banters with a mate out of sight and seems to talk to itself (#430).
    /// </summary>
    static bool OnScreen(World world, Vector3 at)
    {
        if (world.View is { } view) return MedicalClock.OnScreen(view, at);
        if (world.ViewPosition is not { } eye) return true;
        return Vector3.DistanceSquared(at, eye) <= MedicalTimeBudget.NpcRange * MedicalTimeBudget.NpcRange;
    }
}
