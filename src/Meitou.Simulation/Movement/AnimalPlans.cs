using System.Collections.Concurrent;
using Meitou.Data.Gameplay;

namespace Meitou.Simulation.Movement;

/// <summary>
/// An animal's clips with those its skeleton lacks taken out, and the fall and lying clip chosen (<see cref="AnimalPlans.Of"/>).
/// </summary>
sealed record AnimalPlan(int[] Movement, IReadOnlyList<(int Index, float Weight)> Idles, int Fall, int Lying, (string Name, int Index)[] Actions,
    AnimationLengths Lengths)
{
    /// <summary>
    /// The animal's own clip of record name <paramref name="name"/> (a job's, <c>eat</c>), else of a record named after it with a suffix (the
    /// skimmer's <c>eat (attack1)</c>); -1 when its list has none its skeleton plays.
    /// </summary>
    public int Action(string name)
    {
        foreach (var (n, i) in Actions)
            if (n == name) return i;

        foreach (var (n, i) in Actions)
            if (n.StartsWith(name, StringComparison.Ordinal) && n.Length > name.Length && n[name.Length] == ' ') return i;

        return -1;
    }
}

/// <summary>
/// The animals' plans (<see cref="AnimalPlan"/>), made once per clip set on first use from the clip library and the races' skeleton lengths; read
/// on every worker.
/// </summary>
sealed class AnimalPlans(AnimationLibrary library, AnimationLengths lengths)
{
    /// <summary>
    /// The clip library the plans index.
    /// </summary>
    AnimationLibrary Library { get; } = library;

    /// <summary>
    /// The skeleton lengths of the races.
    /// </summary>
    AnimationLengths Lengths { get; } = lengths;

    /// <summary>
    /// The plans made so far, by animal clip set and race (<see cref="Of"/>).
    /// </summary>
    readonly ConcurrentDictionary<(string RecordId, string? RaceId), AnimalPlan> _plans = new();

    /// <summary>
    /// The plan of an animal's clip set for race <paramref name="raceId"/> (null: the record's default <see cref="AnimalClips.RaceId"/>): the
    /// race's skeleton lengths (<see cref="AnimationLengths.For"/>), and when that skeleton was read, only the clips it has (a record whose clip the
    /// skeleton lacks would pose nothing: the skimmer's <c>idle1</c>); the first fall and lying candidates it has, and its other clips it has.
    /// </summary>
    public AnimalPlan Of(AnimalClips clips, string? raceId = null)
    {
        string? resolvedRace = raceId ?? clips.RaceId;
        return _plans.GetOrAdd((clips.RecordId, resolvedRace), static (_, s) =>
        {
            var (self, c, race) = s;
            var lengths = self.Lengths.For(race);
            bool known = race is not null && self.Lengths.HasSpecies(race);
            bool Has(int i) => !known || lengths.Has(self.Library.Definitions[i].Clip);
            int First(int[] list)
            {
                foreach (int i in list) if (Has(i)) return i;
                return -1;
            }
            return new AnimalPlan([.. c.Movement.Where(Has)], [.. c.Idles.Where(x => Has(x.Index))], First(c.Fall), First(c.Lying),
                [.. c.Actions.Where(x => Has(x.Index))], lengths);
        }, (this, clips, resolvedRace));
    }
}
