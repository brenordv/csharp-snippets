using System.Diagnostics;
using BloomFilter.DataMocker;

Console.WriteLine("Hello, World!");

var sw = Stopwatch.StartNew();
var users = UserMocker.CreateMany(20_000_000).ToList();
sw.Stop();
var usernames = users.Select(u => u.Username).ToList();
var uniqueUsernames = usernames.Distinct().ToList();

Console.WriteLine($"Created {users.Count} users with {uniqueUsernames.Count} unique usernames. | {sw.Elapsed}");