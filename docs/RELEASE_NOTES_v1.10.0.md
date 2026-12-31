# HASHI Agent Presence v1.10.0

HASHI 桌伴 · ハシトモ · HASHI Suite New Year source release for Windows x64

Agent Presence is a Windows desktop companion. Launch it on its own to explore the showcase packs. Connect a compatible HASHI client for agent interactions.

## Highlights

- Wallpaper playback now allows Windows to turn off the display according to your power settings.
- The floating caption window sits near the bottom of the desktop. Hover to reveal controls, expand the text or resume following new captions. Idle captions fade away.
- Choose a day and night scene with Hashiko, a fixed animated scene with Lily, simpler video loops with Apty and Pudding, or PNG sequences with Kai and Ellie.
- Use picture-in-picture for the clock, weather or system activity. The available layout depends on the selected pack.

## Windows quick start

Install Git with Git LFS, the .NET 10 SDK and Microsoft Edge WebView2 Runtime. Use PowerShell in a new directory. This source release includes no prebuilt installer.

```powershell
git lfs install
git clone --branch v1.10.0 https://github.com/Bazza1982/hashi-agent-presence.git
cd hashi-agent-presence
git lfs pull
git lfs fsck
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
.\dist\AgentPresence.exe
```

The full checkout uses about 407 MiB of LFS objects. A source archive may contain only pointers. If the build reports an invalid icon, check that the LFS download succeeded. The icon is required even for `--base-only`, which starts the communicator without a character pack.

## Licence and support

The [MIT licence](https://github.com/Bazza1982/hashi-agent-presence/blob/v1.10.0/LICENSE) covers original software. The six packs have [separate media terms](https://github.com/Bazza1982/hashi-agent-presence/blob/v1.10.0/ASSET_LICENSES.md). Credit Barry Li when redistributing his original runtime assets and retain applicable [third-party notices](https://github.com/Bazza1982/hashi-agent-presence/blob/v1.10.0/THIRD_PARTY_NOTICES.md).

For a bug report, include your Windows version, pack name, and whether the issue occurs with HASHI disconnected. Remove tokens and private media before posting to [Issues](https://github.com/Bazza1982/hashi-agent-presence/issues).
