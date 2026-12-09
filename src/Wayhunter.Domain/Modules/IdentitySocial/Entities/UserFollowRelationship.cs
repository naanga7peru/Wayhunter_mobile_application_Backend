namespace Wayhunter.Domain.Modules.IdentitySocial.Entities;

/// <summary>A directional follow that requires the recipient's approval.</summary>
public sealed class UserFollowRelationship
{
    public string FollowerUserId { get; private set; } = null!;
    public string FollowedUserId { get; private set; } = null!;
    public DateTimeOffset RequestedAtUtc { get; private set; }
    public DateTimeOffset? AcceptedAtUtc { get; private set; }

    private UserFollowRelationship() { }

    public UserFollowRelationship(string followerUserId, string followedUserId,
        DateTimeOffset requestedAt)
    {
        if (!Guid.TryParseExact(followerUserId, "D", out var follower) ||
            follower == Guid.Empty ||
            !Guid.TryParseExact(followedUserId, "D", out var followed) ||
            followed == Guid.Empty || follower == followed)
            throw new ArgumentException("A follow requires two distinct accounts.");
        if (requestedAt == default)
            throw new ArgumentException("A request timestamp is required.", nameof(requestedAt));

        FollowerUserId = follower.ToString("D");
        FollowedUserId = followed.ToString("D");
        RequestedAtUtc = requestedAt.ToUniversalTime();
    }

    public void Accept(DateTimeOffset acceptedAt)
    {
        if (acceptedAt < RequestedAtUtc)
            throw new ArgumentOutOfRangeException(nameof(acceptedAt));
        AcceptedAtUtc ??= acceptedAt.ToUniversalTime();
    }
}
