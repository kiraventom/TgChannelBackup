using Microsoft.Extensions.Logging.Abstractions;
using TgChannelBackup.Core.Downloader;
using TL;
using Xunit;

namespace TgChannelBackup.Core.Tests;

public class MediaDownloaderTests : IDisposable
{
    private readonly string _rootDir;

    public MediaDownloaderTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"tgbackup_dl_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_rootDir))
                Directory.Delete(_rootDir, recursive: true);
        }
        catch
        {
            // best-effort cleanup of temp files
        }
    }

    private sealed class FakeDownloadOptions : IDownloadOptions
    {
        public bool DryRun { get; init; }
        public bool Reconcile { get; init; }
    }

    private sealed class FakeDownloader : MediaDownloader<MessageMediaDocument>
    {
        private readonly Func<MessageMediaDocument, string, Task> _download;

        public FakeDownloader(Func<MessageMediaDocument, string, Task> download, bool dryRun = false, bool reconcile = false)
            : base(NullLogger<MediaDownloader<MessageMediaDocument>>.Instance,
                   new FakeDownloadOptions { DryRun = dryRun, Reconcile = reconcile },
                   telegramService: null)
        {
            _download = download;
        }

        protected override long GetFileId(MessageMediaDocument media) => 555;

        protected override string GetFileName(MessageMediaDocument media) => "file.bin";

        protected override Task DownloadMedia(MessageMediaDocument media, string path) => _download(media, path);
    }

    private static Func<MessageMediaDocument, string, Task> WriteContent(string content) => async (_, path) =>
    {
        await File.WriteAllTextAsync(path, content);
    };

    private static MessageMediaDocument NewMedia() => new();

    [Fact]
    public async Task New_File_Is_Written_To_Target()
    {
        var downloader = new FakeDownloader(WriteContent("new content"));
        var target = Path.Combine(_rootDir, "file.bin");

        var result = await downloader.Download(_rootDir, NewMedia());

        Assert.True(result.Success);
        Assert.True(result.Write);
        Assert.False(result.HashMismatch);
        Assert.Equal(555, result.FileId);
        Assert.Equal("new content", File.ReadAllText(target));
        Assert.False(File.Exists(target + ".part"));
    }

    [Fact]
    public async Task Existing_File_With_Same_Content_Is_Not_Rewritten()
    {
        var target = Path.Combine(_rootDir, "file.bin");
        await File.WriteAllTextAsync(target, "same content");
        var downloader = new FakeDownloader(WriteContent("same content"));

        var result = await downloader.Download(_rootDir, NewMedia());

        Assert.True(result.Success);
        Assert.False(result.Write);
        Assert.False(result.HashMismatch);
        Assert.Equal("same content", File.ReadAllText(target));
        Assert.False(File.Exists(target + ".part"));
    }

    [Fact]
    public async Task Existing_File_With_Different_Content_Is_Kept_When_Reconcile_Is_Off()
    {
        var target = Path.Combine(_rootDir, "file.bin");
        await File.WriteAllTextAsync(target, "old content");
        var downloader = new FakeDownloader(WriteContent("new content"), reconcile: false);

        var result = await downloader.Download(_rootDir, NewMedia());

        Assert.True(result.Success);
        Assert.False(result.Write);
        Assert.True(result.HashMismatch);
        Assert.Equal("old content", File.ReadAllText(target));
        Assert.False(File.Exists(target + ".part"));
    }

    [Fact]
    public async Task Existing_File_With_Different_Content_Is_Replaced_When_Reconcile_Is_On()
    {
        var target = Path.Combine(_rootDir, "file.bin");
        await File.WriteAllTextAsync(target, "old content");
        var downloader = new FakeDownloader(WriteContent("new content"), reconcile: true);

        var result = await downloader.Download(_rootDir, NewMedia());

        Assert.True(result.Success);
        Assert.True(result.Write);
        Assert.True(result.HashMismatch);
        Assert.Equal("new content", File.ReadAllText(target));
        Assert.False(File.Exists(target + ".part"));
    }

    [Fact]
    public async Task Exception_In_DownloadMedia_Returns_Error_And_Leaves_No_Part_File()
    {
        var downloader = new FakeDownloader(async (_, path) =>
        {
            await File.WriteAllTextAsync(path, "partial");
            throw new IOException("network failure");
        });

        var result = await downloader.Download(_rootDir, NewMedia());

        Assert.False(result.Success);
        Assert.Contains("network failure", result.ErrorMessage);
        Assert.Equal(555, result.FileId);
        Assert.False(File.Exists(Path.Combine(_rootDir, "file.bin")));
        Assert.False(File.Exists(Path.Combine(_rootDir, "file.bin.part")));
    }

    [Fact]
    public async Task DryRun_Does_Not_Create_Target_Directory_Or_Leave_Temp_Files()
    {
        var dryRunTarget = Path.Combine(_rootDir, "not_created");
        var tempBefore = SnapshotTempFiles();
        var downloader = new FakeDownloader(WriteContent("dry run content"), dryRun: true);

        var result = await downloader.Download(dryRunTarget, NewMedia());

        Assert.True(result.Success);
        Assert.False(result.Write);
        Assert.False(Directory.Exists(dryRunTarget));
        var tempAfter = SnapshotTempFiles();
        Assert.Equal(tempBefore, tempAfter);
    }

    private static string[] SnapshotTempFiles() =>
        Directory.GetFiles(Path.GetTempPath(), "tgbackup_*.tmp").OrderBy(f => f, StringComparer.Ordinal).ToArray();
}
