namespace MediaEngine.Contracts.Playback;

public sealed record CompanionQuestion(Guid ProfileId, Guid WorkId, string Question)
{
    public override string ToString() => "Private Companion lookup";
}

public sealed record CompanionAnswer(Guid WorkId, string Kind, string? Subject = null, string? Performer = null,
    string? Source = null, IReadOnlyList<string>? Choices = null);
