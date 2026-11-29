namespace BloomFilter.Filters;

/// <summary>
/// A probabilistic set: it can tell that a value was definitely never added, or that it might have been.
/// </summary>
/// <remarks>
/// <see cref="MightContain"/> never returns <see langword="false"/> for a value that was added, but it can
/// return <see langword="true"/> for a value that never was (a false positive).
/// </remarks>
public interface IMembershipFilter
{
    /// <summary>
    /// Adds <paramref name="value"/> to the filter.
    /// </summary>
    /// <param name="value">The value to add.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    void Add(string value);

    /// <summary>
    /// Checks whether <paramref name="value"/> might have been added to the filter.
    /// </summary>
    /// <param name="value">The value to look up.</param>
    /// <returns>
    /// <see langword="false"/> when <paramref name="value"/> was definitely never added; <see langword="true"/>
    /// when it was added or is a false positive.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    bool MightContain(string value);
}