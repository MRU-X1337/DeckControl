# DeckControl 2.2.0 preview

Windows x64 portable controller for Stream Deck + with local profiles, touch controls and offline preview. This version is **unsigned**. A preview is not a production release. The application does not install drivers or replace the manufacturer's software.

## Installation and removal

Build from source as described in the [README](README.md) or use a reviewed release archive when one is available. Keep DeckControl.exe, DeckControl.exe.config and example.json together in a user-owned folder. Run with normal permissions. An unsigned build may be blocked by Windows. Leave protection enabled.

To remove, first disable the optional Windows startup entry via the tray, remove the profile and quit DeckControl. Delete the extracted application folder and, if desired, the remaining app-specific files in `%LOCALAPPDATA%\DeckControl\Portable`. Keep any original profile you still need. Removing DeckControl does not undo actions such as changing display settings.

## Code signing policy

[Read the project policy and team roles](README.md#code-signing-policy) and [privacy policy](PRIVACY.md). No signing service has approved this preview. Planned attribution upon acceptance — “Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/)”.

For maintainers, the build job produces only the three portable files. A separate opt-in signing job is reserved for an approved project and protected main branch. Configure the default artifact rule from [signpath.xml](signpath.xml). Pin the approved signing certificate fingerprint in the protected environment. The workflow verifies the signature, product metadata and unchanged companion files before offering the result for manual release review. Every signing request requires approval in SignPath. No action publishes a release automatically.
