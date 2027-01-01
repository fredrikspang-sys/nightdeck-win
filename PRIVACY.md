# Nightdeck for Windows privacy policy

This policy applies to Nightdeck for Windows, published by [fredrikspang-sys](https://github.com/fredrikspang-sys). Last updated: 1 January 2027.

Nightdeck controls BluOS players and plays music through them. It does not require a Nightdeck account and does not send telemetry or usage data to the developer. Nightdeck never stores passwords.

## Data stored on your computer

Nightdeck saves settings in `%AppData%\Nightdeck\config`, unless you change this location with the `NIGHTDECK_CONFIG` environment variable. These settings include player addresses and ports, manually added players, discovery and playback preferences, and window layout. Settings remain there until you delete the file. Uninstalling Nightdeck does not remove this settings file.

The queue of local music files and the cover art cache are kept in memory and are cleared when the application closes.

## Communication with BluOS players

Nightdeck discovers players on your local network and communicates with the selected player over unencrypted HTTP. It sends playback commands and search queries and receives information such as the music library, playlists, playback status, and track details.

When you play local music, Nightdeck makes the current audio file available over HTTP on your computer so that the BluOS player can download it. The file name is included in the address sent to the player.

## Network-share credentials

Nightdeck does not store network-share passwords. It does not write them to its settings file, to disk, or to the Windows Credential Manager.

When you add a network share to the player's music library, you enter the share path, username, and password once. Nightdeck keeps them in memory only while the add-share panel is open, sends them to the selected BluOS player, and clears them when the panel closes. They are never logged or included in error messages. The BluOS player stores the credentials itself so that it can reconnect to the share. Nightdeck cannot read them back.

The BluOS player accepts these credentials only over unencrypted HTTP, so they cross your local network in plain text when you add the share. Add shares only on a network you trust.

## External services

Nightdeck may download cover art directly from an external HTTPS server at an address provided by the player. That server receives the image request and your computer's IP address.

When you sign in to a streaming service, Nightdeck opens the relevant sign-in page in your browser. Nightdeck never sees or stores your streaming-service passwords. If the .NET 9 Desktop Runtime is missing, the installer may use Windows Package Manager or download the runtime from Microsoft. GitHub hosts the project's downloads and issue tracker.

BluOS, streaming services, artwork servers, Microsoft, and GitHub handle data according to their own privacy policies.

## Contact

You can contact the developer through the [Nightdeck for Windows issue tracker](https://github.com/fredrikspang-sys/nightdeck-win/issues). Issues are public, so do not post passwords or other private information there.
