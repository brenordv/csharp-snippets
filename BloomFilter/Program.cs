using System.Diagnostics;
using BenchmarkDotNet.Running;
using BloomFilter.Benchmarks;
using BloomFilter.DataMocker;
using BloomFilter.Filters;
using BloomFilter.HandRolled;
using BloomFilter.KnownUsers;
using BloomFilter.Models;
using BloomFilter.ThirdParty;

if (args is ["benchmark"])
{
    BenchmarkRunner.Run<KnownUsersCheckBenchmarks>();
    return;
}

if (args is ["benchmark-scaling"])
{
    BenchmarkRunner.Run<KnownUsersScalingBenchmarks>();
    return;
}

const int mockedUserCount = 20_000_000;
const int knownUserCount = 15_000_000;
const double falsePositiveRate = 0.01;
const int rounds = 2;

ArgumentOutOfRangeException.ThrowIfGreaterThan(knownUserCount, mockedUserCount);

var mockedUsers = UserMocker.CreateMany(mockedUserCount).ToArray();
var knownUsers = new ArraySegment<User>(mockedUsers, 0, knownUserCount);

Console.WriteLine($"Mocked users (X): {mockedUserCount:N0} | known users (N): {knownUserCount:N0} | target false-positive rate: {falsePositiveRate:P3}");
Console.WriteLine("Rough single-process timings, not a benchmark. Round 1 includes JIT warm-up; compare the later rounds.");

for (var round = 1; round <= rounds; round++)
{
    RunScenario($"Hand-rolled, round {round}", new HandRolledBloomFilter(knownUserCount, falsePositiveRate), knownUsers, mockedUsers);

    using var thirdPartyFilter = new ThirdPartyBloomFilter(knownUserCount, falsePositiveRate);
    RunScenario($"BloomFilter.NetCore, round {round}", thirdPartyFilter, knownUsers, mockedUsers);
}

static void RunScenario(string name, IMembershipFilter filter, IReadOnlyCollection<User> knownUsers, ReadOnlySpan<User> mockedUsers)
{
    // Collect the previous scenario's filter now, so this scenario's timings don't pay for it. The previous database
    // lived in native memory and was freed when its connection was disposed.
    GC.Collect();

    using var database = KnownUsersChecker.OpenInMemoryDatabase();
    var checker = new KnownUsersChecker(filter, database);
    var addElapsed = AddKnownUsers(checker, knownUsers);
    var (checkElapsed, known, rejectedByFilter, falsePositives) = CheckAllUsers(checker, mockedUsers);
    var (lookupElapsed, lookupAllocatedBytes) = LookUpAllUsers(filter, mockedUsers);

    if (known != knownUsers.Count)
    {
        throw new InvalidOperationException($"{name}: {known:N0} users came back as known, expected exactly {knownUsers.Count:N0}.");
    }

    var unknownUserCount = mockedUsers.Length - knownUsers.Count;
    var falsePositiveSummary = unknownUserCount == 0
        ? "n/a (no unknown users)"
        : $"{falsePositives:N0} / {unknownUserCount:N0} = {(double)falsePositives / unknownUserCount:P3}";

    Console.WriteLine();
    Console.WriteLine(name);
    Console.WriteLine($"  add, filter + database:   {knownUsers.Count:N0} users in {addElapsed.TotalMilliseconds:N1} ms");
    Console.WriteLine($"  check, filter + database: {mockedUsers.Length:N0} users in {checkElapsed.TotalMilliseconds:N1} ms");
    Console.WriteLine($"  lookup, filter only:      {mockedUsers.Length:N0} lookups in {lookupElapsed.TotalMilliseconds:N1} ms, {lookupElapsed.TotalNanoseconds / mockedUsers.Length:N1} ns each, {lookupAllocatedBytes:N0} bytes allocated");
    Console.WriteLine($"  known:                    {known:N0} / {knownUsers.Count:N0}");
    Console.WriteLine($"  rejected by filter:       {rejectedByFilter:N0} (database lookups avoided)");
    Console.WriteLine($"  false positives:          {falsePositiveSummary} (target {falsePositiveRate:P3})");
}

static TimeSpan AddKnownUsers(KnownUsersChecker checker, IReadOnlyCollection<User> knownUsers)
{
    var start = Stopwatch.GetTimestamp();
    checker.AddRange(knownUsers);
    return Stopwatch.GetElapsedTime(start);
}

static (TimeSpan Elapsed, int Known, int RejectedByFilter, int FalsePositives) CheckAllUsers(KnownUsersChecker checker, ReadOnlySpan<User> users)
{
    var known = 0;
    var rejectedByFilter = 0;
    var falsePositives = 0;

    var start = Stopwatch.GetTimestamp();
    foreach (var user in users)
    {
        switch (checker.Check(user.Username))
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

    return (Stopwatch.GetElapsedTime(start), known, rejectedByFilter, falsePositives);
}

static (TimeSpan Elapsed, long AllocatedBytes) LookUpAllUsers(IMembershipFilter filter, ReadOnlySpan<User> users)
{
    // Only the lookup loop runs between the two allocation reads, so the byte count belongs to the filter.
    var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
    var start = Stopwatch.GetTimestamp();
    foreach (var user in users)
    {
        _ = filter.MightContain(user.Username);
    }

    var elapsed = Stopwatch.GetElapsedTime(start);
    return (elapsed, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
}