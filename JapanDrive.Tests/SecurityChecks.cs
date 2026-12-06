using JapanDrive.Multiplayer;

namespace JapanDrive.Tests;

public class SecurityChecks
{
    [Theory]
    [InlineData("http://localhost:5080", true)]
    [InlineData("http://[::1]:5080", true)]
    [InlineData("https://relay.example", true)]
    [InlineData("http://relay.example", false)]
    public void RelayRequiresHttpsOutsideLoopback(string url, bool allowed) =>
        Assert.Equal(allowed, RoomConnection.AllowedTransport(new Uri(url)));

    [Fact]
    public void SnapshotValidatesEachSeatAndPose()
    {
        var waiting = new RoomPlayer(1, null);
        Assert.True(RoomProtocol.ValidSnapshot(new([waiting])));
        Assert.False(RoomProtocol.ValidSnapshot(new([null!])));
        Assert.False(RoomProtocol.ValidSnapshot(new([waiting, waiting])));
        Assert.False(RoomProtocol.ValidSnapshot(new([waiting with { Seat = 5 }])));
        Assert.False(RoomProtocol.ValidSnapshot(new([new(1, new(false, "Unknown", 0, 0, 0, 0, 0, 0, 0))])));
    }

    [Fact]
    public void UpdateDigestRejectsChangesOfTheSameSize()
    {
        const string expected = "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        using var original = new MemoryStream("abc"u8.ToArray());
        using var changed = new MemoryStream("abd"u8.ToArray());
        Assert.True(Updater.MatchesDigest(original, expected));
        Assert.False(Updater.MatchesDigest(changed, expected));
    }
}
