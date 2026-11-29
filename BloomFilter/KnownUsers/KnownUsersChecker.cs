using System.Data;
using BloomFilter.Filters;
using BloomFilter.Models;
using Dapper;
using Microsoft.Data.Sqlite;

namespace BloomFilter.KnownUsers;

/// <summary>
/// A known-users database with a bloom filter in front of it, so most checks for unknown usernames never reach the
/// database.
/// </summary>
/// <remarks>
/// <para>
/// The database is the <c>known_user</c> table on the connection passed in. The checker does not own that connection:
/// it must be open and stay open for the checker's lifetime, and the caller disposes it.
/// </para>
/// <para>
/// The filter must hold every username in that table, or known users come back as
/// <see cref="UserCheckOutcome.RejectedByFilter"/>. <see cref="AddRange"/> keeps the two in step.
/// </para>
/// <para>
/// Each lookup runs on a new Dapper command, and Microsoft.Data.Sqlite keeps compiled statements per command, so SQLite
/// compiles the lookup statement every time. A lookup costs that compile, the Dapper and ADO.NET overhead, and one
/// primary-key B-tree search.
/// </para>
/// </remarks>
/// <param name="filter">The filter asked before the database. Either bloom filter implementation works.</param>
/// <param name="database">An open connection whose database holds the <c>known_user</c> table.</param>
public sealed class KnownUsersChecker(IMembershipFilter filter, IDbConnection database)
{
    private const string InMemoryConnectionString = "Data Source=:memory:";

    /// <summary>
    /// One table keyed on the username. WITHOUT ROWID makes the table a single B-tree on that key, so each username is
    /// stored once, and the default BINARY collation makes every lookup an exact, case-sensitive match.
    /// </summary>
    private const string CreateKnownUserTableSql =
        "CREATE TABLE known_user (username TEXT NOT NULL PRIMARY KEY) WITHOUT ROWID";

    private const string InsertKnownUserSql = "INSERT INTO known_user (username) VALUES (@Username)";

    private const string KnownUserExistsSql = "SELECT EXISTS (SELECT 1 FROM known_user WHERE username = @username)";

    /// <summary>
    /// Creates the empty <c>known_user</c> table in <paramref name="database"/>.
    /// </summary>
    /// <param name="database">An open connection to a database that has no <c>known_user</c> table yet.</param>
    /// <exception cref="ArgumentNullException"><paramref name="database"/> is <see langword="null"/>.</exception>
    /// <exception cref="SqliteException">The table already exists, or the connection is read-only.</exception>
    public static void CreateTable(IDbConnection database)
    {
        ArgumentNullException.ThrowIfNull(database);
        database.Execute(CreateKnownUserTableSql);
    }

    /// <summary>
    /// Opens a private in-memory SQLite database with an empty <c>known_user</c> table.
    /// </summary>
    /// <remarks>
    /// Microsoft.Data.Sqlite never pools a <c>:memory:</c> connection, so disposing it closes the connection, and SQLite
    /// deletes an in-memory database when its connection closes.
    /// </remarks>
    /// <returns>The open connection. The database exists until the connection is disposed.</returns>
    public static IDbConnection OpenInMemoryDatabase()
    {
        var connection = new SqliteConnection(InMemoryConnectionString);
        connection.Open();
        CreateTable(connection);
        return connection;
    }

    /// <summary>
    /// Adds <paramref name="users"/> to the database in one transaction, and then to the filter.
    /// </summary>
    /// <remarks>
    /// Every username is validated before anything is written. When an insert fails, the transaction rolls back and the
    /// filter is left untouched, so none of <paramref name="users"/> is added.
    /// </remarks>
    /// <param name="users">The users to register as known.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="users"/> is <see langword="null"/>, or a user's username is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">A user's username is empty or white space.</exception>
    /// <exception cref="SqliteException">
    /// A username is already in the database or appears more than once in <paramref name="users"/>, or the connection
    /// is read-only.
    /// </exception>
    public void AddRange(IReadOnlyCollection<User> users)
    {
        ArgumentNullException.ThrowIfNull(users);
        foreach (var user in users)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(user.Username);
        }

        using var transaction = database.BeginTransaction();
        database.Execute(InsertKnownUserSql, users, transaction);
        transaction.Commit();

        foreach (var user in users)
        {
            filter.Add(user.Username);
        }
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
        return database.ExecuteScalar<bool>(KnownUserExistsSql, new { username })
            ? UserCheckOutcome.Known
            : UserCheckOutcome.FalsePositive;
    }
}