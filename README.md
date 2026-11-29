# PrimeTime TV

Turn your Jellyfin server into a broadcast-style TV service.

PrimeTime is a self-hosted service that sits next to [Jellyfin](https://jellyfin.org). It will build
24/7 channels from your Jellyfin library and play them on a schedule, with a channel guide, so you
can tune in and see whatever is "on" instead of picking something to watch. Native apps for iPhone,
iPad and Apple TV come later.

> **Status: 1.0.** PrimeTime runs in Docker, walks you through a one-time setup, connects to a
> Jellyfin server, indexes the movies and shows in the libraries you choose, schedules channels into
> a TV guide, and plays them in the browser. The native apps are in progress.

## Deploying

PrimeTime runs as a single container. The prebuilt image, for `linux/amd64` (most PCs and servers)
and `linux/arm64` (Apple Silicon, Raspberry Pi 4/5 and other ARM boards), is published at:

```
ghcr.io/pusta/primetime_tv
```

You need Docker with Compose (Docker Desktop, OrbStack, or Docker Engine on Linux) and a Jellyfin
server that the machine running PrimeTime can reach. PrimeTime doesn't transcode, so it needs no GPU
and very little CPU; viewers' video streams pass through it, so give it a decent network connection.

### Option 1: Docker Compose (recommended)

Download the compose file and the example settings into a folder of their own, then start it:

```bash
mkdir primetime && cd primetime
curl -fsSLO https://raw.githubusercontent.com/pusta/primetime_tv/main/docker-compose.yml
curl -fsSL https://raw.githubusercontent.com/pusta/primetime_tv/main/.env.example -o .env
docker compose up -d
```

Open `http://<this machine's address>:8080` and follow [First-time setup](#first-time-setup). You'll
need the setup code PrimeTime writes to its log: `docker compose logs primetime`.

Before you start, or any time after, edit `.env` to change the settings. The ones most worth setting:

- `TZ`: your time zone, for example `America/New_York`, so log times are local. (The guide always
  shows times in each viewer's own time zone.)
- `PRIMETIME_HTTP_PORT`: if something else already uses port 8080.
- `PRIMETIME_PUBLIC_URL`: the address your phone and TV will use to reach PrimeTime, for example
  `http://192.168.1.20:8080`. Sign-in QR codes for the apps point here.

Run `docker compose up -d` again after changing `.env`. All settings are listed under
[Configuration](#configuration).

### Option 2: `docker run`

The same thing without a compose file:

```bash
docker run -d --name primetime --restart unless-stopped \
  -p 8080:8080 \
  -v primetime-data:/data \
  -e TZ=America/New_York \
  -e PRIMETIME_PUBLIC_URL=http://192.168.1.20:8080 \
  --add-host host.docker.internal:host-gateway \
  ghcr.io/pusta/primetime_tv:latest
```

### Option 3: next to Jellyfin in the same compose file

If Jellyfin already runs from a compose file, you can add PrimeTime to it. Both containers then share
a network, and PrimeTime reaches Jellyfin by its service name:

```yaml
services:
  jellyfin:
    # ...your existing Jellyfin service...

  primetime:
    image: ghcr.io/pusta/primetime_tv:latest
    container_name: primetime
    restart: unless-stopped
    ports:
      - "8080:8080"
    environment:
      TZ: America/New_York
      PRIMETIME_PUBLIC_URL: http://192.168.1.20:8080
    volumes:
      - primetime-data:/data

volumes:
  primetime-data:
```

During setup, use `http://jellyfin:8096` as the Jellyfin URL (or whatever the service is called).
The same compose snippet works as a stack in Portainer or Dockge.

### Which Jellyfin URL to use

PrimeTime connects to Jellyfin from inside its container, so `localhost` means the container, not
your computer.

| Jellyfin runs…                         | Use                                       |
| -------------------------------------- | ----------------------------------------- |
| on the same computer, outside Docker   | `http://host.docker.internal:8096`        |
| in Docker, in the same compose project | `http://jellyfin:8096` (its service name) |
| on another machine on your network     | `http://192.168.x.x:8096` or its hostname |

If Jellyfin uses a base URL (for example `/jellyfin`), include it.

### Choosing a version

`PRIMETIME_IMAGE_TAG` in `.env` (or the tag after `:` in the image name) picks what you run:

| Image tag               | What it is                                                     |
| ----------------------- | -------------------------------------------------------------- |
| `latest`                | the newest release (default)                                   |
| `1.0.0`                 | one specific release                                           |
| `1.0`                   | the newest patch of 1.0 (bug fixes only)                       |
| `1`                     | the newest 1.x release                                         |
| `edge`                  | the newest build of the `main` branch; may be unstable         |

Pin a version such as `1.0` or `1` if you'd rather update on your own schedule.

### Updating

```bash
docker compose pull
docker compose up -d
```

With `docker run`, pull the new image, then remove the container and run the same command again.
Your data lives in the `primetime-data` volume, so it carries over. Database changes are applied
automatically when the new version starts. Moving back to an older version after that isn't
supported, so back up first.

### Backing up and restoring

Everything PrimeTime keeps (admin account, Jellyfin connection, channels, schedules and the
keys that encrypt the Jellyfin credentials) is in the `/data` volume. To back it up from the folder
with your compose file:

```bash
docker compose stop
docker run --rm --volumes-from primetime -v "$PWD":/backup alpine \
  tar czf /backup/primetime-data.tgz -C /data .
docker compose start
```

To restore, stop PrimeTime, unpack the archive into the volume, and start it again:

```bash
docker compose stop
docker run --rm --volumes-from primetime -v "$PWD":/backup alpine \
  sh -c 'rm -rf /data/* && tar xzf /backup/primetime-data.tgz -C /data'
docker compose start
```

The backup holds the encryption keys alongside the database, so store it as carefully as a password.

### HTTPS with Caddy

PrimeTime serves plain HTTP. For HTTPS, run [Caddy](https://caddyserver.com) in front of it. Caddy
gets and renews the certificate, and passes requests on to PrimeTime over a private Docker network.
There are three ways to set it up:

| Setup | Reachable from | Certificate | Apple TV app |
| --- | --- | --- | --- |
| [Home only, with your own domain](#home-only-with-your-own-domain) | Your network (and VPN) | Let's Encrypt, using a DNS challenge; no ports opened | Works |
| [Home only, without a domain](#home-only-without-a-domain) | Your network (and VPN) | Caddy's own; each device must trust it | Doesn't work |
| [Reachable from the internet](#reachable-from-the-internet) | Anywhere | Let's Encrypt | Works |

#### The compose file

All three use this `docker-compose.yml` in place of the one from Option 1. It runs Caddy and
PrimeTime together, and doesn't publish PrimeTime's port, so Caddy is the only way in. Keep it in
the same folder and the existing `primetime-data` volume carries over. It sets PrimeTime's options
directly, so `.env` no longer applies.

```yaml
services:
  primetime:
    image: ghcr.io/pusta/primetime_tv:latest
    container_name: primetime
    restart: unless-stopped
    # No ports: only Caddy can reach PrimeTime.
    environment:
      TZ: America/New_York
      PRIMETIME_PUBLIC_URL: https://primetime.example.com
      PRIMETIME_TRUSTED_PROXIES: 172.30.0.2
    volumes:
      - primetime-data:/data
    extra_hosts:
      - "host.docker.internal:host-gateway"
    networks:
      - proxy

  caddy:
    image: caddy:2
    container_name: caddy
    restart: unless-stopped
    ports:
      - "80:80"
      - "443:443"
    volumes:
      - ./Caddyfile:/etc/caddy/Caddyfile:ro
      - caddy-data:/data
      - caddy-config:/config
    networks:
      proxy:
        ipv4_address: 172.30.0.2

networks:
  proxy:
    ipam:
      config:
        - subnet: 172.30.0.0/24

volumes:
  primetime-data:
  caddy-data:
  caddy-config:
```

- `PRIMETIME_PUBLIC_URL` is the HTTPS address. Sign-in QR codes point here, and with `https://`
  signing in only works over HTTPS.
- `PRIMETIME_TRUSTED_PROXIES` is Caddy's fixed address on the `proxy` network, so PrimeTime trusts
  its `X-Forwarded-*` headers about the real client and HTTPS, and no other container's.
- If Jellyfin is in the same compose file (Option 3), keep it off the `proxy` network.

Then add a `Caddyfile` next to the compose file, as one of the setups below describes.

#### Home only, with your own domain

You get a real certificate that every device trusts, including the Apple TV, with nothing open to the
internet. Caddy proves you own the domain through your DNS provider instead of an open port. You need
a domain whose DNS is at a provider with a [Caddy DNS plugin](https://github.com/caddy-dns), and an
API token for it that can edit DNS records. Cloudflare is used here.

1. Point a name such as `primetime.home.example.com` at the machine's **local** address, for example
   `192.168.1.20`. Use your DNS provider, or your router, Pi-hole or AdGuard Home.
2. The standard Caddy image has no DNS plugins, so build one. Save this as `Dockerfile.caddy`:

   ```dockerfile
   FROM caddy:2-builder AS builder
   RUN xcaddy build --with github.com/caddy-dns/cloudflare

   FROM caddy:2
   COPY --from=builder /usr/bin/caddy /usr/bin/caddy
   ```

   In the compose file's `caddy` service, replace `image: caddy:2` with:

   ```yaml
       build:
         context: .
         dockerfile: Dockerfile.caddy
       environment:
         CLOUDFLARE_API_TOKEN: your-token-here
   ```

3. Write the `Caddyfile`:

   ```
   primetime.home.example.com {
       tls {
           dns cloudflare {env.CLOUDFLARE_API_TOKEN}
       }
       reverse_proxy primetime:8080
       header Strict-Transport-Security "max-age=31536000"
   }
   ```

4. Set `PRIMETIME_PUBLIC_URL` to `https://primetime.home.example.com` and start it with
   `docker compose up -d --build`. Don't forward any ports on your router.

Some routers drop DNS answers that point to a local address, as protection against DNS rebinding. If
the name doesn't resolve at home, allow the domain in the router's settings, or add the record in the
router or Pi-hole instead.

#### Home only, without a domain

Caddy can issue its own certificates, with no domain and no internet access. Each device then has to
trust Caddy's root certificate. Browsers, Macs, iPhones and iPads can; an Apple TV can't without
device-management tools, so use the setup above for the Apple TV app.

1. Point a name such as `primetime.home.arpa` at the machine's local address in your router,
   Pi-hole or AdGuard Home.
2. Write the `Caddyfile`:

   ```
   primetime.home.arpa {
       tls internal
       reverse_proxy primetime:8080
       header Strict-Transport-Security "max-age=31536000"
   }
   ```

3. Set `PRIMETIME_PUBLIC_URL` to `https://primetime.home.arpa` and run `docker compose up -d`.
4. Copy out the root certificate:

   ```bash
   docker compose cp caddy:/data/caddy/pki/authorities/local/root.crt ./caddy-root.crt
   ```

5. Trust it on each device:
   - **macOS:** add it to Keychain Access, then set *Trust → When using this certificate* to
     *Always Trust*.
   - **iPhone and iPad:** open the file, install it under *Settings → General → VPN & Device
     Management*, then turn it on under *Settings → General → About → Certificate Trust Settings*.
   - **Windows:** *Install Certificate → Local Machine → Trusted Root Certification Authorities*.
   - **Firefox:** *Settings → Privacy & Security → Certificates → View Certificates → Authorities →
     Import*.

Caddy's signing key stays in the `caddy-data` volume. Anything that could use it could pose as any
website to devices that trust this certificate, so back the volume up as carefully as a password.

#### Reachable from the internet

Caddy gets a Let's Encrypt certificate and renews it automatically. Work through
[the checklist](#before-exposing-it-to-the-internet) as well.

1. **Create the admin account first**, with the Option 1 install while PrimeTime is still only
   reachable at home. Caddy can't get a certificate until the ports below are open, and with an
   `https://` public URL the admin account can only be created over HTTPS.
2. Point `primetime.example.com` at your home's **public** IP address. If it changes, use dynamic DNS.
3. Write the `Caddyfile`:

   ```
   primetime.example.com {
       reverse_proxy primetime:8080
       header Strict-Transport-Security "max-age=31536000"
   }
   ```

4. Set `PRIMETIME_PUBLIC_URL` to `https://primetime.example.com` and run `docker compose up -d`.
5. Forward ports 80 and 443 on your router to this machine. Caddy uses port 80 to prove the domain to
   Let's Encrypt and to redirect to HTTPS. Never forward 8080.

Most routers loop `primetime.example.com` back into your network for devices at home. If yours
doesn't, add a local DNS record for it that points at the machine's local address.

### Reaching it from outside your home

PrimeTime serves plain HTTP and is built for your home network. To use it away from home:

- **A VPN** (such as Tailscale or WireGuard) is the safest way. Nothing is exposed to the internet,
  and everything works as it does at home. No changes to PrimeTime are needed.
- **A reverse proxy** that adds HTTPS (Caddy, nginx, Traefik and so on) makes it reachable at an
  address like `https://primetime.example.com`. For a complete Caddy setup in Docker, see
  [HTTPS with Caddy](#reachable-from-the-internet). For other proxies, pick the setup below that
  matches where the proxy runs. Either way, work through
  [the checklist](#before-exposing-it-to-the-internet).

Whichever you choose, **create the admin account first**, while PrimeTime is only reachable at home.

Every proxy setup uses these settings in `.env`:

- `PRIMETIME_PUBLIC_URL`: the HTTPS address, for example `https://primetime.example.com`. Sign-in
  QR codes point here, and sign-in cookies are then only ever sent over HTTPS: signing in at
  `http://<address>:8080` stops working.
- `PRIMETIME_TRUSTED_PROXIES`: the address PrimeTime sees the proxy's connections come from, so it
  believes the proxy's `X-Forwarded-*` headers about the real client and HTTPS. Keep it as narrow as
  you can: any address in it can claim to be any client.
- `PRIMETIME_BIND_ADDRESS`: which of the machine's addresses PrimeTime's port listens on.

Video passes through the proxy too, so make sure it doesn't buffer or time out long responses.

#### Proxy on the same machine

The proxy runs directly on the machine that runs PrimeTime's container. Make PrimeTime's port
answer only the machine itself:

```bash
# .env
PRIMETIME_BIND_ADDRESS=127.0.0.1
PRIMETIME_PUBLIC_URL=https://primetime.example.com
PRIMETIME_TRUSTED_PROXIES=172.18.0.1
```

Docker passes the proxy's connections on from its network's gateway, not from `127.0.0.1`, so
`PRIMETIME_TRUSTED_PROXIES` is that gateway. Find yours after starting PrimeTime once (the network
is named after the folder the compose file is in):

```bash
docker network inspect primetime_default --format '{{(index .IPAM.Config 0).Gateway}}'
```

A Caddyfile for it:

```
primetime.example.com {
    reverse_proxy 127.0.0.1:8080
    header Strict-Transport-Security "max-age=31536000"
}
```

#### Proxy in Docker

The proxy runs in its own container. Put PrimeTime on a network shared only with the proxy, give the
proxy a fixed address there for `PRIMETIME_TRUSTED_PROXIES`, and don't publish PrimeTime's port at
all. [HTTPS with Caddy](#the-compose-file) has a complete compose file that does this. The same
layout works with nginx or Traefik in place of Caddy.

#### Proxy on another machine

The proxy runs on a different machine on your network, say `192.168.1.5`. PrimeTime's port has to
stay open to the network, so it can only be limited by a firewall:

```bash
# .env
PRIMETIME_PUBLIC_URL=https://primetime.example.com
PRIMETIME_TRUSTED_PROXIES=192.168.1.5
```

Only forward the proxy's port (443) on your router, never 8080. To stop other machines at home
from reaching PrimeTime directly, allow only the proxy. Docker's published ports skip `ufw` and
`firewalld` rules, so the rule belongs in Docker's own `DOCKER-USER` chain:

```bash
sudo iptables -I DOCKER-USER -p tcp -m conntrack --ctorigdstport 8080 ! -s 192.168.1.5 -j DROP
```

This lasts until the next reboot; save it with your distribution's tool (such as
`netfilter-persistent save`).

#### Before exposing it to the internet

- **Close the direct port.** The proxy only protects PrimeTime if it's the only way in: use one of
  the setups above, and never forward port 8080 on your router.
- **Finish setup first.** Create the admin account before the server is reachable from outside.
- **Turn on HSTS** at the proxy once HTTPS works (the Caddyfile above does), so browsers never fall
  back to HTTP.
- **Use a long, unique admin password, and turn on [two-factor sign-in](#two-factor-sign-in).**
  For more protection still, keep the web UI behind your VPN or an authentication gateway, and only
  expose what the apps use (`/api/app/v1/`).
- **Keep the proxy's logs private.** Playback addresses in them work as passwords for as long as the
  stream lasts.

Then check from outside your network (for example, from a phone on mobile data):

1. `https://primetime.example.com` loads, and signing in works.
2. `http://<your public IP>:8080` doesn't connect.
3. In the browser's developer tools, the `primetime.auth` cookie is marked `Secure`, `HttpOnly`
   and `SameSite=Strict`.
4. *Settings → Streams* shows your phone's real address, not the proxy's, while you watch something.
   If it shows the proxy's, `PRIMETIME_TRUSTED_PROXIES` doesn't match where the proxy's connections
   come from: the log warns about this once, with the address it saw.

### Useful commands

```bash
docker compose logs -f primetime     # follow the logs
curl http://localhost:8080/health    # health check
docker compose ps                    # running state, including the health check
docker compose down                  # stop and remove the container (data is kept)
docker compose down -v               # stop and delete all PrimeTime data
```

### Building from source

To build the image yourself instead of pulling it:

```bash
git clone https://github.com/pusta/primetime_tv.git
cd primetime_tv
cp .env.example .env
docker compose -f docker-compose.yml -f docker-compose.dev.yml up -d --build
```

## First-time setup

Open `http://<this machine's address>:8080` (or the port you set as `PRIMETIME_HTTP_PORT`).

1. **Create the admin account.** The first visit asks for a setup code, a username and a password.
   The setup code proves you run the server: PrimeTime writes it to its log each time it starts
   until the admin account exists. See it with `docker compose logs primetime` (or
   `docker logs primetime`). The username and password are the PrimeTime admin login, separate
   from your Jellyfin users.
2. **Connect Jellyfin.** This starts a one-time setup. Enter the server URL and choose how PrimeTime
   signs in:
   - **API key** (recommended): in Jellyfin, open *Dashboard → API Keys*, create a key named
     "PrimeTime", and paste it in.
   - **Username and password**: PrimeTime signs in once, keeps the access token Jellyfin returns,
     and doesn't store the password. An administrator account sees each library's folder paths; a
     regular account sees just the libraries it has access to.
3. **Test connection** checks the details without saving them. **Save and continue** checks them
   again and stores them.
4. **Choose your libraries.** Tick the libraries to include and choose **Confirm and scan**. Movie,
   show and mixed libraries can be indexed.
5. **Wait for the first scan.** When it finishes, PrimeTime opens the **Guide** page. If every
   library fails to scan, you can try again or change your selection from the same screen.

Setup only happens once. After that, the connection and libraries are managed under
*Settings → Library*, even if you disconnect Jellyfin later.

## The library index

A scan reads each selected library from Jellyfin and stores its movies, shows and episodes in
PrimeTime's database, ready for building channels. Episodes that Jellyfin knows about but has no
file for are left out, since they can't be played.

Each scan also removes items that are gone from Jellyfin. If a library fails to scan, or Jellyfin
returns fewer items than it reported, PrimeTime keeps what it has for that library and tries again
on the next scan.

**Change libraries** under *Settings → Library* updates your selection. Leaving a library out removes its
items from the index. Connecting a different Jellyfin server, or disconnecting, clears the selection
and the whole index.

## Channels and the Guide

The **Guide** shows what's on each channel, up to 7 days ahead. Choose **Add channel** to add one of
the channels PrimeTime suggests from your library, or choose **Build your own**. Suggestions include
your collections; genres, decades and combinations like 80s Action; themes from Jellyfin's tags, such
as Superhero Movies; favorite directors and stars; family and kids channels; the best rated; short and
long watches; recent arrivals; seasonal channels; networks; and single-show marathons. Each one is
counted against your library with the same rules a channel uses, and ones with too few titles are left
out.

Channels you add from suggestions are numbered from 1000 up, and channels you build yourself from 1,
so your own channels sit at the top of the guide. You can give any channel a different number in its
editor, or renumber them all under *Settings → Channels*: edit the numbers there, or choose **Number
automatically** to number your channels and the suggested ones from start numbers you pick. Channels
made before PrimeTime recorded where they came from are marked "guessed": it counts one as suggested
when its rules match a suggestion. Check those before numbering automatically. To build your own:

- Pick **Movies** or **Shows**.
- **By category** includes everything matching a year range, genres and studios or networks. "Before
  year" isn't included, so from 1980, before 1990 means the 1980s. **More filters** adds age ratings,
  a minimum score, length (a typical episode, for shows), how recently titles were added, themes and
  keywords (Jellyfin's tags, titles and descriptions), and people (directors, creators and lead
  actors). Everything you set has to match. New matching titles join by themselves.
- **Choose titles** plays only the movies or shows you select.
- **Like these titles** starts from a few you choose and adds the ones in your library most like them,
  going by genres, themes, people, era and descriptions. Shared rare details count for more than
  common ones, so two heist films starring the same actor match more closely than two dramas. It all
  runs on the server, with no model to download, and new arrivals join if they fit.
- **From collections** plays whatever is in the Jellyfin collections you select, so you can manage a
  channel's content from Jellyfin. Include **Collections** in your libraries under *Settings → Library*
  to use this. Changes reach the channel after the next library scan. Only items in your selected
  movie and show libraries can play, and a channel plays one type of content, so a collection
  holding both movies and shows contributes just the type you chose.

Programs run back-to-back. Each channel has an **Air order**: by release or air date, oldest first or
newest first, or random. On a channel with several shows, the order applies to all their episodes
together. Everything plays once before any repeat. Items with no known runtime and season 0 specials
are left out.

Each schedule is stored ahead of time, so what's on doesn't move when the library changes. Editing a
channel replaces what hasn't started yet, and whatever is on air finishes first. Changing the air
order starts again from the top of the new order. After a scan, a
channel is rescheduled only if something it was going to play has been removed or one of its
collections changed. Use the pencil next to a channel in the Guide to edit it.

Directors and lead actors are read during the library scan, so run a scan after updating before
building people channels.

Programs in the Guide take their channel's color: a strong tint for what's on now, a light one for the rest.
Under each title is the year (for movies) or episode, the rating and the length. Choose one in the channel builder, or leave it on
Automatic to get a color that suits the channel's genre and stands apart from your other channels.

Channels survive disconnecting and reconnecting the same Jellyfin server. Connecting a different
server removes them, because its items are different.

## Watching

The top of the Guide shows the program you've picked: its poster, channel, times, genre, length, rating
and a short synopsis. It starts on what's on now. **Earlier** goes back up to two hours to see what was on. Click any program in the grid to see its details there, and **Watch Live**
(or click the program again, if it's on now) to tune in. Selecting a channel's name tunes in too.
You join where the schedule says the channel is now, as with live TV. **Start from Beginning** rewinds to the start of the current program and **Back to Live**
returns to the live position. **Info** shows the description, cast and other details Jellyfin has for
the program. When a program ends the channel moves on to whatever's airing next.
Use the pencil next to a channel to edit it.

Jellyfin does all the work on the video. PrimeTime asks it for an HLS stream, and Jellyfin decides what
to transcode and what to pass along as it is, so PrimeTime never needs FFmpeg or a GPU. The stream does
pass through PrimeTime on its way to your browser, which keeps your Jellyfin API key on the server and
means viewers only need to reach PrimeTime. It uses that machine's network bandwidth, not its CPU.

## Streams

*Settings → Streams* shows what's playing right now: the channel and program, who's watching and on
what (a browser or a linked app, and its network address), whether Jellyfin is transcoding it or just
repackaging it (hover over **Transcoding** to see why), the video format, and how much has been sent.
A stream is **Paused** when its player hasn't asked for video for 30 seconds; after 5 minutes it's
let go. **Stop** ends a stream, and the viewer's player says it was stopped instead of tuning in again.

Below that are the last 10 streams that finished, with how long they ran and how they ended. Each
program is its own stream, so watching a channel through several programs adds several entries.

## Two-factor sign-in

Under *Settings → Account*, you can make signing in on the website ask for a six-digit code from an
authenticator app (1Password, Google Authenticator, Microsoft Authenticator and so on) as well as
your password. It works over plain HTTP and with an IP address, so it doesn't depend on how you
reach PrimeTime.

1. Choose **Set up** and enter your password.
2. Scan the QR code with your authenticator app, or type in the key shown under *Can't scan it?*.
3. Enter the code the app shows. Two-factor sign-in is now on, and other browsers are signed out.
4. Save the ten **recovery codes** somewhere safe, such as your password manager. Each one signs you
   in once if you lose your phone, and they aren't shown again. You can make a new set at any time,
   which cancels the old one.

Linked apps aren't affected and stay signed in, but approving a new device needs a website sign-in,
so it's covered too. Each code works only once, and after five wrong codes PrimeTime stops checking
them for five minutes.

## Locked out?

Two commands, run on the server, get you back in. Only someone who can run commands there can use
them, just like reading the setup code from the log. They work while PrimeTime is running.

**Forgot your password:**

```bash
docker compose exec primetime dotnet PrimeTime.Server.dll reset-password
```

It prints your username and a new random password, once, in your terminal only, never in
PrimeTime's log. Sign in with it, then choose your own under *Settings → Account*. As with changing the
password in Settings, every browser is signed out and every app has to be linked again.
Two-factor sign-in stays on if it was.

**Lost your phone and your recovery codes:**

```bash
docker compose exec primetime dotnet PrimeTime.Server.dll reset-2fa
```

It turns two-factor sign-in off and signs out every browser. Sign in with your password, then set it
up again. If you've lost both your password and your second factor, run both commands.

With `docker run`, use `docker exec primetime` in place of `docker compose exec primetime`.

## Apps

The server is ready for the native tvOS, iOS and iPadOS apps; their API is in [docs/app-api.md](docs/app-api.md).
An app signs in by showing a QR code. Scan it, sign in to PrimeTime on your phone, type the last four
letters of the code the app shows, and approve the device. (Typing the whole code at `/#/link` works
too.) Set `PRIMETIME_PUBLIC_URL` so the QR code points at the address your phone can reach. Linked apps can watch but can't change settings. See or remove them under
*Settings → Devices*. An app that isn't used for 90 days is signed out. Changing your password signs
every app out and cancels any link still waiting.

## Scheduled tasks

*Settings → Scheduled Tasks* controls background jobs: the **Library scan**, every 4 hours by
default, and the **Guide schedule**, hourly by default, which keeps channels scheduled a week ahead.
You can change either interval (15 minutes to 30 days), turn automatic runs off, start a run, stop
one, and see the last 10 runs.

The next run is counted from the end of the last one. Saving a shorter interval never starts a scan
straight away. If PrimeTime was stopped when a scan was due, or was restarted partway through one,
it scans again as soon as it's back up.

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
| `PRIMETIME_PUBLIC_URL` | *(empty)* | The address people reach PrimeTime at; QR codes for the apps link here. With `https://`, sign-in only works over HTTPS |

Everything else (admin account, Jellyfin connection) is set in the web UI and stored in the
`primetime-data` Docker volume.

## Health endpoint

`GET /health` needs no login. It returns `200` when the service and its database are working,
and `503` when the database isn't:

```json
{ "status": "healthy", "checks": { "database": "ok" } }
```

The container's Docker `HEALTHCHECK` calls it too.

## How credentials are stored

- **Admin passwords** are hashed with PBKDF2-SHA256 (600,000 iterations, random salt).
- **The Jellyfin API key or access token** is encrypted with ASP.NET Core Data Protection before it
  goes into the database, and it's never sent back to the browser. A Jellyfin password is never
  stored; it's swapped for an access token at sign-in.
- **Credentials stay out of logs.** They travel only in request bodies and the `Authorization`
  header, never in URLs, and PrimeTime doesn't log request bodies or headers.
- The encryption keys live in the same data volume (`/data/keys`). That protects against a leaked
  database file or backup of just the database, not against someone who has the whole volume.
  Treat the volume, and any backup of it, like a secret.
- **Create the admin account straight away.** Until it exists, anyone who can reach the port can
  create it. Docker publishes the port on every network interface, so keep PrimeTime off untrusted
  networks until setup is done.
- Sign-in uses an HTTP-only, `SameSite=Strict` cookie tied to a session on the server, so signing
  out ends it even if someone copied the cookie. Changing your password under *Settings → Account*
  signs out your other devices. The login, setup and password endpoints are rate-limited to 10
  attempts per minute per IP address.
- PrimeTime serves plain HTTP. If you expose it beyond your home network, put it behind a reverse
  proxy that adds HTTPS, and set `PRIMETIME_TRUSTED_PROXIES` to the proxy's IP address or CIDR range
  (comma-separated if there are several). Without it PrimeTime ignores the proxy's `X-Forwarded-*`
  headers, so the sign-in cookie isn't marked `Secure` and everyone shares one login rate limit.
  Only list addresses you control: a listed address can claim to be any client.

## Project layout

```
.
├── .github/workflows/docker.yml  # builds the image and publishes it to ghcr.io
├── docker-compose.yml        # runs the published image; SQLite data lives in a named volume
├── docker-compose.dev.yml    # override that builds the image from this checkout instead
├── Dockerfile                # two-stage .NET build → small ASP.NET runtime image, non-root
├── .env.example              # settings for docker compose
├── server/
│   └── PrimeTime.Server/     # backend API and web management UI
│       ├── Program.cs        # startup: services, auth, middleware, routes
│       ├── Endpoints/        # HTTP routes: /health, auth, /api/jellyfin, /api/libraries, /api/tasks,
│       │                     #   /api/channels, /api/catalog, /api/guide
│       ├── Jellyfin/         # Jellyfin API client and connection logic
│       ├── Library/          # library selection and the scan task
│       ├── Guide/            # channel rules, schedule generator, suggestions
│       ├── Tasks/            # background task runner and scheduler
│       ├── Data/             # SQLite access, schema migrations, stores
│       ├── Security/         # password hashing
│       └── wwwroot/          # management UI (plain HTML, CSS and JS; no build step)
└── apps/
    └── apple/                # future native app for iOS, iPadOS and tvOS (not started)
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

[.github/workflows/docker.yml](.github/workflows/docker.yml) builds the image for `amd64` and
`arm64` and pushes it to GitHub Container Registry:

- every push to `main` publishes `:edge` and `:sha-<commit>`
- a version tag publishes `:1.2.3`, `:1.2` and `:latest`:
  `git tag v1.2.3 && git push origin v1.2.3`
- pull requests build the image to check it, without publishing

The workflow signs in with the repository's built-in `GITHUB_TOKEN`, so no secrets are needed.

## Developing without Docker

With the [.NET 10 SDK](https://dotnet.microsoft.com/download) installed:

```bash
cd server/PrimeTime.Server
dotnet run --urls http://localhost:8080
```

Local runs keep their data in `server/PrimeTime.Server/local-data/` (git-ignored). Set
`PRIMETIME_DATA_DIR` to put it somewhere else.

## License

[MIT](LICENSE)

The web player includes [hls.js](https://github.com/video-dev/hls.js), under the Apache License 2.0
(`server/PrimeTime.Server/wwwroot/vendor/hls.js-LICENSE`).
