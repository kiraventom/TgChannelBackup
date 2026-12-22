using TgChannelBackup.Core;
using TL;
using Xunit;

namespace TgChannelBackup.Core.Tests;

public class MessageProcessorBuildPathTests
{
    private const long ChannelId = 1234567890L;
    private const string BasePath = "/backup/channel";

    private static Message CreateMessage(int id, DateTime date, long groupedId = 0) => new()
    {
        id = id,
        peer_id = new PeerChannel { channel_id = ChannelId },
        date = date,
        grouped_id = groupedId,
    };

    [Fact]
    public void BuildPath_Uses_Channel_Id_Date_And_Message_Id()
    {
        var date = new DateTime(2024, 3, 5, 14, 25, 36, DateTimeKind.Utc);
        var message = CreateMessage(42, date);

        // The implementation formats the local time of message.Date; build the expected
        // value the same way so the test does not depend on the machine's time zone.
        var local = message.Date.ToLocalTime();
        var expected = Path.Combine(
            BasePath,
            $"channel_{ChannelId}",
            local.ToString("yyyy-MM-dd"),
            $"post_42_{local.ToString("HH-mm-ss")}");

        Assert.Equal(expected, MessageProcessor.BuildPath(BasePath, message));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(777)]
    public void BuildPath_Uses_Grouped_Id_When_Present(long groupedId)
    {
        var date = new DateTime(2024, 12, 31, 23, 59, 58, DateTimeKind.Utc);
        var message = CreateMessage(42, date, groupedId);

        var local = message.Date.ToLocalTime();
        var postId = groupedId == 0 ? 42 : groupedId;
        var expected = Path.Combine(
            BasePath,
            $"channel_{ChannelId}",
            local.ToString("yyyy-MM-dd"),
            $"post_{postId}_{local.ToString("HH-mm-ss")}");

        Assert.Equal(expected, MessageProcessor.BuildPath(BasePath, message));
    }

    [Fact]
    public void BuildPath_Date_And_Time_Are_Zero_Padded()
    {
        var date = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var message = CreateMessage(7, date);

        var local = message.Date.ToLocalTime();
        var result = MessageProcessor.BuildPath(BasePath, message);

        Assert.Contains($"{local:yyyy-MM-dd}", result);
        Assert.EndsWith($"post_7_{local:HH-mm-ss}", result);
    }
}
