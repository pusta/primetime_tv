# HTTPS and remote access

[← PrimeTime TV README](../README.md)

PrimeTime TV serves plain HTTP and is built for your home network. To use it away from home:

- **A VPN** (such as Tailscale or WireGuard) is the safest way. Nothing is exposed to the internet,
  and everything works as it does at home. No changes to PrimeTime TV are needed.
- **A reverse proxy** that adds HTTPS (Caddy, nginx, Traefik and so on) makes it reachable at an
  address like `https://primetime.example.com`. [HTTPS with Caddy](#https-with-caddy) below is a complete setup in Docker. For other proxies,
  see [Other reverse proxies](#other-reverse-proxies). Either way, work through
  [the checklist](#before-exposing-it-to-the-internet).

Whichever you choose, **create the admin account first**, while PrimeTime TV is only reachable at home.

## HTTPS with Caddy

For HTTPS, run [Caddy](https://caddyserver.com) in front of PrimeTime TV. Caddy
gets and renews the certificate, and passes requests on to PrimeTime TV over a private Docker network.
There are three ways to set it up:

| Setup | Reachable from | Certificate | Apple TV app |
| --- | --- | --- | --- |
| [Home only, with your own domain](#home-only-with-your-own-domain) | Your network (and VPN) | Let's Encrypt, using a DNS challenge; no ports opened | Works |
| [Home only, without a domain](#home-only-without-a-domain) | Your network (and VPN) | Caddy's own; each device must trust it | Doesn't work |
| [Reachable from the internet](#reachable-from-the-internet) | Anywhere | Let's Encrypt | Works |

### The compose file

All three use this `docker-compose.yml` in place of the one from [the standard install](installation.md#option-1-docker-compose-recommended). It runs Caddy and
PrimeTime TV together, and doesn't publish PrimeTime TV's port, so Caddy is the only way in. Keep it in
the same folder and the existing `primetime-data` volume carries over. It sets PrimeTime TV's options
directly, so `.env` no longer applies.

```yaml
services:
  primetime:
    image: ghcr.io/pusta/primetime_tv:latest
    container_name: primetime
    restart: unless-stopped
    # No ports: only Caddy can reach PrimeTime TV.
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
- `PRIMETIME_TRUSTED_PROXIES` is Caddy's fixed address on the `proxy` network, so PrimeTime TV trusts
  its `X-Forwarded-*` headers about the real client and HTTPS, and no other container's.
- If Jellyfin is in the same compose file ([Option 3](installation.md#option-3-next-to-jellyfin-in-the-same-compose-file)), keep it off the `proxy` network.

Then add a `Caddyfile` next to the compose file, as one of the setups below describes.

### Home only, with your own domain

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

### Home only, without a domain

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

### Reachable from the internet

Caddy gets a Let's Encrypt certificate and renews it automatically. Work through
[the checklist](#before-exposing-it-to-the-internet) as well.

1. **Create the admin account first**, with [the standard install](installation.md#option-1-docker-compose-recommended) while PrimeTime TV is still only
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

## Other reverse proxies

Every proxy setup uses these settings in `.env`:

- `PRIMETIME_PUBLIC_URL`: the HTTPS address, for example `https://primetime.example.com`. Sign-in
  QR codes point here, and sign-in cookies are then only ever sent over HTTPS: signing in at
  `http://<address>:8080` stops working.
- `PRIMETIME_TRUSTED_PROXIES`: the address PrimeTime TV sees the proxy's connections come from, so it
  believes the proxy's `X-Forwarded-*` headers about the real client and HTTPS. Keep it as narrow as
  you can: any address in it can claim to be any client.
- `PRIMETIME_BIND_ADDRESS`: which of the machine's addresses PrimeTime TV's port listens on.

Video passes through the proxy too, so make sure it doesn't buffer or time out long responses.

### Proxy on the same machine

The proxy runs directly on the machine that runs PrimeTime TV's container. Make PrimeTime TV's port
answer only the machine itself:

```bash
# .env
PRIMETIME_BIND_ADDRESS=127.0.0.1
PRIMETIME_PUBLIC_URL=https://primetime.example.com
PRIMETIME_TRUSTED_PROXIES=172.18.0.1
```

Docker passes the proxy's connections on from its network's gateway, not from `127.0.0.1`, so
`PRIMETIME_TRUSTED_PROXIES` is that gateway. Find yours after starting PrimeTime TV once (the network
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

### Proxy in Docker

The proxy runs in its own container. Put PrimeTime TV on a network shared only with the proxy, give the
proxy a fixed address there for `PRIMETIME_TRUSTED_PROXIES`, and don't publish PrimeTime TV's port at
all. [HTTPS with Caddy](#the-compose-file) has a complete compose file that does this. The same
layout works with nginx or Traefik in place of Caddy.

### Proxy on another machine

The proxy runs on a different machine on your network, say `192.168.1.5`. PrimeTime TV's port has to
stay open to the network, so it can only be limited by a firewall:

```bash
# .env
PRIMETIME_PUBLIC_URL=https://primetime.example.com
PRIMETIME_TRUSTED_PROXIES=192.168.1.5
```

Only forward the proxy's port (443) on your router, never 8080. To stop other machines at home
from reaching PrimeTime TV directly, allow only the proxy. Docker's published ports skip `ufw` and
`firewalld` rules, so the rule belongs in Docker's own `DOCKER-USER` chain:

```bash
sudo iptables -I DOCKER-USER -p tcp -m conntrack --ctorigdstport 8080 ! -s 192.168.1.5 -j DROP
```

This lasts until the next reboot; save it with your distribution's tool (such as
`netfilter-persistent save`).

## Before exposing it to the internet


- **Close the direct port.** The proxy only protects PrimeTime TV if it's the only way in: use one of
  the setups above, and never forward port 8080 on your router.
- **Finish setup first.** Create the admin account before the server is reachable from outside.
- **Turn on HSTS** at the proxy once HTTPS works (the Caddyfile above does), so browsers never fall
  back to HTTP.
- **Use a long, unique admin password, and turn on [two-factor sign-in](security.md#two-factor-sign-in).**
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
