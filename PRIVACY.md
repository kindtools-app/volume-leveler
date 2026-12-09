# Kindtools Volume Leveler – Privacy Policy

Last updated: 9 December 2026

Kindtools Volume Leveler is a small Windows utility by Kindtools. It does not collect, store or send any personal data.
There are no accounts, no ads, no analytics and no telemetry.

## What stays on your computer

- **Settings** (target loudness and other leveling options, per-app volume and leveling choices, excluded apps, theme,
  language) are saved in a `settings.json` file. Per-app choices are stored under the path of the app's program file
  (for example `C:\Program Files\…\app.exe`).
- **A volume journal** (`volume-journal.json`): the volume each app had before the leveler changed it, so it can be
  put back after a crash or power loss. It is emptied when the app exits normally.
- **A log file** (`log.txt`) with technical messages, used only to diagnose problems. It may contain the names of
  your audio devices and apps. It is never sent anywhere. You can open it from Settings.

All three files are kept in the same folder:

- portable version (a `Data` folder next to `VolumeLeveler.exe`, as in the portable zip): that folder;
- otherwise: `%LOCALAPPDATA%\VolumeLeveler` (Microsoft Store version: the app's own data folder managed by Windows).

**Start with Windows**, when you turn it on, adds a value in
`HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run` (Microsoft Store version: a startup task you can
also manage in Task Manager → Startup apps).

To level volume, the app reads the loudness of each app's audio from Windows and changes that app's volume in the
Windows mixer. The audio itself is never recorded, saved or sent: only a loudness number is computed, in memory.

## Sharing with other Kindtools apps (on this computer only)

So that Kindtools Quick Pair can show your apps and their leveling, Volume Leveler answers on a local named pipe
(`Kindtools.VolumeLeveler.v1.<session>`). It is not a network connection: Windows lets only programs running under
your own account, in your own Windows session, connect to it, and refuses connections from the network. What it
shares is what you see in the Leveler's list: the output device name, and for each app its name, an id (the path of
its program file), whether it is playing, leveled or muted, its volume and the current leveling in whole dB. No audio
and no meter readings. Nothing can be changed through it. You can turn it off in Settings → "Show my apps in other
Kindtools apps".

## The only internet connection: update check

The version downloaded from GitHub (exe and portable zip) checks for a newer version **once a day**. It sends one
anonymous request to the GitHub API (`api.github.com/repos/kindtools-app/volume-leveler/releases/latest`) and reads
the version number of the latest release. The request contains nothing about you, your apps or your devices; like any
web request, GitHub sees your IP address and the app's name and version (for example `VolumeLeveler/1.0.0`). GitHub's
handling of this is described in the
[GitHub Privacy Statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

If a newer version exists, the app shows a notice. Nothing is downloaded or installed until you click **Install and
restart**. Then the app downloads the new exe and its checksum file (`SHA256SUMS.txt`) from the app's own release on
GitHub, again as anonymous requests, checks that the exe is exactly the published file (SHA-256) before replacing
itself, and restarts. You can also download the new version yourself from the release page.

You can turn the check off in **Settings → General → Check for updates automatically**. The Microsoft Store version
does not check at all: the Store updates it.

## Links

Links in the app (Ko-fi, GitHub, the Kindtools website) open in your web browser. What those sites collect is covered
by their own privacy policies.

## Children

The app collects no data from anyone, including children.

## Changes and contact

Changes to this policy are published with new versions of the app and on GitHub. Questions:
<https://github.com/kindtools-app/volume-leveler/issues>.
