using System.Numerics.Tensors;

namespace MediaSorter.Core.People;

internal static class PeopleGrouping
{
    public const float SamePerson = 0.4f;
    private const int MostRounds = 30;

    private sealed record Pair(int First, int Second, float Likeness);

    private readonly record struct Shot(string Path, double? Moment);

    private sealed class Cluster(int person)
    {
        private readonly float[] _sum = new float[FaceSignature.Length];

        public int Person { get; } = person;
        public int Count { get; private set; }
        public HashSet<Shot> Shots { get; } = [];
        public HashSet<int> NotPeople { get; } = [];

        public void Add(FaceInFile seen)
        {
            TensorPrimitives.Add(_sum, seen.Face.Direction, _sum);
            Count++;
            Shots.Add(ShotOf(seen));
            NotPeople.UnionWith(seen.Face.NotPeople);
        }

        public void Absorb(Cluster other)
        {
            TensorPrimitives.Add(_sum, other._sum, _sum);
            Count += other.Count;
            Shots.UnionWith(other.Shots);
            NotPeople.UnionWith(other.NotPeople);
        }

        public float Likeness(FaceInFile seen) => TensorPrimitives.Dot(_sum, seen.Face.Direction) / Count;

        public float Likeness(Cluster other) => TensorPrimitives.Dot(_sum, other._sum) / Count / other.Count;

        public bool CanBe(Cluster other) => !NotPeople.Contains(other.Person) && !other.NotPeople.Contains(Person) && !Shots.Overlaps(other.Shots);
    }

    public static void Group(IReadOnlyList<FaceInFile> faces, Func<int> newPerson, Action<int, int> join, Func<int, bool> isNamed, CancellationToken ct)
    {
        var clusters = new Dictionary<int, Cluster>();
        foreach (var seen in faces.Where(f => f.Face.Person is not null))
            ClusterOf(seen.Face.Person!.Value).Add(seen);

        foreach (var seen in faces.Where(f => f.Face.Person is null).OrderByDescending(f => f.Face.Area.Size))
        {
            ct.ThrowIfCancellationRequested();
            var best = clusters.Values
                .Where(c => !seen.Face.NotPeople.Contains(c.Person) && !c.Shots.Contains(ShotOf(seen)))
                .Select(c => (Cluster: c, Likeness: c.Likeness(seen)))
                .Where(c => c.Likeness >= SamePerson)
                .OrderByDescending(c => c.Likeness)
                .FirstOrDefault().Cluster ?? ClusterOf(newPerson());
            best.Add(seen);
            seen.Face.Person = best.Person;
        }
        JoinAlike(clusters, join, isNamed, ct);

        Cluster ClusterOf(int person)
        {
            if (!clusters.TryGetValue(person, out var cluster))
                clusters[person] = cluster = new Cluster(person);
            return cluster;
        }
    }

    private static void JoinAlike(Dictionary<int, Cluster> clusters, Action<int, int> join, Func<int, bool> isNamed, CancellationToken ct)
    {
        for (int round = 0; round < MostRounds; round++)
        {
            var all = clusters.Values.ToArray();
            var pairs = new Pair?[all.Length];
            Parallel.For(0, all.Length, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i =>
            {
                for (int j = i + 1; j < all.Length; j++)
                    if (all[i].Likeness(all[j]) is var likeness && likeness >= SamePerson && likeness > (pairs[i]?.Likeness ?? 0)
                        && !(isNamed(all[i].Person) && isNamed(all[j].Person)) && all[i].CanBe(all[j]))
                        pairs[i] = new Pair(i, j, likeness);
            });

            var used = new HashSet<int>();
            foreach (var (first, second, _) in pairs.OfType<Pair>().OrderByDescending(p => p.Likeness))
            {
                if (used.Contains(first) || used.Contains(second))
                    continue;
                used.Add(first);
                used.Add(second);
                bool keepsSecond = isNamed(all[second].Person) || !isNamed(all[first].Person) && all[second].Count > all[first].Count;
                var (kept, dropped) = keepsSecond ? (all[second], all[first]) : (all[first], all[second]);
                kept.Absorb(dropped);
                clusters.Remove(dropped.Person);
                join(dropped.Person, kept.Person);
            }
            if (used.Count == 0)
                return;
        }
    }

    private static Shot ShotOf(FaceInFile seen) => new(seen.File.Path, seen.Face.Moment);
}
