# PrimeTime TV app API (v1)

For the tvOS, iOS and iPadOS apps. Every route is under `/api/app/v1`, on the server URL the user
enters. Times are Unix seconds. Errors are JSON with an `error` code.

## Checking a server

`GET /server` needs no sign-in:

```json
{ "name": "PrimeTime TV", "apiVersion": 1, "ready": true, "publicUrl": "https://primetime.example.com" }
```

`ready` is false until the admin has finished setup on the website. Until then, `POST /device/start` returns
`409 server_not_set_up`. `publicUrl` is the address the admin set in `PRIMETIME_PUBLIC_URL`, or `null`.

## Signing in with a QR code

1. `POST /device/start` with `{ "deviceName": "Living Room TV", "platform": "tvOS" }`:

   ```json
   {
     "deviceCode": "<secret, keep private>",
     "userCode": "BCDF-GHJK",
     "verificationUri": "http://server:8080/#/link",
     "verificationUriComplete": "http://server:8080/#/link?code=BCDF",
     "expiresIn": 600,
     "interval": 5
   }
   ```

2. Show `verificationUriComplete` as a QR code, and **always show `userCode` next to it**. Also show
   `verificationUri` for anyone who'd rather type the code. The URLs use the server's `publicUrl`, or if
   that isn't set, the address the app connected with.
3. The user scans it and signs in on the website if needed. The QR code's link carries only the first
   half of the code, so to approve the device they type the other half from the app's screen. This
   proves the person approving can see the device, so a link someone else sends them can't be approved
   with a click. Typing the whole code at `verificationUri` approves it in one step.
4. Every `interval` seconds, `POST /device/token` with `{ "deviceCode": "..." }`. A `400` has one of:

   | `error`                 | Meaning                                         |
   | ----------------------- | ----------------------------------------------- |
   | `authorization_pending` | Not approved yet; keep checking                 |
   | `slow_down`             | Checked too soon; wait longer before the next   |
   | `access_denied`         | The user cancelled; stop                        |
   | `expired_token`         | Took over 10 minutes; start again               |
   | `invalid_grant`         | Unknown or already-used code, or the admin changed their password before the app collected its token; start again |

   Success returns `{ "accessToken": "ptd_...", "tokenType": "Bearer" }`, once only. Store it in the Keychain.

Send `Authorization: Bearer <token>` on the routes below. A `401` means the token is no longer valid:
the device was removed under *Settings → Devices*, the admin changed their password, or the app wasn't
used for 90 days. Go back to step 1. A token in regular use doesn't expire.

App tokens can only watch. They can't reach the admin API, and web sign-in cookies don't work here.

## Routes that need a token

| Route                              | Purpose                                             |
| ---------------------------------- | --------------------------------------------------- |
| `GET /me`                          | `deviceId` and `deviceName`; a quick token check    |
| `POST /signout`                    | Revokes this device's token                         |
| `GET /channels`                    | Channels: `id`, `number`, `name`, `color`           |
| `GET /guide?from=&to=`             | Programs per channel, for up to 48 hours            |
| `GET /channels/{id}/programs/{start}` | One guide program's details; see below          |
| `GET /images/{itemId}`             | A movie's or show's poster; see below               |
| `POST /channels/{id}/play`         | Tune in; see below                                  |
| `GET /play/{playId}/info`          | Description, cast and other details                 |

Each guide program has `type`, `title`, `subtitle`, `start` and `end`, plus `season`, `episode`,
`episodeTitle` and `officialRating` from the server's index, so a guide can show them without asking
for each program's details. For an episode, `title` is the show and the rating is the show's. Movies
have no `season`, `episode` or `episodeTitle`, and anything the index doesn't know is `null`.

`color` is a hex string such as `#3d9be9`. Channels don't have logos; earlier servers sent a
`logoUrl`, which is no longer included.

## Program details

`GET /channels/{id}/programs/{start}`, where `start` is a program's `start` from the guide, describes
that program from the server's own index, without asking Jellyfin, so it's quick enough to call for
whichever program has focus:

```json
{
  "type": "episode",
  "title": "Pokémon",
  "subtitle": "S9 E10 · The Green Guardian",
  "start": 1794171000,
  "end": 1794172260,
  "season": 9,
  "episode": 10,
  "episodeTitle": "The Green Guardian",
  "year": 2005,
  "officialRating": "TV-Y7",
  "communityRating": 7.4,
  "overview": "On their way to the Battle Pike, Ash and his friends…",
  "genres": ["Adventure", "Animation"],
  "imageUrl": "/api/app/v1/images/5f2c…"
}
```

For an episode, `title` is the show, `year` is when the episode aired (or the show's year), and the
rating and genres are the show's. An episode with no overview of its own gets the show's. Movies have
no `season`, `episode` or `episodeTitle`. Anything the index doesn't know is `null`, and `genres` is
empty. `404 not_found` means nothing on that channel starts at that time, often because the schedule
moved on; ask the guide again.

`imageUrl` is the poster to show with the program: the movie's own, or for an episode, its show's.
It's relative to the server and needs the device token, like any other route. `GET /images/{itemId}`
relays the image from Jellyfin, at most 720 pixels tall, and may be cached for a day. It's `404` for
an item the index doesn't have or one with no poster, and `502` when Jellyfin can't be reached.

## Playing a channel

`POST /channels/{id}/play` with a `player`:

- **`"auto"`** (recommended): the server looks at the program's video. HDR10, HDR10+, HLG and Dolby
  Vision in HEVC get a `native` stream, and everything else an `mpv` stream, including HDR in AV1 or
  VP9, which Apple's player would need converted. The response says which.
- **`"mpv"`**: for mpv, which decodes nearly anything.
- **`"native"`** (the default): for `AVPlayer`. HEVC and H.264 are copied untouched into
  fragmented-MP4 HLS, which is how Apple devices play HDR and Dolby Vision. Anything else Apple can't
  decode is transcoded to H.264. Dolby Vision profile 7 isn't in the list Jellyfin is given; recent
  Jellyfin versions send its HDR10 base layer, and with older ones the stream may not play, so an app
  should fall back to `"mpv"` if a `native` stream fails to start.

Add `"audioStreamIndex"` to choose the audio for a `native` stream, which carries only one. Use an
`index` from `audioTracks`.

Add `"programStart"` to play an earlier program on the channel instead of what's on now, so a viewer who
started over can keep watching from the start of each program. It's the exact `start` (Unix seconds) of a
program from the guide, and the program must have started within the last 24 hours. Without it, `play`
starts what's on now.

```json
{ "player": "auto", "programStart": 1794169440 }
```

```json
{
  "playId": "...",
  "player": "native",
  "hlsUrl": "/api/app/v1/play/.../master.m3u8",
  "directUrl": null,
  "video": { "codec": "hevc", "range": "DOVIWithHDR10", "width": 3840, "height": 2160 },
  "audioStreamIndex": 1,
  "audioTracks": [
    { "index": 1, "language": "eng", "title": null, "displayTitle": "English - TrueHD - 7.1",
      "codec": "truehd", "channels": 8, "isDefault": true }
  ],
  "now": 1794171000,
  "offsetSeconds": 1560,
  "channel": { "id": 1, "number": 1, "name": "Movies", "color": "#3d9be9" },
  "program": { "type": "movie", "title": "...", "subtitle": "1997", "start": 1794169440, "end": 1794174840 }
}
```

`video.range` is Jellyfin's name for it, such as `SDR`, `HDR10`, `HLG`, `DOVI` or `DOVIWithHDR10`.
`audioTracks` lists every audio stream in the file; Jellyfin transcodes one the player can't decode,
such as TrueHD or DTS, to E-AC-3.

`409 nothing_on_air` means nothing is scheduled right now (only without `programStart`).
`404 program_not_found` means no program on the channel starts at `programStart`. `400 invalid_program`
means `programStart` is in the future, more than 24 hours ago, or not a positive number.
`502 jellyfin_error` includes a `message`.
`400 invalid_player` means the server doesn't know that player. A server from before `"auto"` answers
that way, so an app can fall back to `"mpv"`.

The stream URLs are relative to the server and need no token, because the long random ID is the
credential. Treat them as secrets, and don't log them.

Which URL to use:

- **`hlsUrl`**: Jellyfin's HLS stream. Jellyfin passes along what the player can decode and transcodes
  the rest. A `native` stream lists the file's text subtitles as HLS subtitle tracks, with none chosen.
- **`directUrl`**: the original file, with byte-range seeking and no Jellyfin transcoding at all. Only
  for `mpv` streams, and null otherwise. Try this first with mpv and fall back to `hlsUrl`.

**Join live:** start at `offsetSeconds` (with mpv, `--start=<offset>`; with `AVPlayer`, seek there once the item is ready). Compute the offset again from
`now` if there's a delay before playback begins. For a program asked for with `programStart`,
`offsetSeconds` is still `now - program.start`, so it can be longer than the program itself; start those
at `0` instead.

**Start from Beginning:** seek to `0`. **Back to Live:** seek to `now - program.start`, adjusted for the
time since you tuned in.

**Keep watching:** when a program the viewer started over ends, call `play` with `programStart` set to the
finished program's `end`. Programs on a channel are back to back, so that's the next program's `start`.
Start that stream at `0` too. Check that `program.start` in the response is the one you asked for: a
server from before `programStart` ignores it and plays what's on now, so join live instead.

**Next program:** when the program's `end` passes, stop and call `play` again. Each program has its own
`playId`, so don't reuse an old one.

**Stop:** `DELETE /play/{playId}` with the app's token when leaving, so Jellyfin stops encoding. Only the
app that started a stream can stop it; for another app's `playId` the call does nothing. The server still
accepts a stop with no token for now, but a later release will answer it with `401`.

**When a stream ends by itself:** its URLs return `404`, and video that is still downloading is cut off. That
happens when:

- no video has been sent for 5 minutes, such as during a long pause;
- it runs well past its program: one program length after the program's `end`, and at least an hour. For
  a stream started with `programStart`, that counts from the later of the program's `end` and when the
  stream started plus the program's length;
- its app is unlinked or signs out, or the admin changes the password (which also unlinks every app).

After a pause or time-shift, call `play` again to join what's on now. If `play` then answers `401`, the
app was unlinked: sign it out.

Only the app that started a stream can use its `info` route; another app gets `404`. The stream's media
URLs work without a token, but only for streams an app started, not the website's.

**Stopped by an admin:** an admin can stop any stream under *Settings → Streams*. Its URLs then return
`410 Gone` with `{"error": "stopped_by_admin"}` for an hour. Show a message and wait for the viewer to
choose a channel again, rather than calling `play` on your own.

## App Transport Security

A home PrimeTime TV server usually runs on plain HTTP, so the app needs `NSAllowsLocalNetworking` for
LAN addresses, plus the Local Network usage description on iOS and iPadOS.
