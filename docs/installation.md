# Installing PrimeTime TV

[← PrimeTime TV README](../README.md)

PrimeTime TV runs as a single container. The prebuilt image, for `linux/amd64` (most PCs and servers)
and `linux/arm64` (Apple Silicon, Raspberry Pi 4/5 and other ARM boards), is published at:

```
ghcr.io/pusta/primetime_tv
```

You need Docker with Compose (Docker Desktop, OrbStack, or Docker Engine on Linux) and a Jellyfin
server that the machine running PrimeTime TV can reach. PrimeTime TV doesn't transcode, so it needs no GPU
and very little CPU; viewers' video streams pass through it, so give it a decent network connection.

## Option 1: Docker Compose (recommended)

Download the compose file and the example settings into a folder of their own, then start it:

```bash
mkdir primetime && cd primetime
curl -fsSLO https://raw.githubusercontent.com/pusta/primetime_tv/main/docker-compose.yml
curl -fsSL https://raw.githubusercontent.com/pusta/primetime_tv/main/.env.example -o .env
docker compose up -d
```

Open `http://<this machine's address>:8080` and follow [First-time setup](../README.md#first-time-setup). You'll
need the setup code PrimeTime TV writes to its log: `docker compose logs primetime`.

Before you start, or any time after, edit `.env` to change the settings. The ones most worth setting:

- `TZ`: your time zone, for example `America/New_York`, so log times are local. (The guide always
  shows times in each viewer's own time zone.)
- `PRIMETIME_HTTP_PORT`: if something else already uses port 8080.
- `PRIMETIME_PUBLIC_URL`: the address your phone and TV will use to reach PrimeTime TV, for example
  `http://192.168.1.20:8080`. Sign-in QR codes for the apps point here.

Run `docker compose up -d` again after changing `.env`. All settings are listed under
[Configuration](../README.md#configuration).

## Option 2: `docker run`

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

## Option 3: next to Jellyfin in the same compose file

If Jellyfin already runs from a compose file, you can add PrimeTime TV to it. Both containers then share
a network, and PrimeTime TV reaches Jellyfin by its service name:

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

## Which Jellyfin URL to use

PrimeTime TV connects to Jellyfin from inside its container, so `localhost` means the container, not
your computer.

| Jellyfin runs…                         | Use                                       |
| -------------------------------------- | ----------------------------------------- |
| on the same computer, outside Docker   | `http://host.docker.internal:8096`        |
| in Docker, in the same compose project | `http://jellyfin:8096` (its service name) |
| on another machine on your network     | `http://192.168.x.x:8096` or its hostname |

If Jellyfin uses a base URL (for example `/jellyfin`), include it.

## Choosing a version

`PRIMETIME_IMAGE_TAG` in `.env` (or the tag after `:` in the image name) picks what you run:

| Image tag               | What it is                                                     |
| ----------------------- | -------------------------------------------------------------- |
| `latest`                | the newest release (default)                                   |
| `1.0.0`                 | one specific release                                           |
| `1.0`                   | the newest patch of 1.0 (bug fixes only)                       |
| `1`                     | the newest 1.x release                                         |
| `edge`                  | the newest build of the `main` branch; may be unstable         |

Pin a version such as `1.0` or `1` if you'd rather update on your own schedule.

## Updating

```bash
docker compose pull
docker compose up -d
```

With `docker run`, pull the new image, then remove the container and run the same command again.
Your data lives in the `primetime-data` volume, so it carries over. Database changes are applied
automatically when the new version starts. Moving back to an older version after that isn't
supported, so back up first.

## Backing up and restoring

Everything PrimeTime TV keeps (admin account, Jellyfin connection, channels, schedules and the
keys that encrypt the Jellyfin credentials) is in the `/data` volume. To back it up from the folder
with your compose file:

```bash
docker compose stop
docker run --rm --volumes-from primetime -v "$PWD":/backup alpine \
  tar czf /backup/primetime-data.tgz -C /data .
docker compose start
```

To restore, stop PrimeTime TV, unpack the archive into the volume, and start it again:

```bash
docker compose stop
docker run --rm --volumes-from primetime -v "$PWD":/backup alpine \
  sh -c 'rm -rf /data/* && tar xzf /backup/primetime-data.tgz -C /data'
docker compose start
```

The backup holds the encryption keys alongside the database, so store it as carefully as a password.

## Useful commands

```bash
docker compose logs -f primetime     # follow the logs
curl http://localhost:8080/health    # health check
docker compose ps                    # running state, including the health check
docker compose down                  # stop and remove the container (data is kept)
docker compose down -v               # stop and delete all PrimeTime TV data
```

## Health endpoint

`GET /health` needs no login. It returns `200` when the service and its database are working,
and `503` when the database isn't:

```json
{ "status": "healthy", "checks": { "database": "ok" } }
```

The container's Docker `HEALTHCHECK` calls it too.
