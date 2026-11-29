using System.Data;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using BloomFilter.DataMocker;
using BloomFilter.Filters;
using BloomFilter.HandRolled;
using BloomFilter.KnownUsers;
using BloomFilter.Models;
using BloomFilter.ThirdParty;
using Bogus;

namespace BloomFilter.Benchmarks;

/// <summary>
/// Times one pass of <see cref="KnownUsersChecker.Check"/> over 8M usernames, 1.6M known and 6.4M unknown, against an
/// in-memory SQLite database of 6M users, with no filter, the hand-rolled bloom filter, or BloomFilter.NetCore in front
/// of the database.
/// </summary>
/// <remarks>
/// <para>
/// The three benchmarks run the same loop. Each one's targeted global setup decides which filter sits in front of the
/// database. BenchmarkDotNet runs every benchmark in its own process, so setup runs once per case and never inside a
/// measurement.
/// </para>
/// <para>
/// Every case checks the same usernames in the same order: the users come from <see cref="UserMocker"/> under a fixed
/// seed, and setup prints a fingerprint of the input next to the outcome counts. Both bloom filters are sized for 6M
/// users at a 1% false-positive rate.
/// </para>
/// <para>
/// With no filter every check is a database query, so a pass takes tens of seconds, and BenchmarkDotNet's default job
/// would run at least 6 warmup and 15 measured iterations of it. The job uses the Monitoring strategy instead, with 1
/// warmup and 5 measured iterations of one pass each. Monitoring skips the overhead evaluation, which only matters for
/// operations measured in nanoseconds.
/// </para>
/// <para>
/// Allocated counts managed allocations only, including Dapper's and Microsoft.Data.Sqlite's for every query. SQLite
/// keeps the database in native memory, which does not show there.
/// </para>
/// <para>
/// The class is public and not sealed because BenchmarkDotNet's generated runner derives from it. Run it with
/// <c>dotnet run -c Release -- benchmark</c>.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, launchCount: 1, warmupCount: 1, iterationCount: 5)]
public class KnownUsersCheckBenchmarks
{
    private const int DatabaseUserCount = 6_000_000;
    private const int KnownCheckCount = 1_600_000;
    private const int UnknownCheckCount = 6_400_000;
    private const double FalsePositiveRate = 0.01;

    /// <summary>
    /// Seeds both the user generation and the shuffle, so every case process builds the same input.
    /// </summary>
    private const int Seed = 8_675_309;

    private IDbConnection _database;
    private KnownUsersChecker _checker;
    private IMembershipFilter _filter;
    private string[] _usernamesToCheck;

    /// <summary>
    /// Builds the database and the usernames to check for <see cref="NoFilter"/>.
    /// </summary>
    [GlobalSetup(Target = nameof(NoFilter))]
    public void SetUpNoFilter()
    {
        SetUp(nameof(NoFilter), new PassThroughFilter());
    }

    /// <summary>
    /// Builds the database, the hand-rolled filter and the usernames to check for <see cref="HandRolledFilter"/>.
    /// </summary>
    [GlobalSetup(Target = nameof(HandRolledFilter))]
    public void SetUpHandRolledFilter()
    {
        SetUp(nameof(HandRolledFilter), new HandRolledBloomFilter(DatabaseUserCount, FalsePositiveRate));
    }

    /// <summary>
    /// Builds the database, the BloomFilter.NetCore filter and the usernames to check for <see cref="ThirdPartyFilter"/>.
    /// </summary>
    [GlobalSetup(Target = nameof(ThirdPartyFilter))]
    public void SetUpThirdPartyFilter()
    {
        SetUp(nameof(ThirdPartyFilter), new ThirdPartyBloomFilter(DatabaseUserCount, FalsePositiveRate));
    }

    /// <summary>
    /// Releases the database, and the filter when it holds resources (only the BloomFilter.NetCore adapter does).
    /// </summary>
    [GlobalCleanup]
    public void CleanUp()
    {
        _database.Dispose();
        if (_filter is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    /// <summary>
    /// Checks every username with no filter, so each check queries the database.
    /// </summary>
    /// <returns>How many usernames came back as known.</returns>
    [Benchmark(Baseline = true)]
    public int NoFilter()
    {
        return CheckAllUsernames();
    }

    /// <summary>
    /// Checks every username with the hand-rolled bloom filter in front of the database.
    /// </summary>
    /// <returns>How many usernames came back as known.</returns>
    [Benchmark]
    public int HandRolledFilter()
    {
        return CheckAllUsernames();
    }

    /// <summary>
    /// Checks every username with the BloomFilter.NetCore filter in front of the database.
    /// </summary>
    /// <returns>How many usernames came back as known.</returns>
    [Benchmark]
    public int ThirdPartyFilter()
    {
        return CheckAllUsernames();
    }

    /// <summary>
    /// Generates the users, fills the database and <paramref name="filter"/> with 6M of them, builds the shuffled
    /// usernames to check, and prints what one pass over them finds.
    /// </summary>
    /// <param name="caseName">The benchmark being set up, used in the printed report.</param>
    /// <param name="filter">The filter to put in front of the database.</param>
    private void SetUp(string caseName, IMembershipFilter filter)
    {
        // UserMocker's Faker copies Bogus' global seed when UserMocker is first used, so the seed must be set before that.
        Randomizer.Seed = new Random(Seed);
        var users = UserMocker.CreateMany(DatabaseUserCount + UnknownCheckCount).ToArray();
        var databaseUsers = users.AsSpan(0, DatabaseUserCount);

        _filter = filter;
        _database = KnownUsersChecker.OpenInMemoryDatabase();
        _checker = new KnownUsersChecker(filter, _database);
        _checker.AddRange(new ArraySegment<User>(users, 0, DatabaseUserCount));

        _usernamesToCheck = UsernameChecks.CreateUsernamesToCheck(
            databaseUsers[..KnownCheckCount],
            users.AsSpan(DatabaseUserCount),
            Seed);
        ReportOutcomes(caseName);
    }

    /// <summary>
    /// Checks every username once, outside any measurement, and prints how many were known, rejected by the filter and
    /// false positives, plus a fingerprint of the input that must match across the three cases.
    /// </summary>
    /// <param name="caseName">The benchmark being set up.</param>
    /// <exception cref="InvalidOperationException">The number of known usernames is not exactly 1.6M.</exception>
    private void ReportOutcomes(string caseName)
    {
        var (known, rejectedByFilter, falsePositives, fingerprint) = UsernameChecks.Tally(_checker, _usernamesToCheck);
        if (known != KnownCheckCount)
        {
            throw new InvalidOperationException($"{caseName}: {known:N0} usernames came back as known, expected exactly {KnownCheckCount:N0}.");
        }

        Console.WriteLine($"{caseName}: known {known:N0} / {KnownCheckCount:N0} | rejected by filter {rejectedByFilter:N0} | false positives {falsePositives:N0} / {UnknownCheckCount:N0} = {(double)falsePositives / UnknownCheckCount:P3} | input fingerprint 0x{fingerprint:X16}");
    }

    /// <summary>
    /// Checks every username against the database through the case's filter.
    /// </summary>
    /// <returns>How many usernames came back as known, returned so the JIT can't drop the loop.</returns>
    private int CheckAllUsernames()
    {
        return UsernameChecks.CountKnown(_checker, _usernamesToCheck);
    }
}