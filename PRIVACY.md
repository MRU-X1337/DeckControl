# Privacy policy

DeckControl is a local Windows application. It has no project analytics, cloud profile, background update service or remote control endpoint. Its source build does not read settings from an existing device or desktop installation.

## Local processing

Preview uses simulated data. The live controller connects only after profile import and confirmation. Depending on the active page it can read device input, foreground executable names, window titles, visible accessibility elements, taskbar badges, audio sessions, media metadata, cover art, the Outlook unread count, meeting status, display configuration, hardware readings and frame events. Controls may operate the selected apps after a key or dial action. The app does not send this information to the maintainers, GitHub or SignPath.

Imported settings and artwork are protected with Windows DPAPI for the current account under `%LOCALAPPDATA%\DeckControl\Portable`. The current page and audio presets can be stored there as local text. DPAPI does not protect against processes already running as the same user. The original source file remains where the user placed it. Keep JSON files with locations, hardware identifiers and local paths private. Never commit them. Offline checks save synthetic previews and local diagnostic information in this folder.

## Network and external services

- Weather is off by default. When configured and separately approved, the active weather page sends latitude and longitude rounded to two decimal places to [Open-Meteo](https://open-meteo.com/en/terms) over HTTPS. The service receives the network address as part of the request. Data by [Open-Meteo](https://open-meteo.com/), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Refresh is normally every 15 minutes. Failures use backoff. Reimport a profile without weather to disable it.
- Web and app buttons open the configured site or installed software. These programs can communicate with their own services. Confirm the application, recipient and content before any meeting or screen-share action. The app never embeds account credentials. Optional helpers are separately enabled in the tray. The optional Codex helper can request account usage limits using the existing local Codex app.
- Related policies include [Microsoft](https://privacy.microsoft.com/privacystatement), [Spotify](https://www.spotify.com/legal/privacy-policy/), [Discord](https://discord.com/privacy), [OpenAI](https://openai.com/policies/privacy-policy/) and the policies of any sites or client applications selected by the user.

## Removal

Disable optional startup in the tray. Choose **Profil wechseln oder entfernen** and select **Nein** to discard the active profile. See [removal steps](RELEASE.md) for the remaining local files. For questions use a repository issue with synthetic information only.
