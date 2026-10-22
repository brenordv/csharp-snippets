using BloomFilter.Models;
using Bogus;
using Bogus.Bson;

namespace BloomFilter.DataMocker;

public static class UserMocker
{
    private static readonly Faker Faker = new ("en");
    private static readonly string[] FirstNames = LoadNames("first_name");
    private static readonly string[] LastNames = LoadNames("last_name");
    private static readonly string[] Adjectives = LoadAdjectives();

    /// <summary>
    /// Number of distinct first/last name pairs Bogus can produce for the "en" locale.
    /// </summary>
    private static int MaxUsers => FirstNames.Length * LastNames.Length * Adjectives.Length;

    /// <summary>
    /// Creates <paramref name="count"/> users with unique name pairs, in random order.
    /// </summary>
    /// <remarks>
    /// Runs a partial Fisher-Yates shuffle over the indexes of every first/last name pair, so each
    /// user costs one random draw however close <paramref name="count"/> is to <see cref="MaxUsers"/>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is greater than <see cref="MaxUsers"/>.</exception>
    public static IEnumerable<User> CreateMany(int count = 1_000_000)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxUsers);

        var pairs = Enumerable.Range(0, MaxUsers).ToArray();
        for (var i = 0; i < count; i++)
        {
            var pick = Faker.Random.Int(i, pairs.Length - 1);
            (pairs[i], pairs[pick]) = (pairs[pick], pairs[i]);

            var pair = pairs[i];
            var firstName = FirstNames[pair / LastNames.Length % FirstNames.Length];
            var lastName = LastNames[pair % LastNames.Length];
            var adjective = Adjectives[pair / (LastNames.Length * FirstNames.Length)];
            yield return User.CreateDefault(firstName, lastName, adjective);
        }
    }

    private static string[] LoadAdjectives()
    {
        return LoadMockDataDatabase("company", "adjective");
    }

    private static string[] LoadNames(string path)
    {
        return LoadMockDataDatabase("name", path);
    }
    
    private static string[] LoadMockDataDatabase(string category, string path)
    {
        return
        [
            .. ((BArray)Database.Get(category, path, "en"))
            .Cast<BValue>()
            .Select(name => name.StringValue)
        ];
    }
}