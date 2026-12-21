# Release process

Identity.Base ships eight NuGet libraries and five npm packages together. Pull requests verify installation of both package sets. A push to main uploads the archives. **Manual dispatch creates a GitHub release even if both publishing switches are off.**

## Version selection

- Pull requests rehearse the version in `packages/identity-client-core/package.json`. Keep all five source package versions, lockfiles and the React organizations peer version aligned. Preserve local `file:` links for workspace builds.
- Main builds use the SemVer reported by Nerdbank.GitVersioning from `version.json`. A manual release accepts an explicit `package-version`. Set it to the approved version from the changelog.
- `eng/pack-release.sh` supplies `IdentityBaseReleasePackageVersion` to MSBuild. The target in `Directory.Build.targets` aligns project references after version calculation. The npm packer replaces internal dependencies and peers in temporary copies, keeping workspace links intact.

## Rehearse locally

Use a clean checkout, a .NET 10 SDK, Node.js with npm, Python 3 and Bash. The following commands build packages and test the resulting archives with no registry writes, tags or releases. Dependency installation needs registry read access.

```bash
dotnet build Identity.sln -c Release
for package in client-core react-client react-organizations angular-client angular-organizations; do
  (cd "packages/identity-$package" && npm ci && npm run build)
done
bash eng/pack-release.sh 0.11.1
```

The verifier checks NuGet IDs, target frameworks, dependency versions and the restored package hashes. It builds a temporary .NET consumer. It also checks npm entry points and internal version ranges, installs all five tarballs together, compiles a TypeScript consumer and loads the exports in Node. The archives remain under `artifacts/`.

Pull requests additionally run the .NET tests with isolated PostgreSQL and SQL Server services, all five client coverage suites, both sample builds and the Chromium passkey test. The browser fixture uses synthetic accounts and temporary certificates. Check a physical authenticator before approving a release.

## Publish after approval

1. Confirm the green commit is on main, review the [checklist](../release/release-checklist.md) and finalize the changelog.
2. Open **Actions → Build and Publish → Run workflow** on main. Set `package-version`, `publish-to-nuget` and `publish-to-npm` intentionally. Each registry requires its trusted publishing policy for this repository and workflow.
3. The job builds, tests, packs and verifies the archives before creating the tag and release. It uploads `nuget-packages-<version>` and `npm-packages-<version>`. Selected registries receive the verified archives. NuGet uses a short-lived credential. npm uses [trusted publishing](https://docs.npmjs.com/trusted-publishers/) and [tarball publication](https://docs.npmjs.com/cli/v11/commands/npm-publish/) with provenance.
4. Verify the tag, release assets, package versions and a clean install from each selected registry. Record any partial publication before deciding how to resume.
