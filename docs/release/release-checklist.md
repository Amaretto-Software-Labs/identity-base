# Identity.Base release checklist

- [ ] Review the [upgrade guide](../guides/upgrade-0.11.md) and move the changelog entry under the approved version and date.
- [ ] Check the target commit on main. Confirm the .NET, browser package, sample, PostgreSQL and SQL Server tests passed.
- [ ] Run the [local packaging rehearsal](../guides/release-process.md#rehearse-locally). Inspect the internal dependency versions and install all eight NuGet packages and five npm packages in clean consumers.
- [ ] Verify a physical platform authenticator, MFA continuation, consent, revocation and fallback login on the pilot host. Disable passkeys to test rollback while retaining the credential table.
- [ ] Confirm authorization to publish, the release commit, exact version, and both registry policies. The manual workflow creates a GitHub release even if both registry options are off.
- [ ] Run **Build and Publish** on main with the approved version and registry selections. Check the tag and release notes.
- [ ] Verify the published versions, provenance, dependencies and fresh installs. For a retry, check existing packages and select only the missing registry.

See [Release process](../guides/release-process.md) for workflow details.
