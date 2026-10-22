using BloomFilter.Filters;
using BloomFilter.Models;

namespace BloomFilter.KnownUsers;

/// <summary>
/// An in-memory known-users database with a bloom filter in front of it, so most checks for unknown
/// usernames never reach the database.
/// </summary>
/// <param name="filter">The filter asked before the database. Either bloom filter implementation works.</param>
public sealed class KnownUsersChecker(IMembershipFilter filter)
{
    private readonly HashSet<string> _knownUsernames = new(StringComparer.Ordinal);

    /// <summary>
    /// Adds <paramref name="user"/> to the database and to the filter.
    /// </summary>
    /// <param name="user">The user to register as known.</param>
    /// <exception cref="ArgumentNullException">The user's username is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The user's username is empty or white space.</exception>
    public void Add(User user)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(user.Username);

        _knownUsernames.Add(user.Username);
        filter.Add(user.Username);
    }

    /// <summary>
    /// Checks whether <paramref name="username"/> belongs to a known user, asking the filter first.
    /// </summary>
    /// <param name="username">The username to check.</param>
    /// <returns>
    /// <see cref="UserCheckOutcome.RejectedByFilter"/> when the filter rules the username out, without
    /// querying the database; otherwise <see cref="UserCheckOutcome.Known"/> or
    /// <see cref="UserCheckOutcome.FalsePositive"/>, depending on what the database says.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="username"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="username"/> is empty or white space.</exception>
    public UserCheckOutcome Check(string username)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);

        return filter.MightContain(username)
            ? LookUpInDatabase(username)
            : UserCheckOutcome.RejectedByFilter;
    }

    /// <summary>
    /// Settles a username the filter let through by asking the database.
    /// </summary>
    /// <param name="username">The username the filter reported as possibly known.</param>
    /// <returns>
    /// <see cref="UserCheckOutcome.Known"/> when the database has the username; otherwise
    /// <see cref="UserCheckOutcome.FalsePositive"/>.
    /// </returns>
    private UserCheckOutcome LookUpInDatabase(string username)
    {
        return _knownUsernames.Contains(username) ? UserCheckOutcome.Known : UserCheckOutcome.FalsePositive;
    }
}