#!/usr/bin/env bash
# Run only against the isolated PostgreSQL service created for the CI job.
set -euo pipefail
: "${IDENTITY_TEST_PostgreSql:?A dedicated PostgreSQL test server is required}"
cd "$(dirname "$0")/../.."

tmp=$(mktemp -d)
pids=()
cleanup() {
  for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
  rm -f "$tmp/localhost.key" "$tmp/localhost.crt" "$tmp/"*.log
  rmdir "$tmp"
}
trap cleanup EXIT

export SAMPLE_HTTPS_CERT="$tmp/localhost.crt" SAMPLE_HTTPS_KEY="$tmp/localhost.key"
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj '/CN=localhost' -addext 'subjectAltName=DNS:localhost' \
  -out "$SAMPLE_HTTPS_CERT" -keyout "$SAMPLE_HTTPS_KEY" 2>/dev/null
PILOT_PASSWORD="Pilot-$(openssl rand -hex 18)A1!"
export PILOT_PASSWORD
database="IdentityBrowser_$(openssl rand -hex 8)"

start_host() {
  local project=$1 name=$2 api=$3 web=$4
  (
    cd "$project"
    export ASPNETCORE_ENVIRONMENT=Development DOTNET_ENVIRONMENT=Development
    export ASPNETCORE_URLS="https://localhost:$api"
    export Kestrel__Certificates__Default__Path="$SAMPLE_HTTPS_CERT" Kestrel__Certificates__Default__KeyPath="$SAMPLE_HTTPS_KEY"
    export ConnectionStrings__Primary="$IDENTITY_TEST_PostgreSql;Database=${database}_$api"
    export OpenIddict__ServerKeys__UseEphemeralDevelopmentKeys=true MailJet__Enabled=false
    export IdentitySeed__Enabled=true IdentitySeed__Email="pilot$api@example.com" IdentitySeed__Password="$PILOT_PASSWORD"
    export Passkeys__Enabled=true Passkeys__ServerDomain=localhost Passkeys__AllowedOrigins__0="https://localhost:$web"
    exec dotnet "bin/Release/net10.0/$name.dll"
  ) > "$tmp/$api.log" 2>&1 &
  pids+=("$!")
}

start_spa() {
  local project=$1 client=$2 api=$3 web=$4
  (
    cd "$project"
    export HOST=localhost PORT="$web" VITE_API_BASE="https://localhost:$api"
    export VITE_CLIENT_ID="$client" VITE_AUTHORIZE_REDIRECT="https://localhost:$web/auth/callback"
    exec node node_modules/vite/bin/vite.js --strictPort
  ) > "$tmp/$web.log" 2>&1 &
  pids+=("$!")
}

start_host Identity.Base.Host Identity.Base.Host 8181 5174
start_host apps/org-sample-api OrgSampleApi 8182 5173
start_spa apps/sample-client spa-client 8181 5174
start_spa apps/org-sample-client org-sample-client 8182 5173
for path in 8181/auth/passkeys/configuration 8182/auth/passkeys/configuration 5174/login 5173/login; do
  curl -kfsS --retry 20 --retry-delay 2 --retry-connrefused "https://localhost:$path" -o /dev/null
done
npm --prefix apps/passkey-tests test
