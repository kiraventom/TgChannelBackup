using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;
using TL;

namespace TgChannelBackup.Core;

public class BackupWorker : BackgroundService
{
    private const int MaxRetryAttempts = 3;

    private readonly TelegramService _telegramService;
    private readonly BackupDb _backupDb;
    private readonly IRunOptions _options;
    private readonly MessageProcessor _processor;
    private readonly ILogger<BackupWorker> _logger;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly BackupRunStats _stats;

    public BackupWorker(TelegramService telegramService, BackupDb archiveIndex, IRunOptions options, MessageProcessor processor, ILogger<BackupWorker> logger, IHostApplicationLifetime lifetime, BackupRunStats stats)
    {
        _telegramService = telegramService;
        _backupDb = archiveIndex;
        _options = options;
        _processor = processor;
        _logger = logger;
        _lifetime = lifetime;
        _stats = stats;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await _telegramService.LogIn();

        var channelId = _options.ChannelId;
        var channel = await _telegramService.GetChannelById(channelId);
        var commentGroup = await _telegramService.GetCommentsGroup(channel);
        var commentGroupId = commentGroup?.ID;

        var startId = _options.StartId ?? _backupDb.GetLastPostId(channel.ID) ?? 0;

        _logger.LogInformation("Processing {channelId} posts", channel.ID);
        await ProcessMessages(channel, channel.ID, startId, m => _backupDb.SetLastPostId(channel.ID, m, commentGroupId), m => true, ct);
        await ProcessPendingRetries(channel, channel.ID, m => true, ct);
        _logger.LogInformation("Processed {channelId} posts", channel.ID);

        if (commentGroup is not null)
        {
            var commentsStartId = _backupDb.GetLastCommentId(commentGroup.ID) ?? 0;
            _logger.LogInformation("Processing {channelId} comments {commentsGroupId}", channelId, commentGroup.ID);
            await ProcessMessages(commentGroup, commentGroup.ID, commentsStartId, 
                m => _backupDb.SetLastCommentId(commentGroup.ID, m), 
                m => m.from_id is not TL.PeerChannel,
                ct);
            await ProcessPendingRetries(commentGroup, commentGroup.ID, m => m.from_id is not TL.PeerChannel, ct);
            _logger.LogInformation("Processed {channelId} comments {commentsGroupId}", channelId, commentGroup.ID);
        }

        _lifetime.StopApplication();
    }

    private async Task ProcessMessages(InputPeerChannel peer, long peerId, long startId, Action<long> onSetLastId, Func<Message, bool> shouldSave, CancellationToken ct)
    {
        _logger.LogInformation("Starting at message_id={message_id}", startId);

        int totalWrites = 0, totalMismatches = 0, totalErrors = 0, totalCount = 0;

        await foreach (var messageBase in _telegramService.ScrollHistory(peer, (int)startId))
        {
            ct.ThrowIfCancellationRequested();

            if (messageBase is not Message message)
                continue;

            if (!shouldSave(message))
            {
                _logger.LogDebug("Skipped message_id={message_id} due to condition", message.ID);
                await Task.Delay(20, ct);
                continue;
            }

            var result = await ArchiveMessage(message, ct);

            if (result.Success)
            {
                onSetLastId(message.ID);
            }
            else
            {
                _logger.LogWarning("Message message_id={message_id} failed, adding to pending retries of peer {peer_id}", message.ID, peerId);
                _backupDb.AddPendingRetry(peerId, message.ID);
            }

            if (result.HashMismatch)
                totalMismatches++;

            if (!result.Success)
                totalErrors++;

            if (result.Write)
                totalWrites++;

            totalCount++;
        }

        _logger.LogInformation("Result: {cou} posts processed, {wri} files written, {mis} hash mismatches, {err} errors", totalCount, totalWrites, totalMismatches, totalErrors);
    }

    private async Task ProcessPendingRetries(InputPeerChannel peer, long peerId, Func<Message, bool> shouldSave, CancellationToken ct)
    {
        var pending = _backupDb.GetPendingRetries(peerId);
        if (pending.Count == 0)
            return;

        _logger.LogInformation("Processing {count} pending retries for peer {peer_id}", pending.Count, peerId);

        int recovered = 0, failed = 0;

        foreach (var item in pending)
        {
            ct.ThrowIfCancellationRequested();

            _stats.AddPendingRetries();

            Message message;
            try
            {
                message = await _telegramService.GetMessagesById(peer, item.MessageId);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to fetch pending message_id={message_id} of peer {peer_id}, keeping it in queue", item.MessageId, peerId);
                failed++;
                _stats.AddErrors();
                continue;
            }

            if (message is null)
            {
                // Deleted message: it can never be archived again, so drop it instead of counting an error.
                _logger.LogWarning("message {message_id} not found, dropping from retry queue", item.MessageId);
                _backupDb.RemovePendingRetry(peerId, item.MessageId);
                continue;
            }

            if (!shouldSave(message))
            {
                _logger.LogDebug("Pending message_id={message_id} of peer {peer_id} skipped due to condition, removing from queue", item.MessageId, peerId);
                _backupDb.RemovePendingRetry(peerId, item.MessageId);
                continue;
            }

            var result = await ArchiveMessage(message, ct);

            if (result.Success)
            {
                _backupDb.RemovePendingRetry(peerId, item.MessageId);
                recovered++;
                _stats.AddPendingRecovered();
                _logger.LogInformation("Pending message_id={message_id} of peer {peer_id} archived", item.MessageId, peerId);
            }
            else
            {
                failed++;
                _stats.AddErrors();
                _logger.LogWarning("Pending message_id={message_id} of peer {peer_id} failed again, keeping it in queue", item.MessageId, peerId);
            }
        }

        _logger.LogInformation("Pending retries for peer {peer_id}: {recovered} recovered, {failed} still failing", peerId, recovered, failed);
    }

    private async Task<DownloadResult> ArchiveMessage(Message message, CancellationToken ct)
    {
        int attempts = 0;

        var retryPipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder().Handle<Exception>(ex => ex is not OperationCanceledException || !ct.IsCancellationRequested),
                MaxRetryAttempts = MaxRetryAttempts,
                Delay = TimeSpan.FromSeconds(1),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                OnRetry = args =>
                {
                    _logger.LogWarning(args.Outcome.Exception,
                        "Attempt {attempt} to archive message_id={message_id} failed, retrying in {delay}",
                        args.AttemptNumber + 1, message.ID, args.RetryDelay);
                    return ValueTask.CompletedTask;
                },
            })
            .Build();

        try
        {
            var postPath = MessageProcessor.BuildPath(_options.TargetDir, message);
            var result = await retryPipeline.ExecuteAsync(async token =>
            {
                attempts++;
                return await _processor.ProcessMessage(message, postPath, _options.DryRun, token);
            }, ct);

            if (result.Success)
            {
                if (attempts > 1)
                    _stats.AddRetriedSuccess();

                _stats.AddProcessed();

                if (result.Write)
                    _stats.AddWritten();

                if (result.HashMismatch)
                    _stats.AddMismatches();
            }
            else
            {
                _stats.AddProcessed();
                _stats.AddErrors();
            }

            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to archive message_id={message_id} after {attempts} attempts", message.ID, attempts);
            _stats.AddProcessed();
            _stats.AddErrors();
            return new DownloadResult() { Success = false };
        }
    }
}

public record DownloadResult
{
    public bool Success { get; init; }
    public string Path { get; init; }
    public long FileId { get; init; }
    public string Hash { get; init; }
    public string ErrorMessage { get; init; }
    public bool Write { get; init; }
    public bool HashMismatch { get; init; }
}
