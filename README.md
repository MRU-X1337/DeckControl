# DeckControl

Control a Stream Deck + from a Windows tray app. Design pages with eight keys and four dials, swipe to navigate, and preview the layout without connecting hardware. Interface language is German.

**2.2.0 preview · Windows 11 x64 · .NET Framework 4.8 · unsigned**

This is an independent project. It is not affiliated with Elgato or the services mentioned here. Device support is experimental. Do not disable application control to run a preview.

## Try it locally

1. On Windows with PowerShell 7 run `./build.ps1`. The build uses the Windows .NET Framework compiler and platform libraries. It needs no package downloads.
2. Run `./test.ps1` for offline checks on simulated input. The test does not connect to a device. Windows may block unsigned builds. A block means the test has not run.
3. In the output folder start `DeckControl.exe --preview` for a simulated device. The example uses generated artwork and sample readings.
4. To customize, copy `example.json` outside the source and build folders. Save your changes there. Open the app as a standard user and choose **Lokales Profil laden**. Review all permissions and configured actions. Only use profiles you created or reviewed.
5. For a live test, exit other software controlling the device. DeckControl waits while Stream Deck is running. Stop from the tray via **DeckControl beenden** before switching back. Keep optional startup disabled until you have tested your layout.

See [release notes and installation](RELEASE.md) and [privacy](PRIVACY.md). Do not attach real profiles, activity logs or screenshots containing personal information to public issues.

## Profile format 2

Each page needs a name, eight keys in row order and four dials from left to right. An empty string leaves a slot unused. StartPage counts from 1. Set SleepMinutes to 0 to disable the idle timer.

| Key | Action |
| --- | --- |
| cpu, gpu, ram, fps | Live readings on the active page. A dash means no valid sample. The foreground FPS estimate can bridge short gaps during sparse rendering. |
| weather | Local time and optional forecast. A key press switches views. Weather needs WeatherEnabled, Latitude, Longitude and a separate confirmation at import. |
| spotify | Next track on a short press. Hold for the previous track. |
| mute, share | Discord microphone and share controls |
| teamsmute, teamsshare | Teams microphone and share controls. Put Teams and Discord meeting keys on separate pages. A question mark means the state is unknown. Verify what you share before use. |
| outlook, teams, windowsapp, onenote | Launch installed applications. Counters depend on available Windows and app interfaces. |
| web, camera | Open the configured Website over HTTPS or start the camera desktop client. CameraApp is one application name under the current user's local Programs folder, with the same folder and executable name. No command arguments. |
| monitor1, monitor2, monitor3, tv | Advanced display controls require a matching Display object with verified signal parameters. See [validation](src/DisplaySettings.cs). Switching alters the Windows display configuration. Never reuse another PC's settings. |

Dials support `master`, `focus`, `spotify`, `teams` and `discord`. FineUntil and VolumeStep control the Spotify dial's transition between single and larger steps. App availability, UI language, account state and audio sessions can affect controls. The optional Codex quota display needs Codex enabled in your own profile.

CPU package and memory temperatures need a current HWiNFO feed or a supported running LibreHardwareMonitor instance. The memory tile expects at least two identified modules. NVIDIA readings and Windows frame events depend on hardware and permission availability. No driver is supplied. Optional helpers start disabled. The app does not bundle proprietary plugins or artwork.

## Code signing policy

**Current status** — unsigned. No certificate or acceptance into the SignPath Foundation program is claimed. The proposed attribution after approval is “Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/)”.

The GitHub repository owner is the authoring maintainer, reviewer and sole signing approver. External changes require owner review. The signing policy requires MFA for repository and signing access, a reviewed build on a protected main branch using GitHub-hosted runners and manual approval for each signing request. The workflow never signs pull requests. Only DeckControl's own executable is eligible. See [release process](RELEASE.md) and [privacy policy](PRIVACY.md).

## License

[MIT](LICENSE). Product names identify supported software and hardware. No vendor logos are distributed.
