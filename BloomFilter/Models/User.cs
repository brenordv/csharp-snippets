namespace BloomFilter.Models;

public readonly struct User: IEquatable<User>
{
    public string FirstName { get; init; }
    public string LastName { get; init; }
    public string Email { get; init; }
    public string Username { get; init; }

    public static User CreateDefault(string firstName, string lastName, string usernameAdjective, string domain = "raccoon.ninja")
    {
        return new User
        {
            FirstName = firstName,
            LastName = lastName,
            Email = $"{firstName}.{lastName}@{domain}",
            Username = $"{firstName}.{lastName}.{usernameAdjective}"
        };
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Username);
    }

    public override bool Equals(object obj)
    {
        return obj is User user && Equals(user);
    }

    public bool Equals(User p)
    {
        return Username.Equals(p.Username);
    }

    public static bool operator ==(User left, User right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(User left, User right)
    {
        return !(left == right);
    }
}