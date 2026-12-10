# Kindtools Volume Leveler

A free, modern Windows 10/11 app that **automatically levels the volume of each application**, so one app is never much louder or quieter than another. It also gives you a per-app mixer with live meters.

Free, no ads, no tracking. By [Kindtools](https://kindtools-app.github.io) · [Support on Ko-fi](https://ko-fi.com/kindtools) · [Report a problem](https://github.com/kindtools-app/volume-leveler/issues)

| Dark | Light |
|---|---|
| ![Main window, dark theme](docs/main-dark.png) | ![Main window, light theme](docs/main-light.png) |

| Settings | About |
|---|---|
| ![Settings](docs/settings-dark.png) | ![About window](docs/about-light.png) |

## Features

- **Automatic leveling per app.** Music, videos, games and calls are steered toward one target loudness.
- **Voice chat mode.** Faster leveling for Teams, Discord, Zoom, Slack and similar apps, to even out loud and quiet speakers. Turned on automatically for well-known call apps.
- **Per-app mixer.** App icon and name, live level meter, volume slider, mute, and a leveling on/off switch for each app.
- **Per-app rules.** Leveling on/off, voice mode, a custom target, or excluding an app. Rules are remembered by executable path.
- **Your volumes are always given back.** They are restored when you turn leveling off, when an app stops playing, when you exit, and even after a crash (see below).
- **Device picker.** Follow the Windows default output device or pick one. Default-device changes and unplugged devices are handled.
- **Pause / Resume.** One button pauses leveling until you resume it (also across restarts); meanwhile apps play at your own volumes and an amber "Leveling paused" bar shows it. Middle-click the tray icon does the same.
- **Soft volume sound.** A short, quiet sound after you let go of an app's volume slider, at the volume you just set (Settings → General; original sound made by `tools/make-sound.py`).
- **Runs in the background.** Tray icon (a "V") with an accent dot while leveling runs, faded with an amber pause badge while paused. Its right-click menu: open, settings, pause/resume leveling, start with Windows, the Windows volume mixer, Ko-fi, About and Exit.
- **Theme:** follows Windows light/dark and the accent color, or pick light or dark in Settings.
- **Languages:** English, Polish, German, French, Spanish and Italian. The Windows display language is used by default; Settings → Language switches immediately.
- **About window** (tray menu → *About*, or Settings → About): version and edition, update check, Ko-fi, license and privacy policy (both readable offline).
- **Where settings live** (`settings.json`, the crash journal `volume-journal.json` and the log `log.txt`):
  - portable: the `Data` folder next to `VolumeLeveler.exe`, when that folder exists and can be written (the portable zip includes it; create an empty `Data` folder to make the plain exe portable). The first portable start copies existing settings from `%LOCALAPPDATA%\VolumeLeveler` (nothing is deleted);
  - exe in a read-only folder (e.g. Program Files): `%LOCALAPPDATA%\VolumeLeveler`;
  - Microsoft Store version: the app's own data folder managed by Windows;
  - `VOLUMELEVELER_DATA=<folder>` overrides all of the above (a separate test profile).
- **Update check** (exe / portable only): once a day an anonymous request to the GitHub releases API. A newer version shows a notice; nothing is downloaded until you click **Install and restart**, which downloads the release's exe from GitHub, checks its SHA-256 against `SHA256SUMS.txt` and GitHub's digest, replaces the exe and restarts the app (if the folder can't be written to, e.g. Program Files, use the release page). Turn it off in Settings. The Store version doesn't check, the Store updates it. Details: [PRIVACY.md](PRIVACY.md).
- Only one copy runs at a time. Launching it again brings the existing window forward.

Works on Windows 10 (1809+) and Windows 11, x64.

## How leveling works

1. About 33 times a second (4 times a second while the window is hidden and nothing is being leveled, to save battery), the app reads each audio session's peak meter (`IAudioMeterInformation`). On Windows this meter measures the app's own signal *before* its volume slider is applied, so leveling does not chase its own output. I measured this on the dev machine: a test tone read −20.8 dBFS at both 100 % and 25 % volume.
2. Each app has a **loudness estimate**: an exponentially smoothed mean-square of those peaks. Sessions of the same executable are combined, using the loudest one.
3. A **silence gate** (default −50 dBFS) freezes both the estimate and the gain whenever the audio is quieter than the gate. Pauses, breathing and noise floors are never turned up, so there is no "pumping".
4. The desired gain is `target − loudness`, clamped to `[−max cut, +max boost]`. The gain moves toward it with **attack** (getting quieter, fast) and **release** (getting louder, slow) time constants:

   | Mode       | Detector | Attack | Release |
   |------------|----------|--------|---------|
   | Normal     | 1.2 s    | 0.5 s  | 4.0 s   |
   | Voice chat | 0.35 s   | 0.15 s | 0.9 s   |

5. Windows can only *lower* an app's volume (`ISimpleAudioVolume` is 0–100 %), so the leveler keeps **max boost** dB of headroom (default 6 dB) below your slider:

   `app volume = your slider × 10^((gain − max boost) / 20)`

   This value **never exceeds your slider**. An app exactly at the target plays 6 dB below the slider, a quiet app can come up to the slider, and a loud app is turned down by up to *max cut*.
6. Some details:
   - An app that has only played silence is not touched.
   - When real audio first arrives, the gain jumps straight to the right value, so there is no full-volume blast while the attack catches up.
   - Steps smaller than 0.05 dB are not written, so Windows is not spammed with volume changes.
7. **Changes made elsewhere are respected.** If you move an app's slider in the Windows Volume Mixer, or in the app itself (Spotify, Discord…), that becomes your new volume for the app.

All of this lives in `VolumeLeveler.Core`, which is pure logic with no Windows dependencies. It is driven by an injectable clock and fake sessions in the unit tests.

### Voice chat mode: what it can and cannot do

Windows gives each app one audio stream. A Teams or Discord call mixes all participants into that one stream before Windows sees it. Voice chat mode therefore levels **the whole call stream**:

- It works well when one person speaks at a time and some speakers are much louder than others. It reacts within a few hundred milliseconds.
- It **cannot** separate individual participants or balance people who talk over each other. No tool outside the call app can.

### Your volumes are always restored

| When | What happens |
|---|---|
| Leveling is turned off (globally or for one app) | The app goes back to your slider. |
| An app is excluded | It goes back to your slider and is never adjusted again. |
| An app stops playing for 1 second (session inactive) | It goes back to your slider. This means Windows remembers the right volume when the app closes. |
| Exit, Windows logoff/shutdown, or switching device | All apps are restored first. |
| Crash or power loss | See the crash journal below. |

The **crash journal** is `volume-journal.json` in the data folder (see *Where settings live*). Before an app is first turned down, its slider volume is written there and flushed to disk. On the next start, any app still at our reduced level is put back. If you raised the app's volume yourself in the meantime, your value wins.

## Install / run

- **Microsoft Store** (recommended): signed, updates itself.
- **Portable zip** from [GitHub Releases](https://github.com/kindtools-app/volume-leveler/releases): unzip the `Volume Leveler` folder anywhere (also a USB stick); settings stay in its `Data` folder. Windows SmartScreen may warn on first start because the exe isn't code-signed: *More info → Run anyway*. Compare the file with `SHA256SUMS.txt` from the release.
- Or just the exe: `VolumeLeveler.exe` is self-contained (no .NET installation needed).

Using it:

- Closing the window keeps the app running in the notification area; use the tray menu → **Exit** to quit. You can turn this off in Settings.
- **⋯** on an app shows voice chat mode, a custom target, and **Exclude**. Excluded apps can be re-included in Settings.
- Settings cover the target loudness, max boost, max cut, silence gate, leveling new apps automatically, start with Windows, close to tray, the volume sound, theme, language and the update check.
- **Start with Windows** (off by default): the exe writes to `HKCU\…\Run` with `--minimized`; if you move the exe, the entry follows it on the next start. Running from a USB stick, leave it off. The Store version uses a Windows startup task instead (Task Manager → Startup apps).

Command-line options:

| Option | Meaning |
|---|---|
| `--minimized` | Start in the tray (used by start with Windows). |
| `--exit` | Ask a running instance to restore all volumes and quit (handy for scripts and uninstallers). |
| `--demo` | Made-up apps instead of the real ones (for screenshots). Runs next to a normal instance, touches no volumes and saves nothing. Language and theme come from the data folder, so combine it with `VOLUMELEVELER_DATA`. |
| `--render-main <file.png>`, `--render-settings <file.png>`, `--render-about <file.png>` | Together with `--demo`: save a PNG of that window and exit (documentation and Store screenshots). Ignored without `--demo`. |

To remove the app: turn off *Start with Windows*, exit it (all volumes are restored), and delete the exe with its `Data` folder (or `%LOCALAPPDATA%\VolumeLeveler`). The Store version uninstalls like any Store app.

## Build

Requires the .NET 10 SDK on Windows.

```powershell
git submodule update --init   # shared Kindtools code in external\kindtools-common
dotnet build VolumeLeveler.slnx
dotnet test tests\VolumeLeveler.Tests
./publish.ps1        # tests + dist\<version>\: exe, portable zip, MSIX, SHA256SUMS.txt
```

Texts live in `tools\strings\strings_table.py` (all six languages side by side); see `tools\strings\README.md` to regenerate the `.resx` files.

### Project layout

| Project | What it contains |
|---|---|
| `src/VolumeLeveler.Core` (`net10.0`) | Leveling engine (`LevelingChannel`), the mixer state machine (`MixerCore`: tracking, grouping, writing, restoring, journal), settings and rules, JSON persistence, data location, update check, localized strings. No Windows APIs. |
| `src/VolumeLeveler.Audio` (`net10.0-windows`) | Hand-written WASAPI COM interop (`IMMDeviceEnumerator`, `IAudioSessionManager2`, `IAudioSessionControl2`, `ISimpleAudioVolume`, `IAudioMeterInformation`, notifications), plus `AudioWorker`: one dedicated MTA thread that owns every COM object. |
| `src/VolumeLeveler.App` (`net10.0-windows10.0.19041.0`, WPF) | MVVM UI (CommunityToolkit.Mvvm), Kindtools theme following Windows, tray icon, About window, single instance, startup registration (Run key or Store startup task), demo mode. |
| `tests/VolumeLeveler.Tests` (xUnit) | 141 tests. They cover convergence, limits, attack/release timing, no pumping on silence, voice mode, sessions appearing, dying and duplicating, multiple sessions per exe, external changes, restore paths, the crash journal, device switching, handle leaks, Unicode paths such as `C:\Users\Łucja\…`, the data location, the update check and that every translation has every text. |

### Threading model

- **COM objects stay on one thread.** All Core Audio objects are created, used and released on the audio worker's MTA thread. No COM object crosses an apartment.
- **Callbacks only raise flags.** Windows callbacks (device added/removed, default changed, session created) arrive on system threads. They only set flags and wake the worker, which avoids the documented deadlocks.
- **The UI talks through a queue.** It sends commands through a thread-safe queue, and status comes back as immutable snapshots that are merged onto the dispatcher.
- **Lifetimes are explicit.** Every COM reference is released with `Marshal.ReleaseComObject`, including the duplicate references produced by enumerating sessions every second.

## Known limitations

- **It can only turn apps down.** "Boost" means lifting a quiet app back up toward your slider, so leveled apps play somewhat below their sliders. Use the Windows master volume to compensate.
- **Call participants are not separated** (see above).
- **Loudness is estimated from peak meters**, not a true LUFS measurement of the audio, because Windows does not give other processes the audio samples. It is accurate enough for leveling but not for mastering.
- **One volume per app.** Sessions of the same executable are leveled together. Their relative balance from the Windows mixer is kept.
- **The leveler sees audio up to ~30 ms late,** because the meter is polled (up to 250 ms when nothing was playing and the window is hidden). A sudden very loud burst may be audible for a moment before it is turned down.
- **A browser is one app.** All tabs of Chrome, Edge or Firefox share one audio session, so the leveler evens out the browser as a whole, not single tabs.
- **Leveled apps play below their sliders** (by up to *max boost*, 6 dB by default; see "How leveling works"). On the first start this can look as if everything got a bit quieter.
- **Restricted processes.** A few protected or elevated processes may hide their executable path. They are then identified by process name and shown with a generic icon.
- **Only output devices are handled** (render endpoints). Microphones are not leveled.
- **The crash journal can be fooled.** If you lowered an app's volume yourself *after* a crash and before the next start, the journal restores the older, higher value.

## Releasing

1. Bump `<Version>` in `Directory.Build.props` (`publish.ps1` refuses to overwrite an existing `dist\<version>`).
2. `./publish.ps1` → `dist\<version>\`.
3. **GitHub** (`kindtools-app/volume-leveler`): push the commit, then the tag: `git tag v<version>; git push origin v<version>`. The *Release* workflow builds `VolumeLeveler.exe` and `KindtoolsVolumeLeveler-<version>-portable.zip` on GitHub, attests their origin and creates a **draft** release with them and `SHA256SUMS.txt`; check it and press *Publish release*. The update check reads the latest non-prerelease release's tag; "Install and restart" needs the exe and `SHA256SUMS.txt` attached under exactly these names. Anyone can verify a download with `gh attestation verify VolumeLeveler.exe --repo kindtools-app/volume-leveler`. (Without Actions: attach the files from `dist\<version>\` by hand, as before.)
4. **Microsoft Store:** fill `packaging\store-identity.json` with the values from Partner Center → Product identity, run `publish.ps1` again for the new version, and upload `KindtoolsVolumeLeveler-<version>.msix`. Listing texts: `packaging\store-listing.md`; screenshots: `packaging\store-screenshots.ps1`. Privacy policy URL for the listing: the published PRIVACY.md.
   - Local test of the package: turn on Developer Mode, unzip the .msix (it's a zip) and run `Add-AppxPackage -Register <folder>\AppxManifest.xml`; or sign it with a test certificate.

## License

Source code: [PolyForm Strict 1.0.0](LICENSE), with an additional permission to use official builds for any purpose, including at work. Redistribution is not allowed; please link to the official downloads.
