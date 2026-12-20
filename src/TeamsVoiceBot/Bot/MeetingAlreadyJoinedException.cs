namespace TeamsVoiceBot.Bot;

/// <summary>Levée lorsqu'une demande de participation concerne une réunion déjà rejointe par le bot.</summary>
public sealed class MeetingAlreadyJoinedException : Exception
{
    public MeetingAlreadyJoinedException(string message)
        : base(message)
    {
    }
}
