# PrimeTime TV for Apple platforms

The PrimeTime TV apps for **Apple TV, iPhone and iPad** are written in Swift (SwiftUI, with AVKit and
mpv for playback) and developed in their own repository.

They talk only to the PrimeTime TV server's API, described in [docs/app-api.md](../../docs/app-api.md),
and never need Jellyfin credentials of their own. An app signs in by showing a QR code that the admin
approves on the website.

The apps are meant for the App Store, which is one reason the project is MIT-licensed.
