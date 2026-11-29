using System.IO.Hashing;
using System.Runtime.InteropServices;
using BloomFilter.Filters;

namespace BloomFilter.HandRolled;

/// <summary>
/// A bloom filter over a plain <see cref="ulong"/> bit array, sized for a target false-positive rate.
/// </summary>
/// <remarks>
/// <para>
/// Each value is hashed once, with XXH3 over its UTF-16 bytes, and all k bit positions come from the two
/// halves of that hash. <see cref="Add"/> and <see cref="MightContain"/> allocate nothing.
/// </para>
/// <para>
/// There is no locking: concurrent <see cref="Add"/> calls are unsafe. Concurrent <see cref="MightContain"/>
/// calls are safe while no <see cref="Add"/> is running.
/// </para>
/// <para>
/// The hash seed is fixed, so whoever controls the values could precompute keys that pollute the filter.
/// Not meant for attacker-controlled input.
/// </para>
/// </remarks>
public sealed class HandRolledBloomFilter : IMembershipFilter
{
    private const uint BitsPerWord = 64;

    private static readonly double Ln2Squared = Math.Log(2) * Math.Log(2);

    private readonly ulong[] _bits;
    private readonly uint _bitCount;
    private readonly int _hashCount;

    /// <summary>
    /// Creates a filter sized to hold <paramref name="expectedItems"/> values at
    /// <paramref name="falsePositiveRate"/>.
    /// </summary>
    /// <remarks>
    /// Uses the standard optimum: <c>m = ceil(-n * ln(p) / ln(2)^2)</c> bits and <c>k = round(-log2(p))</c>
    /// probes. One million values at 1% take 9,585,059 bits (about 1.14 MiB) and 7 probes.
    /// </remarks>
    /// <param name="expectedItems">How many values the filter is expected to hold.</param>
    /// <param name="falsePositiveRate">The target false-positive rate, between 0 and 1 exclusive.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="expectedItems"/> is zero or negative, <paramref name="falsePositiveRate"/> is not
    /// between 0 and 1 exclusive, or the filter would need more than <see cref="uint.MaxValue"/> bits.
    /// </exception>
    public HandRolledBloomFilter(int expectedItems, double falsePositiveRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedItems);
        if (falsePositiveRate is not (> 0d and < 1d))
        {
            throw new ArgumentOutOfRangeException(nameof(falsePositiveRate), falsePositiveRate, "The false-positive rate must be between 0 and 1, exclusive.");
        }

        var bitCount = Math.Ceiling(expectedItems * -Math.Log(falsePositiveRate) / Ln2Squared);
        if (bitCount > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedItems), expectedItems, $"The filter would need {bitCount:N0} bits; the limit is {uint.MaxValue:N0}.");
        }

        _bitCount = (uint)bitCount;
        _hashCount = Math.Max(1, (int)Math.Round(-Math.Log2(falsePositiveRate)));
        _bits = new ulong[((ulong)_bitCount + BitsPerWord - 1) / BitsPerWord];
    }

    /// <inheritdoc />
    public void Add(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var (firstHash, step) = Hash(value);
        for (var probe = 0; probe < _hashCount; probe++)
        {
            var bit = BitIndex(firstHash, step, probe);
            _bits[bit / BitsPerWord] |= 1UL << (int)(bit % BitsPerWord);
        }
    }

    /// <inheritdoc />
    public bool MightContain(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var (firstHash, step) = Hash(value);
        for (var probe = 0; probe < _hashCount; probe++)
        {
            var bit = BitIndex(firstHash, step, probe);
            if ((_bits[bit / BitsPerWord] & (1UL << (int)(bit % BitsPerWord))) == 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Hashes <paramref name="value"/> once and splits the 64-bit result into the two 32-bit halves that
    /// drive double hashing.
    /// </summary>
    /// <remarks>
    /// The step is forced odd, which keeps the k probes distinct from each other before they are reduced
    /// to bit positions.
    /// </remarks>
    /// <param name="value">The value to hash.</param>
    /// <returns>The first probe's hash and the step added for each further probe.</returns>
    private static (uint FirstHash, uint Step) Hash(string value)
    {
        var hash = XxHash3.HashToUInt64(MemoryMarshal.AsBytes(value.AsSpan()));
        return ((uint)hash, (uint)(hash >> 32) | 1);
    }

    /// <summary>
    /// Returns the bit position for probe number <paramref name="probe"/> of a value.
    /// </summary>
    /// <param name="firstHash">The value's first probe hash.</param>
    /// <param name="step">The value's per-probe step.</param>
    /// <param name="probe">The probe number, from 0 to k - 1.</param>
    /// <returns>A bit position in <c>[0, bitCount)</c>.</returns>
    private uint BitIndex(uint firstHash, uint step, int probe)
    {
        // Double hashing: probe i is firstHash + i * step, so a single hash yields all k positions.
        var probeHash = unchecked(firstHash + ((uint)probe * step));

        // Multiply-shift maps a uniform 32-bit value onto [0, bitCount) with one multiply instead of a division.
        return (uint)(((ulong)probeHash * _bitCount) >> 32);
    }
}