namespace MediaEngine.Storage.Contracts;

public sealed class PhotoGroupMember
{
    public Guid Id { get; init; }
    public Guid LibraryId { get; init; }
    public string FileName { get; init; } = "";
    public long ByteSize { get; init; }
    public Guid? StackId { get; init; }
    public Guid FileId { get; init; }
    public Guid? KeepWith { get; init; }
}

public interface IViewPhotoGroupRepository
{
    IReadOnlyList<PhotoGroupMember> Read(Guid owner, Guid library, bool duplicates, Guid? stack, CancellationToken ct);
    Task<bool> ChangeAsync(Guid owner, Guid library, string action, Guid[] ids, Guid? stack, CancellationToken ct);
}
