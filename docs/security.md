# Security

[← PrimeTime TV README](../README.md)

## Two-factor sign-in

Under *Settings → Account*, you can make signing in on the website ask for a six-digit code from an
authenticator app (1Password, Google Authenticator, Microsoft Authenticator and so on) as well as
your password. It works over plain HTTP and with an IP address, so it doesn't depend on how you
reach PrimeTime TV.

1. Choose **Set up** and enter your password.
2. Scan the QR code with your authenticator app, or type in the key shown under *Can't scan it?*.
3. Enter the code the app shows. Two-factor sign-in is now on, and other browsers are signed out.
4. Save the ten **recovery codes** somewhere safe, such as your password manager. Each one signs you
   in once if you lose your phone, and they aren't shown again. You can make a new set at any time,
   which cancels the old one.

Linked apps aren't affected and stay signed in, but approving a new device needs a website sign-in,
so it's covered too. Each code works only once, and after five wrong codes PrimeTime TV stops checking
them for five minutes.

## Locked out?

Two commands, run on the server, get you back in. Only someone who can run commands there can use
them, just like reading the setup code from the log. They work while PrimeTime TV is running.

**Forgot your password:**

```bash
docker compose exec primetime dotnet PrimeTime.Server.dll reset-password
```

It prints your username and a new random password, once, in your terminal only, never in
PrimeTime TV's log. Sign in with it, then choose your own under *Settings → Account*. As with changing the
password in Settings, every browser is signed out and every app has to be linked again.
Two-factor sign-in stays on if it was.

**Lost your phone and your recovery codes:**

```bash
docker compose exec primetime dotnet PrimeTime.Server.dll reset-2fa
```

It turns two-factor sign-in off and signs out every browser. Sign in with your password, then set it
up again. If you've lost both your password and your second factor, run both commands.

With `docker run`, use `docker exec primetime` in place of `docker compose exec primetime`.

## How credentials are stored

- **Admin passwords** are hashed with PBKDF2-SHA256 (600,000 iterations, random salt).
- **The Jellyfin API key or access token** is encrypted with ASP.NET Core Data Protection before it
  goes into the database, and it's never sent back to the browser. A Jellyfin password is never
  stored; it's swapped for an access token at sign-in.
- **Credentials stay out of logs.** They travel only in request bodies and the `Authorization`
  header, never in URLs, and PrimeTime TV doesn't log request bodies or headers.
- The encryption keys live in the same data volume (`/data/keys`). That protects against a leaked
  database file or backup of just the database, not against someone who has the whole volume.
  Treat the volume, and any backup of it, like a secret.
- **Creating the admin account needs the setup code** from PrimeTime TV's log, so someone who reaches a
  new server before you can't claim it. Still, create the account straight away.
- Sign-in uses an HTTP-only, `SameSite=Strict` cookie tied to a session on the server, so signing
  out ends it even if someone copied the cookie. Changing your password under *Settings → Account*
  signs out your other devices. The login, setup and password endpoints are rate-limited to 10
  attempts per minute per IP address.
- **Two-factor sign-in secrets** are encrypted the same way as the Jellyfin token, and recovery codes
  are stored only as hashes.
- PrimeTime TV serves plain HTTP. If you expose it beyond your home network, put it behind a reverse
  proxy that adds HTTPS (see [HTTPS and remote access](remote-access.md)), and set `PRIMETIME_TRUSTED_PROXIES` to the proxy's IP address or CIDR range
  (comma-separated if there are several). Without it PrimeTime TV ignores the proxy's `X-Forwarded-*`
  headers, so the sign-in cookie isn't marked `Secure` and everyone shares one login rate limit.
  Only list addresses you control: a listed address can claim to be any client.
