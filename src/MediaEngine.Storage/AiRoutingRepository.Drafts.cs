namespace MediaEngine.Storage;

/// <summary>Server-side binding for a single scoped reservation. Never populated from a client DTO.</summary>
public sealed record DraftFunding(Guid Profile, Guid Library, bool Shared, bool Administrator,
    string Account, long Generation, long PayerRevision, string Attempt, DateTimeOffset Expires)
{
    public const string PrivateTask = "PrivateWorldDraft";
    public const string LibraryTask = "LibraryWorldDraft";

    internal bool Allows(CloudCredential key, CloudHold hold) =>
        Profile != Guid.Empty && Library != Guid.Empty && Account == key.Account && Generation == key.Generation &&
        Expires > DateTimeOffset.UtcNow && Attempt == hold.Id && hold.Permit == null &&
        (Shared ? Administrator && key.Owner == AiRoutingRepository.Shared && hold.TaskName == LibraryTask
            : key.Owner == Profile.ToString() && hold.TaskName == PrivateTask && hold.Batch == null);
}
