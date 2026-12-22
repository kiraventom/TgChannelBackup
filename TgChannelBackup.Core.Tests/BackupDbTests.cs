using TgChannelBackup.Core;
using Xunit;

namespace TgChannelBackup.Core.Tests;

public class BackupDbTests : IDisposable
{
    private readonly string _dbPath;
    private BackupDb _db;

    public BackupDbTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"tgbackup_test_{Guid.NewGuid():N}.db");
        _db = new BackupDb(_dbPath);
    }

    public void Dispose()
    {
        _db?.Dispose();
        _db = null;
        TryDelete(_dbPath);
        TryDelete(_dbPath + "-log");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // best-effort cleanup of temp files
        }
    }

    [Fact]
    public void LastPostId_Is_Null_For_Unknown_Channel()
    {
        Assert.Null(_db.GetLastPostId(111));
    }

    [Fact]
    public void SetLastPostId_Stores_And_Updates_Value()
    {
        _db.SetLastPostId(111, 10, 222);
        Assert.Equal(10, _db.GetLastPostId(111));

        _db.SetLastPostId(111, 15, 222);
        Assert.Equal(15, _db.GetLastPostId(111));

        // another channel is stored separately
        _db.SetLastPostId(333, 42, null);
        Assert.Equal(42, _db.GetLastPostId(333));
        Assert.Equal(15, _db.GetLastPostId(111));
    }

    [Fact]
    public void LastCommentId_Is_Null_For_Unknown_Group()
    {
        Assert.Null(_db.GetLastCommentId(999));
    }

    [Fact]
    public void SetLastCommentId_Stores_And_Updates_Value()
    {
        _db.SetLastCommentId(222, 5);
        Assert.Equal(5, _db.GetLastCommentId(222));

        _db.SetLastCommentId(222, 8);
        Assert.Equal(8, _db.GetLastCommentId(222));
    }

    [Fact]
    public void PendingRetry_Add_Get_Remove()
    {
        _db.AddPendingRetry(111, 30);
        _db.AddPendingRetry(111, 10);
        _db.AddPendingRetry(111, 20);

        var retries = _db.GetPendingRetries(111);
        Assert.Equal(new[] { 10, 20, 30 }, retries.Select(r => r.MessageId).ToArray());
        Assert.All(retries, r => Assert.Equal(111, r.PeerId));

        _db.RemovePendingRetry(111, 20);
        Assert.Equal(new[] { 10, 30 }, _db.GetPendingRetries(111).Select(r => r.MessageId).ToArray());

        // removing a missing record is a no-op
        _db.RemovePendingRetry(111, 999);
        Assert.Equal(new[] { 10, 30 }, _db.GetPendingRetries(111).Select(r => r.MessageId).ToArray());
    }

    [Fact]
    public void PendingRetry_Add_Same_Pair_Does_Not_Duplicate()
    {
        _db.AddPendingRetry(111, 10);
        _db.AddPendingRetry(111, 10);

        var retries = _db.GetPendingRetries(111);
        Assert.Single(retries);
        Assert.Equal(10, retries[0].MessageId);
    }

    [Fact]
    public void PendingRetry_Peers_Do_Not_Mix()
    {
        _db.AddPendingRetry(111, 10);
        _db.AddPendingRetry(222, 20);
        _db.AddPendingRetry(111, 30);

        Assert.Equal(new[] { 10, 30 }, _db.GetPendingRetries(111).Select(r => r.MessageId).ToArray());
        Assert.Equal(new[] { 20 }, _db.GetPendingRetries(222).Select(r => r.MessageId).ToArray());
        Assert.Empty(_db.GetPendingRetries(333));

        // the same message id on a different peer is a separate record
        _db.RemovePendingRetry(111, 10);
        Assert.DoesNotContain(_db.GetPendingRetries(111), r => r.MessageId == 10);
        Assert.Equal(new[] { 20 }, _db.GetPendingRetries(222).Select(r => r.MessageId).ToArray());
    }

    [Fact]
    public void Data_Survives_Close_And_Reopen()
    {
        _db.SetLastPostId(111, 10, 222);
        _db.SetLastCommentId(222, 7);
        _db.AddPendingRetry(111, 30);

        _db.Dispose();
        _db = new BackupDb(_dbPath);

        Assert.Equal(10, _db.GetLastPostId(111));
        Assert.Equal(7, _db.GetLastCommentId(222));
        var retries = _db.GetPendingRetries(111);
        Assert.Single(retries);
        Assert.Equal(30, retries[0].MessageId);
    }
}
