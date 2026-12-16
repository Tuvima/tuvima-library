using System.Text.Json.Nodes;
using MediaEngine.Providers.Services;

namespace MediaEngine.Providers.Tests;

public sealed class EpisodeCreditReaderTests
{
    [Fact]
    public void RejectsPartialOrMismatchedEvidenceAndAcceptsVerifiedEmpty()
    {
        var response = JsonNode.Parse("""{"id":31,"cast":[],"guest_stars":[],"crew":[]}""")!;
        Assert.Null(EpisodeCreditReader.Read(response, "32"));
        Assert.Empty(EpisodeCreditReader.Read(response, "31")!);
        response.AsObject().Remove("crew");
        Assert.Null(EpisodeCreditReader.Read(response, "31"));
    }

    [Fact]
    public void PreservesCoDirectorsGuestCharactersAndDistinctJobs()
    {
        var response = JsonNode.Parse("""
            {"id":31,"cast":[],"guest_stars":[{"id":2,"credit_id":"a","name":"Guest","character":"Driver","order":3}],
             "crew":[{"id":3,"credit_id":"b","name":"First","job":"Director"},
                     {"id":3,"credit_id":"b","name":"First","job":"Director"},
                     {"id":4,"credit_id":"c","name":"Second","job":"Director"},
                     {"id":4,"credit_id":"d","name":"Second","job":"Writer"}]}
            """);
        var rows = EpisodeCreditReader.Read(response, "31")!;
        Assert.Equal(4, rows.Count);
        Assert.Equal("Driver", rows[0].Character);
        Assert.Equal(3, rows[0].Order);
        Assert.Equal(2, rows.Count(x => x.Job == "Director"));
        Assert.Single(rows, x => x.Job == "Writer");
    }
}
