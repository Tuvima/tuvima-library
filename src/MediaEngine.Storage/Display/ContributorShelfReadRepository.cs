using System.Data;
using Dapper;

namespace MediaEngine.Storage.Display;

/// <summary>One primary credit of one file, with the person it names.</summary>
public sealed class ContributorCreditRow
{
    public Guid AssetId { get; init; }
    public Guid PersonId { get; init; }
    public string PersonName { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;
    public string? WikidataQid { get; init; }
    public string? HeadshotUrl { get; init; }
    public string? LocalHeadshotPath { get; init; }
    public bool IsPseudonym { get; init; }
}

/// <summary>
/// Read blueprint for the contributor shelves. It reads every primary credit with no Vault filter of its own: the shell
/// keeps only the credits of files on the viewer's authorized works list.
/// </summary>
public static class ContributorShelfReadRepository
{
    /// <summary>Every primary credit (a collective pseudonym replaces the people behind it), in file then billing order.</summary>
    public static List<ContributorCreditRow> QueryContributorCredits(IDbConnection conn, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return conn.Query<ContributorCreditRow>(new CommandDefinition(
            """
            SELECT credit.media_asset_id AS AssetId,
                   credit.person_id AS PersonId,
                   credit.person_name AS PersonName,
                   credit.role AS Role,
                   person.wikidata_qid AS WikidataQid,
                   person.headshot_url AS HeadshotUrl,
                   person.local_headshot_path AS LocalHeadshotPath,
                   person.is_pseudonym AS IsPseudonym
            FROM primary_person_media_credits credit
            INNER JOIN persons person ON person.id = credit.person_id
            WHERE credit.role != 'Author'
               OR NOT EXISTS (
                  SELECT 1
                  FROM primary_person_media_credits collective
                  INNER JOIN persons collective_person ON collective_person.id = collective.person_id
                  WHERE collective.media_asset_id = credit.media_asset_id
                    AND collective.role = credit.role
                    AND collective_person.is_pseudonym = 1
                    AND credit.person_id != collective.person_id
              )
            ORDER BY credit.media_asset_id, credit.billing_order;
            """,
            cancellationToken: ct)).ToList();
    }
}
