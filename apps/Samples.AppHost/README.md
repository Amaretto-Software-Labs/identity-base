# Org Sample Aspire Host

This Aspire app host runs the entire sample landscape:

- `identity-base-host` – the Identity.Base sample host (local Identity Provider).
- `org-sample-api` – the PostgreSQL-backed Identity/Base organizations sample.
- `org-sample-client` – React SPA demonstrating multi-organization flows.
- `sample-api` & `sample-client` – the lightweight API/SPA pair that ships with the repository.

## Prerequisites
- Install the .NET 10 SDK and run `dotnet dev-certs https --trust`. Both Vite clients use the ASP.NET Core development certificate. To supply a local PEM certificate instead, set `SAMPLE_HTTPS_CERT` and `SAMPLE_HTTPS_KEY` before startup.
- Node.js 22.12 or later available on your PATH.
- Run `npm install` once inside `apps/org-sample-client` and `apps/sample-client` before starting the host so the dev servers have their dependencies.
- A PostgreSQL instance that matches the connection string expected by the samples (defaults to `Host=localhost;Port=5432;Database=identity_org_sample;Username=postgres;Password=P@ssword123`). Edit `ConnectionStrings:Primary` in `Samples.AppHost` settings or set the environment variable before launching if you use a different server/container.

## Running
```bash
dotnet run --project apps/Samples.AppHost/Samples.AppHost.csproj
```

The Aspire dashboard will open automatically. From there you can launch each web app:

| Resource | Default URL |
| --- | --- |
| org-sample-client | https://localhost:5173 |
| org-sample-api | https://localhost:8182 |
| sample-client | https://localhost:5174 |
| sample-api | https://localhost:8199 |
| identity-base-host | https://localhost:8181 |
| Aspire dashboard | Usually http://localhost:18888 (shown in console output) |

> `org-sample-api` and `identity-base-host` apply EF Core migrations automatically on startup.

To stop everything, terminate the `dotnet run` process; Aspire tears down the containers for you.
