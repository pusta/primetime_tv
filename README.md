<p align="center">
  <img src="docs/images/logo.svg" alt="PrimeTime TV logo" width="120">
</p>

<h1 align="center">PrimeTime TV</h1>

<p align="center">
  <strong>Live TV, programmed from your own Jellyfin library.</strong>
</p>

<p align="center">
  <a href="https://primetimetv.media"><img alt="Website" src="https://img.shields.io/badge/website-primetimetv.media-00DCC8"></a>
  <a href="https://github.com/pusta/primetime_tv/releases"><img alt="Latest release" src="https://img.shields.io/github/v/tag/pusta/primetime_tv?label=release&sort=semver&color=A1F526"></a>
  <a href="#works-with"><img alt="Jellyfin 10.10 and newer" src="https://img.shields.io/badge/Jellyfin-10.10%2B-AA5CC3?logo=jellyfin&logoColor=white"></a>
  <a href="#quick-start"><img alt="Docker for amd64 and arm64" src="https://img.shields.io/badge/docker-amd64%20%7C%20arm64-2496ED?logo=docker&logoColor=white"></a>
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-lightgrey"></a>
</p>

<p align="center">
  <img src="docs/images/banner.jpg" alt="The PrimeTime TV guide on Apple TV, iPad and iPhone" width="900">
</p>

You own hundreds of movies and shows. So why does movie night start with twenty minutes of
scrolling, and end with something you've already seen?

PrimeTime TV does what television always did: it decides what's on. Point it at your
[Jellyfin](https://jellyfin.org) server and it turns your library into channels, like a film noir
channel, a comedy channel, or a Sherlock Holmes marathon that runs all night, and lays them out in a
real program guide. Turn it on, flip around, and stop on whatever catches your eye. It's already
playing.

It runs on your own server, right next to Jellyfin. Watch in a web browser, or from the couch with the
PrimeTime TV apps for Apple TV, iPhone and iPad.

## What you get

**Channels without the busywork.** PrimeTime TV reads your library and suggests channels by genre,
decade, collection, director, actor and network. Add the ones you like and they're on the air. Want
something specific? Build a channel by hand, or give it a few favorites and let it find more like them.

**A guide that feels like TV.** A week of listings on every channel. Tune in late and you join the
show in progress, the way broadcast works. Missed the opening? Start it over, then jump back to live.

**Made for the couch.** The Apple TV app signs in with a QR code, so nobody has to type a password with
a remote.

**Easy on your hardware.** Jellyfin handles the video, so there's no GPU, no FFmpeg and no transcoding
setup on this side. It's one small Docker container, for 64-bit Intel, AMD and ARM machines.

**Private by design.** It runs on your hardware and talks only to your Jellyfin server. No sign-up, no
cloud service, no tracking. A one-time setup code and optional two-factor sign-in keep it locked down.

## Works with

| | Supported |
| --- | --- |
| **Jellyfin** | 10.10 and newer, including the latest releases. Movie, show and mixed libraries. |
| **Server** | Docker with Compose on Linux, macOS or Windows (Docker Desktop, OrbStack or Docker Engine), on `amd64` or `arm64`. |
| **Watch on** | Any modern web browser, plus the PrimeTime TV apps for Apple TV, iPhone and iPad. |

## Contents

- [Works with](#works-with)
- [Quick start](#quick-start)
- [First-time setup](#first-time-setup)
- [Using PrimeTime TV](#using-primetime-tv)
- [Updating](#updating)
- [Reaching it from outside your home](#reaching-it-from-outside-your-home)
- [Security](#security)
- [Configuration](#configuration)
- [Documentation](#documentation)
- [License](#license)

## Quick start

You need Docker with Compose (Docker Desktop, OrbStack, or Docker Engine on Linux) and a Jellyfin
server that this machine can reach.

```bash
mkdir primetime && cd primetime
curl -fsSLO https://raw.githubusercontent.com/pusta/primetime_tv/main/docker-compose.yml
curl -fsSL https://raw.githubusercontent.com/pusta/primetime_tv/main/.env.example -o .env
docker compose up -d
```

Open `http://<this machine's address>:8080` and follow [First-time setup](#first-time-setup). You'll
need the setup code PrimeTime TV writes to its log:

```bash
docker compose logs primetime
```

Running it with `docker run`, or next to Jellyfin in the same compose file, is covered in
[Installing PrimeTime TV](docs/installation.md), along with which Jellyfin address to use, versions
and backups.

## First-time setup

Open `http://<this machine's address>:8080` (or the port you set as `PRIMETIME_HTTP_PORT`).

1. **Create the admin account.** The first visit asks for a setup code, a username and a password.
   The setup code proves you run the server: PrimeTime TV writes it to its log each time it starts
   until the admin account exists. See it with `docker compose logs primetime` (or
   `docker logs primetime`). The username and password are the PrimeTime TV admin login, separate
   from your Jellyfin users.
2. **Connect Jellyfin.** This starts a one-time setup. Enter the server URL and choose how PrimeTime TV
   signs in:
   - **API key** (recommended): in Jellyfin, open *Dashboard → API Keys*, create a key named
     "PrimeTime TV", and paste it in.
   - **Username and password**: PrimeTime TV signs in once, keeps the access token Jellyfin returns,
     and doesn't store the password. An administrator account sees each library's folder paths; a
     regular account sees just the libraries it has access to.
3. **Test connection** checks the details without saving them. **Save and continue** checks them
   again and stores them.
4. **Choose your libraries.** Tick the libraries to include and choose **Confirm and scan**. Movie,
   show and mixed libraries can be indexed.
5. **Wait for the first scan.** When it finishes, PrimeTime TV opens the **Guide** page. If every
   library fails to scan, you can try again or change your selection from the same screen.

Setup only happens once. After that, the connection and libraries are managed under
*Settings → Library*, even if you disconnect Jellyfin later.

## Using PrimeTime TV

- **The Guide** shows what's on each channel, a week ahead. Choose **Add channel** to pick from
  channels suggested from your library, or **Build your own** by category, by hand-picked titles,
  from titles like ones you choose, or from Jellyfin collections.
- **Watching** joins a program where the broadcast is, like live TV. **Start from Beginning**,
  **Back to Live** and **Info** work as you'd expect, and the channel moves on when a program ends.
- **Apps** for Apple TV, iPhone and iPad sign in with a QR code. Scan it, type the last four letters
  of the code the app shows, and approve the device.
- **Settings** covers your Jellyfin libraries, channel numbers, scheduled library scans, what's
  playing now, linked devices, and your account.

The [user guide](docs/user-guide.md) explains each of these in full.

## Updating

```bash
docker compose pull
docker compose up -d
```

Your data lives in the `primetime-data` volume and carries over. PrimeTime TV updates its database when
the new version starts, and going back to an older version afterwards isn't supported, so
[back up](docs/installation.md#backing-up-and-restoring) before big upgrades. To pin a version, see
[Choosing a version](docs/installation.md#choosing-a-version).

## Reaching it from outside your home

PrimeTime TV serves plain HTTP and is built for your home network. To use it away from home:

- **A VPN** (such as Tailscale or WireGuard) is the safest way. Nothing is exposed to the internet,
  and PrimeTime TV needs no changes.
- **A reverse proxy** with HTTPS makes it reachable at an address like
  `https://primetime.example.com`. [HTTPS and remote access](docs/remote-access.md) has complete
  Caddy setups, for use at home only or from the internet, plus a checklist for exposing it safely.

## Security

- **Setup code:** creating the first admin account needs a one-time code from PrimeTime TV's log, so
  nobody else can claim a new server.
- **Two-factor sign-in** (optional): turn it on under *Settings → Account* to ask for a code from an
  authenticator app as well as your password.
- **Locked out?** Run one of these on the server:

  ```bash
  docker compose exec primetime dotnet PrimeTime.Server.dll reset-password   # forgot your password
  docker compose exec primetime dotnet PrimeTime.Server.dll reset-2fa        # lost your second factor
  ```

[Security](docs/security.md) covers two-factor sign-in, recovering an account, and how passwords and
credentials are stored.

## Configuration

Set these in `.env` (see [.env.example](.env.example)):

| Variable              | Default       | What it does                                        |
| --------------------- | ------------- | --------------------------------------------------- |
| `PRIMETIME_IMAGE_TAG` | `latest`     | Which published image to run: `latest`, a version, or `edge` |
| `PRIMETIME_HTTP_PORT` | `8080`        | Port on your machine for the web UI and API         |
| `PRIMETIME_BIND_ADDRESS` | *(empty)*  | Address the port listens on; empty for all, `127.0.0.1` for a proxy on the same machine |
| `TZ`                  | `UTC`         | Time zone for logs, for example `America/New_York`  |
| `PRIMETIME_LOG_LEVEL` | `Information` | `Trace`, `Debug`, `Information`, `Warning`, `Error` |
| `PRIMETIME_TRUSTED_PROXIES` | *(empty)* | IP addresses or CIDR ranges of reverse proxies to trust |
| `PRIMETIME_PUBLIC_URL` | *(empty)* | The address people reach PrimeTime TV at; QR codes for the apps link here. With `https://`, sign-in only works over HTTPS |

Everything else (admin account, Jellyfin connection) is set in the web UI and stored in the
`primetime-data` Docker volume.

## Documentation

| Guide | What's in it |
| --- | --- |
| [primetimetv.media](https://primetimetv.media) | The PrimeTime TV website |
| [Installing PrimeTime TV](docs/installation.md) | `docker run`, running next to Jellyfin, Jellyfin addresses, versions, updating, backups, useful commands, the health check |
| [HTTPS and remote access](docs/remote-access.md) | Caddy setups for HTTPS at home or on the internet, other reverse proxies, and a checklist before exposing it |
| [User guide](docs/user-guide.md) | The library index, channels and the Guide, watching, streams, apps and devices, scheduled tasks |
| [Security](docs/security.md) | Two-factor sign-in, recovering a locked account, how credentials are stored |
| [App API](docs/app-api.md) | The API the Apple TV, iPhone and iPad apps use |
| [Developing PrimeTime TV](docs/development.md) | Building from source, running without Docker, project layout, publishing images |
| [Privacy policy](PRIVACY.md) | What the Apple TV, iPhone and iPad apps send, and to whom |

## License

[MIT](LICENSE)

The web player includes [hls.js](https://github.com/video-dev/hls.js), under the Apache License 2.0
(`server/PrimeTime.Server/wwwroot/vendor/hls.js-LICENSE`).
