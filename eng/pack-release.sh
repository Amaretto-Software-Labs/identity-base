#!/usr/bin/env bash
# Build the solution and all five client packages first. This script never publishes.
set -euo pipefail
cd "$(dirname "$0")/.."
version=${1:?Supply the release version}
output=${2:-artifacts}
if [[ ! $version =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$ ]]; then
  echo 'Expected a semantic version.' >&2
  exit 1
fi

mkdir -p "$output"
for project in Identity.Base Identity.Base.Roles Identity.Base.Admin Identity.Base.Organizations \
               Identity.Base.ServicePrincipals Identity.Base.AspNet Identity.Base.Email.MailJet Identity.Base.Email.SendGrid; do
  dotnet pack "$project/$project.csproj" --configuration Release --no-build \
    -p:ContinuousIntegrationBuild=true -p:IdentityBaseReleasePackageVersion="$version" -o "$output"
done

for package in packages/identity-*; do
  npm --prefix "$package" run typecheck --if-present
done
node eng/pack-npm.mjs "$version" "$output"
python3 eng/verify-packages.py "$version" "$output"
