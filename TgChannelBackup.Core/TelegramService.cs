using Microsoft.Extensions.Logging;
using TL;
using WTelegram;

namespace TgChannelBackup.Core;

public class TelegramService : IAsyncDisposable
{
    private readonly Client _client;
    private readonly ILogger<TelegramService> _logger;
    private readonly Dictionary<long, TL.Channel> _channels = new();
    private Dictionary<long, TL.ChatBase> _allChats;   // lazy cache, null until loaded

    public TelegramService(ILogger<TelegramService> logger)
    {
        _logger = logger;
        _client = new Client(Config);
    }

    private static string Config(string key) => key switch
    {
        "api_id" => Environment.GetEnvironmentVariable("TG_API_ID"),
        "api_hash" => Environment.GetEnvironmentVariable("TG_API_HASH"),
        "phone_number" => Environment.GetEnvironmentVariable("TG_PHONE"),
        "password" => Environment.GetEnvironmentVariable("TG_PASSWORD"),
        "verification_code" => GetVerificationCode(),
        _ => null
    };

    private static string GetVerificationCode()
    {
        Console.Write("\nCode: ");
        return Console.ReadLine();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    public async Task LogIn()
    {
        await _client.LoginUserIfNeeded();
        _logger.LogInformation("Logged in as {user}", _client.User);
    }

    public async Task DownloadFile(MessageMediaPhoto photo, string path)
    {
        // FileMode.Create truncates an existing file (e.g. a stale .part after a crash),
        // unlike File.OpenWrite which overwrites in place and leaves the tail behind.
        await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        await _client.DownloadFileAsync((Photo)photo.photo, fs);
    }

    public async Task DownloadFile(MessageMediaDocument document, string path)
    {
        await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        await _client.DownloadFileAsync((Document)document.document, fs);
    }
    
    public async Task<InputPeerChannel> GetChannelById(long channelId)
    {
        var channel = await GetChannel(channelId);
        return (InputPeerChannel)channel.ToInputPeer();
    }

    public async Task<string> GetChannelUsername(long channelId)
    {
        var channel = await GetChannel(channelId);
        return channel?.MainUsername;
    }

    // Resolves a single channel by id (one RPC) and caches it for the lifetime of this instance,
    // instead of fetching the whole dialog list of the account on every call.
    // InputChannel carries access_hash = 0, which Telegram may reject with CHANNEL_INVALID
    // (WTelegramClient does not resolve access hashes automatically), so fall back to the
    // cached dialog list of the account once per process.
    private async Task<TL.Channel> GetChannel(long channelId)
    {
        if (_channels.TryGetValue(channelId, out var cached))
            return cached;

        TL.Channel channel = null;
        try
        {
            var chats = await _client.Channels_GetChannels(new[] { new InputChannel(channelId, 0) });
            if (chats.chats.TryGetValue(channelId, out var chat) && chat is TL.Channel found)
                channel = found;
        }
        catch (TL.RpcException ex)
        {
            _logger.LogWarning(ex, "Channels_GetChannels failed for channel {channelId}, falling back to GetAllChats", channelId);
        }

        if (channel is null)
        {
            _allChats ??= (await _client.Messages_GetAllChats()).chats;
            if (_allChats.TryGetValue(channelId, out var chat) && chat is TL.Channel fallback)
                channel = fallback;
        }

        if (channel is null)
            throw new KeyNotFoundException($"Channel {channelId} was not found among the channels available to the logged in account");

        _channels[channelId] = channel;
        return channel;
    }

    public async IAsyncEnumerable<MessageBase> ScrollHistory(InputPeerChannel channel, int start)
    {
        // `start` is the exclusive upper bound: we walk history downwards, yielding messages
        // with id < start. start == 0 means "from the newest message".
        int offset = (int)start;

        const int limit = 100;
        while (true)
        {
            var history = await _client.Messages_GetHistory(channel, offset_id: offset, limit: limit);
            if (history.Messages.Length == 0)
                break;

            foreach (var message in history.Messages.OrderBy(m => m.ID))
                yield return message;

            offset = history.Messages.Min(m => m.ID);
        }
    }

    public async Task<Message> GetMessagesById(InputPeerChannel peer, int id)
    {
        var messages = await _client.GetMessages(peer, id);
        return messages.Messages.OfType<Message>().FirstOrDefault(m => m.ID == id);
    }

    public async Task<InputPeerChannel> GetCommentsGroup(InputPeerChannel channel)
    {
        var fullChannel = await _client.GetFullChat(channel);
        var key = fullChannel.chats.Keys.FirstOrDefault(k => k != channel.channel_id);
        if (key == default)
            return null;

        var groupChat = fullChannel.chats[key];
        return (InputPeerChannel)groupChat.ToInputPeer();
    }
}
