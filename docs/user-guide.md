# Using PrimeTime TV

[← PrimeTime TV README](../README.md)

- [The library index](#the-library-index)
- [Channels and the Guide](#channels-and-the-guide)
- [Watching](#watching)
- [Streams](#streams)
- [Apps and devices](#apps-and-devices)
- [Scheduled tasks](#scheduled-tasks)

## The library index

A scan reads each selected library from Jellyfin and stores its movies, shows and episodes in
PrimeTime TV's database, ready for building channels. Episodes that Jellyfin knows about but has no
file for are left out, since they can't be played.

Each scan also removes items that are gone from Jellyfin. If a library fails to scan, or Jellyfin
returns fewer items than it reported, PrimeTime TV keeps what it has for that library and tries again
on the next scan.

**Change libraries** under *Settings → Library* updates your selection. Leaving a library out removes its
items from the index. Connecting a different Jellyfin server, or disconnecting, clears the selection
and the whole index.

## Channels and the Guide

The **Guide** shows what's on each channel, up to 7 days ahead. Choose **Add channel** to add one of
the channels PrimeTime TV suggests from your library, or choose **Build your own**. Suggestions include
your collections; genres, decades and combinations like 80s Action; themes from Jellyfin's tags, such
as Superhero Movies; favorite directors and stars; family and kids channels; the best rated; short and
long watches; recent arrivals; seasonal channels; networks; and single-show marathons. Each one is
counted against your library with the same rules a channel uses, and ones with too few titles are left
out.

Channels you add from suggestions are numbered from 1000 up, and channels you build yourself from 1,
so your own channels sit at the top of the guide. You can give any channel a different number in its
editor, or renumber them all under *Settings → Channels*: edit the numbers there, or choose **Number
automatically** to number your channels and the suggested ones from start numbers you pick. Channels
made before PrimeTime TV recorded where they came from are marked "guessed": it counts one as suggested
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

Jellyfin does all the work on the video. PrimeTime TV asks it for an HLS stream, and Jellyfin decides what
to transcode and what to pass along as it is, so PrimeTime TV never needs FFmpeg or a GPU. The stream does
pass through PrimeTime TV on its way to your browser, which keeps your Jellyfin API key on the server and
means viewers only need to reach PrimeTime TV. It uses that machine's network bandwidth, not its CPU.

## Streams

*Settings → Streams* shows what's playing right now: the channel and program, who's watching and on
what (a browser or a linked app, and its network address), whether Jellyfin is transcoding it or just
repackaging it (hover over **Transcoding** to see why), the video format, and how much has been sent.
A stream is **Paused** when no video has been sent to its player for 30 seconds; after 5 minutes it's
let go. **Stop** ends a stream, and the viewer's player says it was stopped instead of tuning in again.

Below that are the last 10 streams that finished, with how long they ran and how they ended. Each
program is its own stream, so watching a channel through several programs adds several entries.

## Apps and devices

The PrimeTime TV apps for Apple TV, iPhone and iPad sign in by showing a QR code:

1. Scan the QR code with your phone, and sign in to PrimeTime TV if asked.
2. Type the last four letters of the code the app shows, and approve the device. (Typing the whole
   code at `/#/link` works too.)

Set `PRIMETIME_PUBLIC_URL` so the QR code points at an address your phone can reach.

Linked apps can watch but can't change settings. See or remove them under *Settings → Devices*. An app
that isn't used for 90 days is signed out, and changing your password signs every app out and cancels
any link still waiting. The API the apps use is described in [app-api.md](app-api.md).

## Scheduled tasks

*Settings → Scheduled Tasks* controls background jobs: the **Library scan**, every 4 hours by
default, and the **Guide schedule**, hourly by default, which keeps channels scheduled a week ahead.
You can change either interval (15 minutes to 30 days), turn automatic runs off, start a run, stop
one, and see the last 10 runs.

The next run is counted from the end of the last one. Saving a shorter interval never starts a scan
straight away. If PrimeTime TV was stopped when a scan was due, or was restarted partway through one,
it scans again as soon as it's back up.
