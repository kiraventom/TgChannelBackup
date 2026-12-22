using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using TL;

namespace TgChannelBackup.Core.Downloader;

public abstract class MediaDownloader<T> where T : MessageMedia
{
    protected readonly ILogger<MediaDownloader<T>> _logger;
    protected readonly IDownloadOptions _downloadOptions;
    protected readonly TelegramService _telegramService;

    protected MediaDownloader(ILogger<MediaDownloader<T>> logger, IDownloadOptions downloadOptions, TelegramService telegramService)
    {
        _logger = logger;
        _downloadOptions = downloadOptions;
        _telegramService = telegramService;
    }

    public async Task<DownloadResult> Download(string postPath, T media)
    {
        try
        {
            return await DownloadInternal(postPath, media);
        }
        catch (Exception ex)
        {
            return new DownloadResult()
            {
                Success = false,
                ErrorMessage = ex.Message,
                FileId = GetFileId(media)
            };
        }
    }

    protected abstract long GetFileId(T media);
    protected abstract string GetFileName(T media);
    protected abstract Task DownloadMedia(T media, string path);

    private async Task<DownloadResult> DownloadInternal(string postPath, T media)
    {
        var filePath = Path.Combine(postPath, GetFileName(media));
        bool fileExists = File.Exists(filePath);

        // In dry-run nothing may be written to the target directory (it may not even exist),
        // so download into the system temp directory. Otherwise download next to the target
        // file: MessageProcessor has already created postPath, so the final rename stays
        // within one filesystem and is atomic.
        var downloadPath = _downloadOptions.DryRun
            ? Path.Combine(Path.GetTempPath(), $"tgbackup_{Guid.NewGuid():N}.tmp")
            : filePath + ".part";

        bool movedToTarget = false;
        try
        {
            await DownloadMedia(media, downloadPath);

            var newHash = GetMD5(downloadPath);

            bool writeFile = true;
            bool hashMismatch = false;
            if (fileExists)
            {
                writeFile = false;

                var existingHash = GetMD5(filePath); // TODO Database
                hashMismatch = !newHash.Equals(existingHash, StringComparison.OrdinalIgnoreCase);
                if (hashMismatch)
                {
                    _logger.LogWarning("File {path} hash mismatch, {existingHash} != {newHash}", filePath, existingHash, newHash);
                    if (_downloadOptions.Reconcile)
                        writeFile = true;
                }
                else
                {
                    _logger.LogInformation("Hashes match at '{path}'", filePath);
                }
            }

            if (_downloadOptions.DryRun)
                writeFile = false;

            if (writeFile)
            {
                // Move (rename) from the .part file; overwrites an outdated file atomically
                // instead of delete + copy.
                File.Move(downloadPath, filePath, overwrite: true);
                movedToTarget = true;
                _logger.LogInformation("Write file at '{path}'", filePath);
            }

            return new DownloadResult()
            {
                Success = true,
                FileId = GetFileId(media),
                Path = filePath,
                Hash = newHash,
                Write = writeFile,
                HashMismatch = hashMismatch
            };
        }
        finally
        {
            if (!movedToTarget)
                TryDeleteFile(downloadPath);
        }
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete temporary file '{path}'", path);
        }
    }

    protected static string GetMD5(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return GetMD5(stream);
    }

    protected static string GetMD5(Stream stream)
    {
        using var md5 = MD5.Create();
        var hashArr = md5.ComputeHash(stream);
        return BitConverter.ToString(hashArr).Replace("-", "").ToLowerInvariant();
    }
}

