using Microsoft.Graph.Contracts;
using Microsoft.Graph.Models;
using TeamsVoiceBot.Models;

namespace TeamsVoiceBot.Tests;

public sealed class JoinInfoTests
{
    private const string TenantId = "11111111-1111-1111-1111-111111111111";
    private const string OrganizerId = "22222222-2222-2222-2222-222222222222";
    private const string ThreadId = "19:meeting_MjA3ZjI1NzUtYzY0Ni00YjU0LWFhM2ItMzI1YjI0YjE4Y2M0@thread.v2";

    [Fact]
    public void ParseJoinUrl_LongUrl_ReturnsChatInfoAndOrganizerMeetingInfo()
    {
        var context = Uri.EscapeDataString(
            $"{{\"Tid\":\"{TenantId}\",\"Oid\":\"{OrganizerId}\",\"MessageId\":\"3\"}}");
        var url = $"https://teams.microsoft.com/l/meetup-join/{Uri.EscapeDataString(ThreadId)}/0?context={context}";

        var (chatInfo, meetingInfo) = JoinInfo.ParseJoinUrl(url);

        Assert.NotNull(chatInfo);
        Assert.Equal(ThreadId, chatInfo!.ThreadId);
        Assert.Equal("0", chatInfo.MessageId);
        Assert.Equal("3", chatInfo.ReplyChainMessageId);

        var organizerMeetingInfo = Assert.IsType<OrganizerMeetingInfo>(meetingInfo);
        Assert.Equal(OrganizerId, organizerMeetingInfo.Organizer!.User!.Id);
        Assert.Equal(TenantId, organizerMeetingInfo.Organizer.GetPrimaryIdentity().GetTenantId());
    }

    [Fact]
    public void ParseJoinUrl_ShortUrl_ReturnsJoinMeetingIdMeetingInfoWithoutChatInfo()
    {
        var (chatInfo, meetingInfo) = JoinInfo.ParseJoinUrl("https://teams.microsoft.com/meet/938271234567?p=AbC%2BdEf%2F123");

        Assert.Null(chatInfo);
        var shortInfo = Assert.IsType<JoinMeetingIdMeetingInfo>(meetingInfo);
        Assert.Equal("938271234567", shortInfo.JoinMeetingId);
        Assert.Equal("AbC+dEf/123", shortInfo.Passcode);
    }

    [Fact]
    public void ParseJoinUrl_ShortUrl_PreservesLiteralPlusInPasscode()
    {
        var (_, meetingInfo) = JoinInfo.ParseJoinUrl("https://teams.microsoft.com/meet/123456789?p=AbC+dEf");

        var shortInfo = Assert.IsType<JoinMeetingIdMeetingInfo>(meetingInfo);
        Assert.Equal("AbC+dEf", shortInfo.Passcode);
    }

    [Fact]
    public void ParseJoinUrl_ShortUrlWithoutPasscode_ReturnsNullPasscode()
    {
        var (_, meetingInfo) = JoinInfo.ParseJoinUrl("https://teams.microsoft.com/meet/123456789");

        var shortInfo = Assert.IsType<JoinMeetingIdMeetingInfo>(meetingInfo);
        Assert.Equal("123456789", shortInfo.JoinMeetingId);
        Assert.Null(shortInfo.Passcode);
    }

    [Fact]
    public void ParseJoinUrl_ShortUrlOnCloudHost_IsAccepted()
    {
        // L'hôte varie selon le cloud (teams.microsoft.com, teams.cloud.microsoft, clouds souverains...).
        var (chatInfo, meetingInfo) = JoinInfo.ParseJoinUrl("https://teams.cloud.microsoft/meet/123456789?p=xyz");

        Assert.Null(chatInfo);
        var shortInfo = Assert.IsType<JoinMeetingIdMeetingInfo>(meetingInfo);
        Assert.Equal("123456789", shortInfo.JoinMeetingId);
        Assert.Equal("xyz", shortInfo.Passcode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("pas une url")]
    [InlineData("http://teams.microsoft.com/meet/123456789")]
    [InlineData("https://teams.microsoft.com/meet/abc")]
    [InlineData("https://teams.microsoft.com/meet/123/extra")]
    public void ParseJoinUrl_InvalidUrl_ThrowsArgumentException(string url)
    {
        Assert.Throws<ArgumentException>(() => JoinInfo.ParseJoinUrl(url));
    }

    [Fact]
    public void ParseJoinUrl_LongUrlWithoutTid_ThrowsArgumentException()
    {
        var url = "https://teams.microsoft.com/l/meetup-join/19%3ameeting_abc%40thread.v2/0?context=%7b%22Oid%22%3a%22abc%22%7d";

        Assert.Throws<ArgumentException>(() => JoinInfo.ParseJoinUrl(url));
    }
}
