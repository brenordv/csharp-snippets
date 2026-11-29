using System.Diagnostics;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using BloomFilter.KnownUsers;
using BloomFilter.Models;

namespace BloomFilter.Benchmarks;

/// <summary>
/// Builds the list of usernames a benchmark checks, and runs one pass of <see cref="KnownUsersChecker.Check"/> over it.
/// </summary>
internal static class UsernameChecks
{
    /// <summary>
    /// Builds the usernames to check from <paramref name="knownUsers"/> and <paramref name="unknownUsers"/>, shuffled
    /// together.
    /// </summary>
    /// <param name="knownUsers">Users that are in the database.</param>
    /// <param name="unknownUsers">Users that are not in the database.</param>
    /// <param name="seed">Seeds the shuffle, so the same inputs always give the same order.</param>
    /// <returns>Every user's username, in a random order fixed by <paramref name="seed"/>.</returns>
    public static string[] CreateUsernamesToCheck(ReadOnlySpan<User> knownUsers, ReadOnlySpan<User> unknownUsers, int seed)
    {
        var usernames = new string[knownUsers.Length + unknownUsers.Length];
        for (var i = 0; i < knownUsers.Length; i++)
        {
            usernames[i] = knownUsers[i].Username;
        }

        for (var i = 0; i < unknownUsers.Length; i++)
        {
            usernames[knownUsers.Length + i] = unknownUsers[i].Username;
        }

        // Interleaves known and unknown usernames, so no case sees millions of the same outcome in a row.
        new Random(seed).Shuffle(usernames);
        return usernames;
    }

    /// <summary>
    /// Checks every username once and counts each outcome, while hashing the usernames in order into a fingerprint.
    /// </summary>
    /// <param name="checker">The checker to ask.</param>
    /// <param name="usernames">The usernames to check, in order.</param>
    /// <returns>
    /// How many usernames came back known, rejected by the filter and as false positives, plus an XXH3 fingerprint of
    /// the usernames in the order checked.
    /// </returns>
    public static (int Known, int RejectedByFilter, int FalsePositives, ulong Fingerprint) Tally(
        KnownUsersChecker checker,
        ReadOnlySpan<string> usernames)
    {
        var known = 0;
        var rejectedByFilter = 0;
        var falsePositives = 0;
        var fingerprint = new XxHash3();

        foreach (var username in usernames)
        {
            fingerprint.Append(MemoryMarshal.AsBytes(username.AsSpan()));
            switch (checker.Check(username))
            {
                case UserCheckOutcome.Known:
                    known++;
                    break;
                case UserCheckOutcome.RejectedByFilter:
                    rejectedByFilter++;
                    break;
                case UserCheckOutcome.FalsePositive:
                    falsePositives++;
                    break;
                case var outcome:
                    throw new UnreachableException($"Unexpected check outcome: {outcome}.");
            }
        }

        return (known, rejectedByFilter, falsePositives, fingerprint.GetCurrentHashAsUInt64());
    }

    /// <summary>
    /// Checks every username once.
    /// </summary>
    /// <param name="checker">The checker to ask.</param>
    /// <param name="usernames">The usernames to check.</param>
    /// <returns>How many usernames came back as known, returned so the JIT can't drop the loop.</returns>
    public static int CountKnown(KnownUsersChecker checker, ReadOnlySpan<string> usernames)
    {
        var known = 0;
        foreach (var username in usernames)
        {
            if (checker.Check(username) is UserCheckOutcome.Known)
            {
                known++;
            }
        }

        return known;
    }
}