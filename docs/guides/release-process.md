# Release Process

This repository uses [Nerdbank.GitVersioning (NBGV)](https://github.com/dotnet/Nerdbank.GitVersioning) to generate deterministic SemVer across all NuGet and npm artifacts. The GitHub Actions workflow (`.github/workflows/ci.yml`) drives both validation and publishing.

## Versioning

- `version.json` defines the base version and treats the `main` branch (and tags matching `v*.*.*`) as public releases.
- CI packs without overriding `PackageVersion`; MSBuild picks up the version emitted by NBGV.
- The workflow installs the `nbgv` CLI to expose the calculated version (via `nbgv get-version -v SemVer2`) for artifact naming and npm publishes.

## Validation (push / pull request)

1. `build` job restores, builds, and tests the solution on every PR and `main` push.
2. When running on `main`, the job also:
   - Computes the current SemVer using `nbgv`.
   - Packs the NuGet projects (`Identity.Base`, `Identity.Base.Roles`, `Identity.Base.Admin`, `Identity.Base.AspNet`, `Identity.Base.Organizations`, `Identity.Base.ServicePrincipals`, `Identity.Base.Email.MailJet`, `Identity.Base.Email.SendGrid`) with `ContinuousIntegrationBuild=true`.
   - Builds the npm packages in:
     - `packages/identity-client-core/dist`
     - `packages/identity-angular-client/dist`
     - `packages/identity-angular-organizations/dist`
     - `packages/identity-react-client/dist`
     - `packages/identity-react-organizations/dist`.
   - Uploads each artefact set with versioned names for inspection.

No packages are published automatically during validation runs.

## Releasing

1. Ensure `main` contains the commits you want to release (and optionally push a `vX.Y.Z` tag).
2. From GitHub, trigger **Actions → CI → Run workflow** on the desired ref.
3. Optional inputs:
   - `package-version` – override the computed SemVer (normally omit if you tagged the commit).
   - `publish-to-nuget` – set to `true` to push the packed NuGet libraries using the short-lived key issued by NuGet.org.
   - `publish-to-npm` – set to `true` to publish the npm packages through npm trusted publishing/OIDC with provenance. Configure the matching GitHub repository/workflow at npm; no npm token is consumed by the current job.
4. The workflow reuses the validation steps, aligns npm package versions via Node scripts, and pushes the NuGet packages plus all npm packages to the selected registries.

> Tip: use `nbgv tag` locally to stamp a `vX.Y.Z` tag before triggering the release so that subsequent builds continue with the next prerelease number.

## Checklist before shipping

- [ ] CI build on `main` is green.
- [ ] The NuGet.org trusted-publishing policy for `amarettosoftware` names repository `Amaretto-Software-Labs/identity-base` and workflow `ci.yml`. Leave its environment empty to match the release job. The login defaults to the NuGet profile `amarettosoftware`. If another individual created the policy on behalf of the package owner, set the Actions variable `NUGET_USER` to that individual’s NuGet profile name.
- [ ] npm trusted-publishing configuration matches this repository/workflow, and the release job retains `id-token: write`, when publishing npm packages.
- [ ] Host migration notes cover model changes in `AppDbContext`, `IdentityRolesDbContext`, `OrganizationDbContext`, and `ServicePrincipalDbContext`.
- [ ] (Optional) Run `nbgv prepare-release` / `nbgv tag` to produce the final SemVer and commit tag.
- [ ] Trigger the `CI` workflow via `workflow_dispatch` with the required publish flags.
- [ ] Verify the packages on NuGet/npm and update the changelog.
