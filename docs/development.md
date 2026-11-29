# Developing PrimeTime TV

[← PrimeTime TV README](../README.md)

## Building from source

To build the image yourself instead of pulling it:

```bash
git clone https://github.com/pusta/primetime_tv.git
cd primetime_tv
cp .env.example .env
docker compose -f docker-compose.yml -f docker-compose.dev.yml up -d --build
```

## Developing without Docker

With the [.NET 10 SDK](https://dotnet.microsoft.com/download) installed:

```bash
cd server/PrimeTime.Server
dotnet run --urls http://localhost:8080
```

Local runs keep their data in `server/PrimeTime.Server/local-data/` (git-ignored). Set
`PRIMETIME_DATA_DIR` to put it somewhere else.

## Project layout

```
.
├── .github/workflows/docker.yml  # builds the image and publishes it to ghcr.io
├── docker-compose.yml        # runs the published image; SQLite data lives in a named volume
├── docker-compose.dev.yml    # override that builds the image from this checkout instead
├── Dockerfile                # two-stage .NET build → small ASP.NET runtime image, non-root
├── .env.example              # settings for docker compose
├── docs/                     # installation, remote access, user guide, security, app API
└── server/
    └── PrimeTime.Server/     # backend API and web UI
        ├── Program.cs        # startup: services, auth, middleware, routes
        ├── Endpoints/        # HTTP routes: health, auth, Jellyfin, libraries, channels, guide,
        │                     #   playback, streams, devices, tasks, and the app API
        ├── Jellyfin/         # Jellyfin API client and connection logic
        ├── Library/          # library selection and the scan task
        ├── Guide/            # channel rules, schedule generator, suggestions, colors
        ├── Playback/         # streams relayed from Jellyfin, and their limits
        ├── Tasks/            # background task runner and scheduler
        ├── Data/             # SQLite access, schema migrations, stores
        ├── Security/         # passwords, setup code, app tokens, two-factor sign-in,
        │                     #   recovery commands, web hardening
        └── wwwroot/          # web UI (plain HTML, CSS and JS; no build step)
```

## Why .NET and SQLite

- **ASP.NET Core (.NET 10)** gives a fast, well-supported HTTP server with cookie auth, rate
  limiting, an HTTP client and encryption (Data Protection) built in. The backend has one NuGet
  dependency, `Microsoft.Data.Sqlite`. Jellyfin itself is a .NET project, so its API models and
  conventions map over directly. It publishes to a ~100 MB runtime image that runs as non-root.
- **SQLite** keeps it to a single container: no separate database server to run, back up or
  upgrade. A self-hosted service with one household's channels and schedules is well within what
  it handles. If that ever stops being true, the data layer is small enough to move to Postgres.
- **A plain HTML/JS management UI** served by the backend means no Node toolchain or front-end
  build step. It can grow into a real front-end project when the UI needs it.

## Publishing images

[.github/workflows/docker.yml](../.github/workflows/docker.yml) builds the image for `amd64` and
`arm64` and pushes it to GitHub Container Registry:

- every push to `main` publishes `:edge` and `:sha-<commit>`
- a version tag publishes `:1.2.3`, `:1.2` and `:latest`:
  `git tag v1.2.3 && git push origin v1.2.3`
- pull requests build the image to check it, without publishing

The workflow signs in with the repository's built-in `GITHUB_TOKEN`, so no secrets are needed.
