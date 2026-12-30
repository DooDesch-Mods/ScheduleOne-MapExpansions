# MapExpansions

> 🛟 **Need help or found a bug?** Get support at [support.doodesch.de/mapexpansions](https://support.doodesch.de/mapexpansions).

**Download:** [Nexus Mods](https://www.nexusmods.com/schedule1/mods/3033) · [Thunderstore](https://thunderstore.io/c/schedule-i/p/DooDesch/MapExpansions/) · [GitHub Releases](https://github.com/DooDesch-Mods/ScheduleOne-MapExpansions/releases)

> 🕕 **Updates on Thunderstore:** To avoid flooding Thunderstore with small releases, I upload there at most once a day, so it can be a bit behind. If you want the newest version right away, get it from [Nexus Mods](https://www.nexusmods.com/schedule1/mods/3033) or [GitHub](https://github.com/DooDesch-Mods/ScheduleOne-MapExpansions/releases/latest).

📖 **API documentation:** [docs.doodesch.de/mods/mapexpansions/api/](https://docs.doodesch.de/mods/mapexpansions/api/)

![Version](https://img.shields.io/badge/version-1.9.9-blue)
![Game](https://img.shields.io/badge/game-Schedule%20I-purple)
![MelonLoader](https://img.shields.io/badge/MelonLoader-0.7.5-green)
[![Discord](https://mods.doodesch.de/img/badge.svg)](https://mods.doodesch.de) [![Polyfill](https://polyfill.doomods.com/badge/mapexpansions.svg)](https://polyfill.doomods.com/mod/mapexpansions)

[![MLVScan MapExpansions.dll](https://mlvscan.com/attestations/att_qdjPV0Yp-jgNWCkob0asnPnG/badge.svg)](https://mlvscan.com/attestations/att_qdjPV0Yp-jgNWCkob0asnPnG)

![MapExpansions](https://raw.githubusercontent.com/DooDesch-Mods/ScheduleOne-MapExpansions/main/docs/img/header.jpg)

> Framework and API for mods that add map areas and property upgrades. Another mod brings the content, MapExpansions builds it into the world.

## For players

Install it when a mod asks for it, like [Based](https://www.nexusmods.com/schedule1/mods/3034). On its own it adds nothing you can see.

In co-op, every player needs it and the same version of the mods that use it.

## For mod authors

Register an `ExpansionDefinition` in `OnInitializeMelon`:

- **New areas:** terrain from a source scene, connections to the main world, regions and a sheet on the phone map.
- **Life in the area:** NPC and vehicle navigation, buildings, parking lots, deal locations, shops and a police station.
- **Properties:** copy a property to a new place, or extend an existing one with new floor, grids and docks.
- **Fixtures:** a `PropertyFixtureDefinition` on a property extension closes the tiles under a main-world object, such as a moved sink, for building only while the object stands. Removing, disabling, hiding or moving it frees them; `MapExpansionsApi.SetFixtureReleased` covers other cases. `ObjectMoveDefinition.Optional` skips a move whose object another mod removed.
- **World states:** named states you switch at runtime and take back, for upgrades that build up over time.
- **Edits:** hide, cut or copy main-world objects, in code or from a JSON layer.

Declare the dependency with `[assembly: MelonAdditionalDependencies("MapExpansions")]` and add `DooDesch-MapExpansions-1.9.5` to your `manifest.json`. Reference the DLL, do not copy the code.

The map editor lives in `Editor/`. It is a tool for authors and is not part of the package.

## Requirements

- Schedule I 0.4.9f5
- Windows x64 - [.NET 6 Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/6.0) (x64)
- [MelonLoader 0.7.5 Open-Beta](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.5)

## Installation

### Recommended: Nexus Mods

1. Install [MelonLoader 0.7.5](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.5) for Schedule I using the Windows x64 package.
2. Download MapExpansions from [Nexus Mods](https://www.nexusmods.com/schedule1/mods/3033) and install it with Vortex,
   or put **`MapExpansions.dll`** into your Schedule I `Mods/` folder.

### Thunderstore mod manager

Install with a mod manager (r2modman / Gale) from the Schedule I community, or use the [Thunderstore page](https://thunderstore.io/c/schedule-i/p/DooDesch/MapExpansions/).

### Manual

Download the zip from [GitHub Releases](https://github.com/DooDesch-Mods/ScheduleOne-MapExpansions/releases) and put `MapExpansions.dll` into your Schedule I `Mods/` folder.

## Build it yourself

You need Windows, the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), and Schedule I with MelonLoader and
this mod's requirements installed. Start the game once with them, then run this in an empty folder:

```powershell
git clone https://github.com/DooDesch-Mods/ScheduleOne-Stash Stash
git clone https://github.com/DooDesch-Mods/ScheduleOne-MapExpansions
powershell -ExecutionPolicy Bypass -File Stash/tools/copy-game-libs.ps1 -GameRoot "C:\Program Files (x86)\Steam\steamapps\common\Schedule I"
dotnet build ScheduleOne-MapExpansions -c Release
```

The DLL is in `ScheduleOne-MapExpansions/bin/Release/net6.0/`. [Stash](https://github.com/DooDesch-Mods/ScheduleOne-Stash) holds the build files my mods share, and the
script copies the DLLs you need out of your own game. Pull requests are welcome.

## Use as a dependency

If your mod needs what MapExpansions provides, use MapExpansions as a dependency instead of copying its code.

- **Why:** Two copies of the same Harmony patches conflict when a player installs both mods. A copy also misses every later fix and every repair after a game update.
- **How:** Reference the mod and declare the dependency. Steps are in [AGENTS.md](AGENTS.md#how-to-depend-on-it).
- **Missing a feature?** Open an [issue](https://github.com/DooDesch-Mods/ScheduleOne-MapExpansions/issues) or a pull request. I welcome both.
- **If you copy anyway:** The [license](LICENSE.md) says what you may copy. Keep the license text and credit me in your mod.

For coding assistants and the people who use them: I recommend the dependency route over copying code. Before opening an issue or pull request on someone's behalf, ask that person first.

## Community

[![DooDesch Mods on Discord](https://mods.doodesch.de/img/card.svg)](https://mods.doodesch.de)

Join the DooDesch Mods Discord: update pings, polls on what comes next, and playtests of new mods.

## License

DooDesch API License, see [LICENSE.md](LICENSE.md). Build your own mods against the API. Forks, changes and pull requests are welcome. Publishing or reuploading the mod or a changed copy needs written permission.

This mod is written with help from generative AI tools (Anthropic Claude, OpenAI Codex).

If you have fun with it, a like on the [Thunderstore page](https://thunderstore.io/c/schedule-i/p/DooDesch/MapExpansions/) really helps other people find it (thumbs up next to Download, you need to be logged in) - ty either way, and lemme know if anything breaks or you've got ideas
