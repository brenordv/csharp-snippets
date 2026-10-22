namespace BloomFilter.KnownUsers;

/// <summary>
/// What <see cref="KnownUsersChecker.Check"/> found for a username.
/// </summary>
public enum UserCheckOutcome
{
    /// <summary>
    /// The filter ruled the username out, so the database was never queried.
    /// </summary>
    RejectedByFilter = 1,

    /// <summary>
    /// The filter let the username through and the database confirmed it.
    /// </summary>
    Known = 2,

    /// <summary>
    /// The filter let the username through, but the database has no such user.
    /// </summary>
    FalsePositive = 3,
}