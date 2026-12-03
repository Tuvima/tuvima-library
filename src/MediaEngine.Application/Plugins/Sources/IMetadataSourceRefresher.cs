namespace MediaEngine.Application.Plugins.Sources;

/// <summary>Brings the running provider list in step with the provider files.</summary>
public interface IMetadataSourceRefresher
{
    void Refresh();
}
