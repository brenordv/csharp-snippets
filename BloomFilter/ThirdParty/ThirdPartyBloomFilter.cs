using System.Runtime.InteropServices;
using BloomFilter.Filters;

namespace BloomFilter.ThirdParty;

/// <summary>
/// Puts the in-memory bloom filter from the BloomFilter.NetCore package behind <see cref="IMembershipFilter"/>.
/// </summary>
/// <remarks>
/// <para>
/// The package filter hashes with XXH3 and receives each value's UTF-16 bytes, exactly like the hand-rolled
/// filter, so comparing the two measures the filter design rather than the hash.
/// </para>
/// <para>
/// The package validates the sizing arguments and throws <see cref="ArgumentOutOfRangeException"/> for a
/// non-positive item count or a rate outside (0, 1). Its range check lets a NaN rate through.
/// </para>
/// </remarks>
/// <param name="expectedItems">How many values the filter is expected to hold.</param>
/// <param name="falsePositiveRate">The target false-positive rate, between 0 and 1 exclusive.</param>
public sealed class ThirdPartyBloomFilter(int expectedItems, double falsePositiveRate) : IMembershipFilter, IDisposable
{
    private readonly IBloomFilter _filter = FilterBuilder.Create()
        .ExpectingElements(expectedItems)
        .WithErrorRate(falsePositiveRate)
        .UsingHashMethod(HashMethod.XXHash3)
        .BuildInMemory();

    /// <inheritdoc />
    public void Add(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _ = _filter.Add(MemoryMarshal.AsBytes(value.AsSpan()));
    }

    /// <inheritdoc />
    public bool MightContain(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return _filter.Contains(MemoryMarshal.AsBytes(value.AsSpan()));
    }

    /// <summary>
    /// Releases the package filter.
    /// </summary>
    public void Dispose()
    {
        _filter.Dispose();
    }
}