using System.Diagnostics;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using BloomFilter.DataMocker;
using BloomFilter.Filters;
using BloomFilter.HandRolled;
using BloomFilter.KnownUsers;
using BloomFilter.Models;
using Bogus;
using Dapper;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace BloomFilter.Benchmarks;

/// <summary>
/// Times one pass of <see cref="KnownUsersChecker.Check"/> over 1M usernames against an on-disk SQLite database, across
/// databases of 1M, 6M and 24M users and unknown-user shares of 0%, 50%, 90% and 99%, with no filter or the hand-rolled
/// bloom filter in front of the database.
/// </summary>
/// <remarks>
/// <para>
/// The database file lives in its own temporary directory and is read through a 64 MiB SQLite page cache, with
/// memory-mapped I/O off and exclusive locking, so the 1M-user table fits in the cache and the larger ones do not. The
/// operating system's file cache normally still holds the file, so a page-cache miss costs a system call and a memory
/// copy, not a disk read. Each lookup compiles its SQL statement again through Dapper.
/// </para>
/// <para>
/// Each case process generates its users under a fixed seed, loads them through a read-write connection with a 2 GiB
/// cache, then measures on a separate read-only connection. Setup prints one line per case: the outcome counts, an input
/// fingerprint that must match between the two benchmarks of a cell, the database lookups per pass, the call-count
/// ceiling (checks per pass divided by database lookups per pass), the SQLite version and settings read back from the
/// connections, the database size and how long each setup step took. Cleanup prints SQLite's page-cache hits and misses
/// per database lookup over every pass since setup.
/// </para>
/// <para>
/// The check list is reshuffled before every iteration. One fixed order, replayed through SQLite's LRU page cache,
/// caches or thrashes by accident, and differently with and without the filter.
/// </para>
/// <para>
/// The job uses the Monitoring strategy with 1 warmup and 5 measured iterations of one pass each. A pass is 1M checks, so
/// Mean in seconds reads as microseconds per check. Allocated counts managed allocations only.
/// </para>
/// <para>
/// A crashed case leaves a <c>bloom-filter-scaling-*</c> directory in the temporary folder, to delete by hand. The class
/// is public and not sealed because BenchmarkDotNet's generated runner derives from it. Run it with
/// <c>dotnet run -c Release -- benchmark-scaling</c>.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, launchCount: 1, warmupCount: 1, iterationCount: 5)]
public class KnownUsersScalingBenchmarks
{
    private const int CheckCount = 1_000_000;
    private const double FalsePositiveRate = 0.01;

    /// <summary>
    /// Seeds the user generation, the first order of the check list and the reshuffles, so both benchmarks of a cell see
    /// the same input in the same orders.
    /// </summary>
    private const int Seed = 8_675_309;

    private const double BytesPerMebibyte = 1_048_576;
    private const string DirectoryPrefix = "bloom-filter-scaling-";
    private const string DatabaseFileName = "known-users.db";

    /// <summary>
    /// A 2 GiB page cache for the load, large enough to hold the 24M-user table, so random-order inserts never wait on the
    /// file.
    /// </summary>
    private const string LoadCacheSizePragma = "PRAGMA cache_size = -2097152";

    private const string MeasureCacheSizePragma = "PRAGMA cache_size = -65536";
    private const long ExpectedMeasureCacheSize = -65536;
    private const string MmapSizePragma = "PRAGMA mmap_size = 0";
    private const long ExpectedMmapSize = 0;
    private const string LockingModePragma = "PRAGMA locking_mode = EXCLUSIVE";
    private const string ExpectedLockingMode = "exclusive";

    private DirectoryInfo _directory;
    private SqliteConnection _database;
    private KnownUsersChecker _checker;
    private string[] _usernamesToCheck;
    private Random _reshuffle;
    private int _databaseLookupsPerPass;
    private int _passes;
    private (int Hits, int Misses) _pageCacheAtSetup;

    /// <summary>
    /// How many users the database holds.
    /// </summary>
    /// <remarks>Settable because BenchmarkDotNet assigns params after construction and rejects init-only ones.</remarks>
    [Params(1_000_000, 6_000_000, 24_000_000)]
    public int DatabaseUserCount { get; set; }

    /// <summary>
    /// The percentage of checked usernames that are not in the database.
    /// </summary>
    /// <remarks>Settable because BenchmarkDotNet assigns params after construction and rejects init-only ones.</remarks>
    [Params(0, 50, 90, 99)]
    public int UnknownPercent { get; set; }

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
    /// Reshuffles the usernames to check before each pass.
    /// </summary>
    [IterationSetup]
    public void ReshuffleUsernames()
    {
        _reshuffle.Shuffle(_usernamesToCheck);
    }

    /// <summary>
    /// Prints SQLite's page-cache counters for every pass since setup, closes the database and deletes its directory.
    /// </summary>
    [GlobalCleanup]
    public void CleanUp()
    {
        var (hits, misses) = ReadPageCacheCounters(_database);
        var hitsSinceSetup = hits - _pageCacheAtSetup.Hits;
        var missesSinceSetup = misses - _pageCacheAtSetup.Misses;
        var databaseLookups = (long)_databaseLookupsPerPass * _passes;

        Console.WriteLine($"Page cache, {DatabaseUserCount:N0} users, {UnknownPercent}% unknown | passes since setup {_passes} | database lookups {databaseLookups:N0} | hits {hitsSinceSetup:N0} | misses {missesSinceSetup:N0} | misses per lookup {(double)missesSinceSetup / databaseLookups:N3} | pages touched per lookup {(double)(hitsSinceSetup + missesSinceSetup) / databaseLookups:N3}");

        _database.Dispose();
        _directory.Delete(recursive: true);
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
    /// Opens the database file read-write, loads <paramref name="users"/> into it and <paramref name="filter"/>, and
    /// closes it.
    /// </summary>
    /// <param name="path">The database file to create.</param>
    /// <param name="filter">The filter to fill with the same users.</param>
    /// <param name="users">The users the database holds.</param>
    /// <returns>The <c>synchronous</c> setting the load committed under, as SQLite reports it.</returns>
    private static long LoadDatabase(string path, IMembershipFilter filter, IReadOnlyCollection<User> users)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();

        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        connection.Execute(LoadCacheSizePragma);
        KnownUsersChecker.CreateTable(connection);
        new KnownUsersChecker(filter, connection).AddRange(users);
        return connection.ExecuteScalar<long>("PRAGMA synchronous");
    }

    /// <summary>
    /// Opens the database file read-only with the measurement settings: a 64 MiB page cache, memory-mapped I/O off and
    /// exclusive locking.
    /// </summary>
    /// <param name="path">The loaded database file.</param>
    /// <returns>The open connection.</returns>
    private static SqliteConnection OpenForMeasurement(string path)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        connection.Open();
        connection.Execute(MeasureCacheSizePragma);
        connection.Execute(MmapSizePragma);
        connection.Execute(LockingModePragma);
        return connection;
    }

    /// <summary>
    /// Reads the SQLite version and the measurement settings back from <paramref name="connection"/>.
    /// </summary>
    /// <remarks>SQLite ignores a pragma it does not recognize, so only the read-back proves a setting took.</remarks>
    /// <param name="connection">The measurement connection.</param>
    /// <returns>A one-line description of the version, the settings and the database size.</returns>
    /// <exception cref="InvalidOperationException">A measurement setting does not have the value it was set to.</exception>
    private static string DescribeMeasurementSettings(SqliteConnection connection)
    {
        var version = connection.ExecuteScalar<string>("SELECT sqlite_version()");
        var cacheSize = connection.ExecuteScalar<long>("PRAGMA cache_size");
        var mmapSize = connection.ExecuteScalar<long>("PRAGMA mmap_size");
        var lockingMode = connection.ExecuteScalar<string>("PRAGMA locking_mode");
        var pageCount = connection.ExecuteScalar<long>("PRAGMA page_count");
        var pageSize = connection.ExecuteScalar<long>("PRAGMA page_size");

        if (cacheSize != ExpectedMeasureCacheSize
            || mmapSize != ExpectedMmapSize
            || !string.Equals(lockingMode, ExpectedLockingMode, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The measurement connection reports cache_size {cacheSize}, mmap_size {mmapSize}, locking_mode {lockingMode}; expected {ExpectedMeasureCacheSize}, {ExpectedMmapSize}, {ExpectedLockingMode}.");
        }

        return $"SQLite {version}, cache_size {cacheSize}, mmap_size {mmapSize}, locking_mode {lockingMode} | database {pageCount * pageSize / BytesPerMebibyte:N1} MiB, {pageCount:N0} pages of {pageSize:N0} bytes";
    }

    /// <summary>
    /// Reads SQLite's cumulative page-cache hit and miss counters for <paramref name="connection"/>.
    /// </summary>
    /// <param name="connection">An open connection.</param>
    /// <returns>The hit and miss counts since the connection opened.</returns>
    private static (int Hits, int Misses) ReadPageCacheCounters(SqliteConnection connection)
    {
        return (
            ReadDatabaseStatus(connection, raw.SQLITE_DBSTATUS_CACHE_HIT),
            ReadDatabaseStatus(connection, raw.SQLITE_DBSTATUS_CACHE_MISS));
    }

    /// <summary>
    /// Reads one <c>sqlite3_db_status</c> counter without resetting it.
    /// </summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="operation">The <c>SQLITE_DBSTATUS_*</c> counter to read.</param>
    /// <returns>The counter's current value.</returns>
    /// <exception cref="InvalidOperationException">SQLite did not return <c>SQLITE_OK</c>.</exception>
    private static int ReadDatabaseStatus(SqliteConnection connection, int operation)
    {
        var result = raw.sqlite3_db_status(connection.Handle, operation, out var current, out _, 0);
        if (result != raw.SQLITE_OK)
        {
            throw new InvalidOperationException($"sqlite3_db_status for counter {operation} returned {result}.");
        }

        return current;
    }

    /// <summary>
    /// Generates the users, loads the database file and <paramref name="filter"/>, opens the file for measurement,
    /// builds the usernames to check, and prints what one pass over them finds.
    /// </summary>
    /// <param name="caseName">The benchmark being set up, used in the printed report.</param>
    /// <param name="filter">The filter to put in front of the database.</param>
    /// <exception cref="InvalidOperationException">
    /// A measurement setting did not take, or the number of known usernames is not the expected count.
    /// </exception>
    private void SetUp(string caseName, IMembershipFilter filter)
    {
        var unknownCount = CheckCount / 100 * UnknownPercent;
        var knownCount = CheckCount - unknownCount;

        var start = Stopwatch.GetTimestamp();

        // UserMocker's Faker copies Bogus' global seed when UserMocker is first used, so the seed must be set before that.
        Randomizer.Seed = new Random(Seed);
        var users = UserMocker.CreateMany(DatabaseUserCount + unknownCount).ToArray();
        var generateElapsed = Stopwatch.GetElapsedTime(start);

        _directory = Directory.CreateTempSubdirectory(DirectoryPrefix);
        var path = Path.Combine(_directory.FullName, DatabaseFileName);

        start = Stopwatch.GetTimestamp();
        var loadSynchronous = LoadDatabase(path, filter, new ArraySegment<User>(users, 0, DatabaseUserCount));
        var loadElapsed = Stopwatch.GetElapsedTime(start);

        _database = OpenForMeasurement(path);
        var settings = DescribeMeasurementSettings(_database);
        _checker = new KnownUsersChecker(filter, _database);

        _usernamesToCheck = UsernameChecks.CreateUsernamesToCheck(
            users.AsSpan(0, knownCount),
            users.AsSpan(DatabaseUserCount, unknownCount),
            Seed);
        _reshuffle = new Random(Seed);

        start = Stopwatch.GetTimestamp();
        var (known, rejectedByFilter, falsePositives, fingerprint) = UsernameChecks.Tally(_checker, _usernamesToCheck);
        var reportElapsed = Stopwatch.GetElapsedTime(start);

        if (known != knownCount)
        {
            throw new InvalidOperationException($"{caseName}: {known:N0} usernames came back as known, expected exactly {knownCount:N0}.");
        }

        _databaseLookupsPerPass = known + falsePositives;
        _pageCacheAtSetup = ReadPageCacheCounters(_database);

        var falsePositiveSummary = unknownCount == 0
            ? "n/a (no unknown users)"
            : $"{falsePositives:N0} / {unknownCount:N0} = {(double)falsePositives / unknownCount:P3}";

        Console.WriteLine($"{caseName}, {DatabaseUserCount:N0} users, {UnknownPercent}% unknown | known {known:N0} / {knownCount:N0} | rejected by filter {rejectedByFilter:N0} | false positives {falsePositiveSummary} | database lookups per pass {_databaseLookupsPerPass:N0} | call-count ceiling {(double)CheckCount / _databaseLookupsPerPass:N2}x | input fingerprint 0x{fingerprint:X16} | {settings} | load synchronous {loadSynchronous} | setup: generate {generateElapsed.TotalSeconds:N1} s, load {loadElapsed.TotalSeconds:N1} s, report pass {reportElapsed.TotalSeconds:N1} s");
    }

    /// <summary>
    /// Checks every username against the database through the case's filter, and counts the pass.
    /// </summary>
    /// <returns>How many usernames came back as known, returned so the JIT can't drop the loop.</returns>
    private int CheckAllUsernames()
    {
        _passes++;
        return UsernameChecks.CountKnown(_checker, _usernamesToCheck);
    }
}