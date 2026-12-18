using System.Diagnostics;
using System.Text;

namespace MockCohort.Plan;

/// <summary>
/// SplitMix64. <see cref="Random"/> may change its sequence between .NET versions,
/// which would change the cohort for the same seed.
/// </summary>
public sealed class DeterministicRandom
{
    private ulong _state;

    private DeterministicRandom(ulong state)
    {
        _state = state;
    }

    /// <summary>
    /// Each scope has its own sequence, so changing one file or page leaves the others as they were.
    /// </summary>
    public static DeterministicRandom Create(int seed, string scope)
    {
        const ulong offsetBasis = 14695981039346656037;
        const ulong prime = 1099511628211;

        var hash = offsetBasis;
        foreach (var b in Encoding.UTF8.GetBytes($"{seed}/{scope}"))
        {
            hash = (hash ^ b) * prime;
        }
        return new(hash);
    }

    private ulong NextBits()
    {
        _state += 0x9E3779B97F4A7C15;
        var z = _state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }

    public int Next(int exclusiveMax)
    {
        Debug.Assert(exclusiveMax > 0);
        return (int) (NextBits() % (ulong) exclusiveMax);
    }

    public float Next(float min, float max)
    {
        var unit = (NextBits() >> 40) / (float) (1 << 24);
        return min + unit * (max - min);
    }

    public T Pick<T>(IReadOnlyList<T> items)
    {
        return items[Next(items.Count)];
    }

    public T[] Shuffle<T>(IEnumerable<T> items)
    {
        var ret = items.ToArray();
        for (int i = ret.Length - 1; i > 0; i--)
        {
            var j = Next(i + 1);
            (ret[i], ret[j]) = (ret[j], ret[i]);
        }
        return ret;
    }
}
