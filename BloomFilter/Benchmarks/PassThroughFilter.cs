using BloomFilter.Filters;

namespace BloomFilter.Benchmarks;

/// <summary>
/// A membership filter that rules nothing out, so every check goes on to the database. It is the "no bloom filter"
/// case of <see cref="KnownUsersCheckBenchmarks"/>.
/// </summary>
/// <remarks>
/// <see cref="MightContain"/> always returns <see langword="true"/>, which keeps the <see cref="IMembershipFilter"/>
/// contract with a 100% false-positive rate.
/// </remarks>
internal sealed class PassThroughFilter : IMembershipFilter
{
    /// <inheritdoc />
    public void Add(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
    }

    /// <inheritdoc />
    public bool MightContain(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return true;
    }
}