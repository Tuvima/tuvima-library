namespace MediaEngine.Domain.Contracts;

/// <summary>Schedule local title analysis after a preferred image changes.</summary>
public interface IHeroTitleQueue
{
    void Schedule(Guid owner);
}
