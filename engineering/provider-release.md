# Provider keys in official releases

Normal builds have no project keys. The [approval list](../.github/provider-release.json) selects TMDB, TheTVDB and Fanart.tv for Windows and Docker releases that pass the tag and environment gates below. Keep the keyless environment free of secrets. Never put an account credential, a subscriber PIN, a CI key or a private agreement in the repository.

## Before approving a provider

Confirm that the project account, audience, attribution, asset rights and cost permit distributing an extractable key in each requested format. Record the evidence privately. Review the actual credits at /about/credits on phone and desktop, the TMDB logo and notice, TheTVDB link where metadata is shown and Fanart.tv rights notice. Automated source checks catch missing elements but cannot establish permission or visual compliance.

1. Through a reviewed pull request, add only approved names to the applicable windows or docker array. Leave the other array empty if its format is outside the approval.
2. Store each approved project key only in the provider-release GitHub environment. Never duplicate the name at repository or organization level. Keep integration credentials separate.

| Provider ID | Release environment secret |
| --- | --- |
| tmdb | RELEASE_TMDB_API_KEY |
| tvdb | RELEASE_TVDB_API_KEY |
| fanart_tv | RELEASE_FANART_TV_API_KEY |

3. Set the repository variable PROVIDER_RELEASE_TAG to the exact upcoming version tag, for example v1.2.3. Leave it unset for ordinary publishing. Tag a reviewed main commit. Main, pull requests, Android, smoke builds and all other tags remain keyless.
4. Before approving the environment jobs, verify the exact tag, commit, workflow changes, approved formats and current grants. Reject unexpected deployments. Both publishing jobs target the protected environment for a selected tag. An empty format list still produces a keyless package. Missing approved secrets stop that format.
5. Clear the variable after publication. For revocation, cancel pending runs, revoke at the provider, remove the secret and approval, then ship a corrected version. Old binaries retain their embedded values.

## Verification

Run pwsh -File .github/scripts/provider-credits.ps1 and pwsh -File .github/scripts/test-provider-release.ps1 from the repository root. These checks run offline. The Windows build passes a runner-temporary path to Engine publish only. Docker mounts the file as a BuildKit secret for Engine publish with layer cache reuse and export disabled for keyed builds. The published assembly itself contains the approved keys.
