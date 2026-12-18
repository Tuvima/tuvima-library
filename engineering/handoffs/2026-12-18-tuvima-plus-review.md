# Tuvima+ implementation review for Library

**Proposed work · 2026-12-18 UTC · Reviewed Library `dfd2605dc`.** See the [server agreement](../contracts/self-hosted-apps-contract.md) and [backup storage notes](../contracts/tuvima-cloud-backup-storage.md). No changes to application behaviour or purchase availability.

## Owner and guest journeys

1. The server owner on either Tuvima+ Support 1 or Support 3 links up to three servers. The plan number counts community choices. Invited people use their own free sign-in. Keep household consent and local access intact.
2. An owner who stops renewing sees the date remote features stop. Local sign-in and home use continue. An unavailable service must not be displayed as a cancelled plan.
3. On a replacement computer, the owner signs in for backups before linking a server, selects a sealed backup and supplies the passphrase locally. Verify the restored keys and sign-in before reporting success.

## Work and proof

| Journey | Current code and recommended change | Evidence before enabling |
| --- | --- | --- |
| 1 | [Plan verification](../../src/MediaEngine.Application/TuvimaId/TuvimaIdPlanService.cs) already checks stored proof. Keep [feature checks](../../src/MediaEngine.Application/Services/ITuvimaIdPlan.cs) independent of display names and community counts. | Test Free, both paid plans, missing app features, three links, refused fourth link, expiry, suspension, invalid signature, refresh and clock rollback. |
| 1–2 | Update [member text](../../src/MediaEngine.Web/Resources/SharedStrings.resx), server linking, certificate and away messages, setup and backup errors. Check translated text, accessible labels, native restrictions and the app-name tests. | Test paid, unavailable and lapsed states. Check that Library remains the app name. Confirm the web subscription destination works before showing it. |
| 2 | Keep local operation independent of Tuvima ID. Verify signed permissions for remote use and Watch Together and enforce seat and chat restrictions separately. | Simulate seven days of grace, then loss of remote features. Confirm local playback, local sign-in and recovery on renewal. Never offer a paid guide until available. Keep tuner and supplied guide options usable. |
| 3 | [Current registrations](../../src/MediaEngine.Application/DependencyInjection/TuvimaBackupsAreaServiceCollectionExtensions.cs) select stand-ins for plan features, storage and restore sign-in. Preserve local sealing and connect the real backup operations through the existing agreement. | Use a separate test store and synthetic data. Verify upload, list, download, delete and a clean second installation. Cover wrong passphrase, service outage, quota, replacement, key rotation and restore-only access for 90 days after grace. Never send media or passphrases. |

Check the backup card, ID card, away access, proof and Watch Together tests plus a paired browser journey with exact service revisions. Agree on contract changes in both repositories before use. Deploy compatible ID support first and enable Library only after verification. If uploads fail, pause new uploads and preserve restore and local backup paths. Never erase existing backups during rollback.

## Plain English summary

Both Tuvima+ plans should give Library owners the same features. The current backup examples cannot prove that recovery works from another machine. Verify that journey before advertising off-device protection.
