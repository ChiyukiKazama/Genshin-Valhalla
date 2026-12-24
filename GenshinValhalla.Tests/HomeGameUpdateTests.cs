using GenshinValhalla.Services.GameServer;
using Xunit;

namespace GenshinValhalla.Tests;

public sealed class HomeGameUpdateTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LaunchAndPredownloadCanOverlapInEitherOrder(bool predownloadFirst)
    {
        var gates = new GameDirectoryLock();
        string path = Path.Combine(Path.GetTempPath(), "game");
        var firstAccess = predownloadFirst ? GameDirectoryAccess.ChunkCache : GameDirectoryAccess.GameFiles;
        var secondAccess = predownloadFirst ? GameDirectoryAccess.GameFiles : GameDirectoryAccess.ChunkCache;

        using var first = gates.TryAcquire(path, firstAccess);
        using var second = gates.TryAcquire(path, secondAccess);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(gates.TryAcquire(path, GameDirectoryAccess.All));
        Assert.Null(gates.TryAcquire(path, firstAccess));

        first.Dispose();
        using var replacement = gates.TryAcquire(path, firstAccess);
        Assert.NotNull(replacement);
        first.Dispose();
        Assert.Null(gates.TryAcquire(path, firstAccess));

        replacement.Dispose();
        Assert.Null(gates.TryAcquire(path, GameDirectoryAccess.All));
        second.Dispose();
        using var update = gates.TryAcquire(path, GameDirectoryAccess.All);
        Assert.NotNull(update);
    }

    [Fact]
    public void UpdateBlocksBothResourcesOnlyForTheSameInstallation()
    {
        var gates = new GameDirectoryLock();
        string path = Path.Combine(Path.GetTempPath(), "game");
        using var update = gates.TryAcquire(path, GameDirectoryAccess.All);
        Assert.NotNull(update);
        Assert.Null(gates.TryAcquire(Path.Combine(path, "."), GameDirectoryAccess.GameFiles));
        Assert.Null(gates.TryAcquire(path + Path.DirectorySeparatorChar, GameDirectoryAccess.ChunkCache));
        using var other = gates.TryAcquire(path + "-other", GameDirectoryAccess.All);
        Assert.NotNull(other);
    }
}
