using MediaEngine.Contracts.Activity;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class DashboardIdentityClient
{
    public Task<DashboardAccessMutationResult<PersonalReview>> PersonalReviewAsync(
        ReviewAction action, CancellationToken ct = default) =>
        SendMutationAsync<ReviewAction, PersonalReview>(HttpMethod.Post, "/api/v1/me/activity-review", action, ct);
}
