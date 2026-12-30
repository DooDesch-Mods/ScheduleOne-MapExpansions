# Changelog

All notable changes to MapExpansions are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/), and this
project adheres to Semantic Versioning.

## [1.9.9] - 2026-12-30

### Fixed

- Parts built with skip construction, such as the Bungalow sunroom's glass frames, no longer stay invisible until a reload.

## [1.9.8] - 2026-12-29

### Fixed

- Saving could stay off for good when an expansion item never loads. Now your save is copied first; load it again to save.
- The copy is in `UserData/MapExpansions/SaveBackups`. Saving after that reload removes the missing items from your save.
- Save notices are no longer cut off in French, Italian, Japanese, Portuguese and Spanish.

## [1.9.7] - 2026-12-29

### Changed

- If items in a property expansion fail to load, the game now stops saving and tells you, so they stay in your save.

## [1.9.6] - 2026-12-29

### Fixed

- Rain mask log spam gone: a co-op friend's game no longer rewrites the roofs of new rooms every 2 seconds.

## [1.9.5] - 2026-12-28

### Fixed

- Dedicated servers without graphics: a map change no longer fails and blocks saving at a map part the server cannot read.

## [1.9.4] - 2026-12-28

### Fixed

- Doors on buildings added by mods can show the knock prompt without errors when the world loads.
- Replacement walls and floors keep the original lighting layers on Schedule I 0.4.9f5.

## [1.9.3] - 2026-12-25

### Fixed

- Game 0.4.8: copied properties are built again.

## [1.9.2] - 2026-12-23

### Fixed

- A machine or object just inside a doorway no longer stops a build or blocks saving.
- Game 0.4.8 beta: added regions show their own name in the Contacts app.

## [1.9.1] - 2026-12-23

### Fixed

- Game 0.4.8 beta: you can knock on the doors of buildings an expansion adds.

## [1.9.0] - 2026-12-22

### Added
- Employees can pick up from more than one spot at an expansion dock. The next Based update uses it for the Sewer Office loading hatch.

### Fixed
- Mirrored houses, like the Nelson house in Serena Flats, take furniture on every free tile. Many spots showed red before.
- Copied houses have their save point again.
- Serena Flats: the barbershop mirror shows your head again.
- Serena Flats: steps on sand and rock use the sound of that ground, and no house shows magenta parts from below.

### For mod authors
- New `PropertyDockDefinition.ExtraWorkerAccess`: more points where employees reach a dock, for example away from the van.

## [1.8.8] - 2026-12-14

### Fixed
- Serena Flats and other expansions: sand next to a road no longer covers the road and changes shape while you drive.

### For mod authors
- New `ExpansionDefinition.TerrainPixelError`: your expansion's terrain keeps this pixel error instead of the quality
  level's (65 to 150). 0 keeps the old behaviour.

## [1.8.7] - 2026-12-14

### Fixed
- Co-op: a friend with a large mod list no longer gets stuck on "Spawning player". The host gave their loading game
  only 25 s, now 90 s.

## [1.8.6] - 2026-12-11

### Fixed
- Co-op: friends no longer see white wall cladding over the doors of an expanded house, like the Based Bungalow, from outside.

## [1.8.5] - 2026-12-11

### Fixed
- Opening hours boards of copied shops, like the Serena Flats hardware store, show their hours again.

## [1.8.4] - 2026-12-11

### Fixed
- The for-sale sign of a copied business, like the Serena Flats laundromat, shows its name and price on the board again.

## [1.8.3] - 2026-12-11

### Fixed
- Expanded houses: rain stays visible through windows and doors, so walking in and out no longer toggles the weather.
- Co-op: a friend joining while the host still prepares the expansions no longer loads into a half-synced world.
- Contacts app: locked expansion regions say how to unlock them, and their tab no longer overlaps its lock.
- A copied business, like the Serena Flats laundromat, has its laundering computer.

## [1.8.2] - 2026-12-09

### Fixed
- A build stage that only adds or removes floor tiles or walls no longer needs the whole room empty. Only items on the tiles and walls that go have to move.

### For mod authors
- A world state may change an extension's `Tiles` and own `Surfaces` while grid, bounds, docks and fixtures stay. The extension is then reshaped in place.
- A surface that only changes its box keeps its GUID and the items mounted on it.

## [1.8.1] - 2026-12-08

### Fixed
- The temperature heatmap now colours floors an expansion adds outside the original property area, such as the Bungalow sunroom and deck.
- The temperature heatmap shows on raised floors an expansion builds, such as the Bungalow storey and the Storage Unit upper floor.

## [1.8.0] - 2026-12-07

### Added
- Ready for game update 0.4.8 (also runs on 0.4.7).
- Texts follow the game language: German, French, Spanish, Italian, Portuguese, Japanese and Chinese.

## [1.7.0] - 2026-12-07

### Fixed
- A player joining a host with a finished expansion is no longer dropped when a rule's collider has not loaded yet.
- NPCs on another mod's navigation link walk to its end instead of standing stuck.
- Rain no longer falls inside rooms an expansion builds, seen from the old part of the building or from outside.

### Changed
- The night change between two build stages takes about a second.

### For mod authors
- `CopyDefinition.Cuts` cuts areas out of a copy's look, for builds that join an existing building.
- New `CutHoles` world-state rule opens holes in the terrain, for cellars and pits; leaving the state closes them.
- A state cut that sits under another expansion's cut no longer fails when its state changes back.

## [1.6.1] - 2026-12-02

### Fixed
- Workers reach an upgraded area again when furniture blocks another way in. A level doorway now always joins the new
  floor to the old one.

## [1.6.0] - 2026-12-01

### Fixed
- A property upgrade whose loading dock slot another mod already holds now builds without that dock instead of failing
  as a whole. The log names the other mod.

### For mod authors
- `MapExpansionsApi.GetSkippedParts(expansionId)` lists the parts a world state left out, such as a dock whose slot was
  taken. `MapExpansionsApi.ApiVersion` is 0.9.0.

## [1.5.1] - 2026-11-23

### Fixed
- Workers crossing between two parts of a building no longer raise a "walking back and forth" warning every minute.
- Walking in and out of a roofed wing no longer writes two log lines each time.

## [1.5.0] - 2026-11-18

### Fixed
- Rain and players no longer pass through copied walls and roofs whose original was far away or hidden at the copy.
- Copied lamps, floors and switches keep their state across night changes; a lamp switched off at a copied switch stays off.
- Co-op: loose copied objects no longer fall forever for a joining player, and host and client move the same object.
- Painted dock markings such as LOADING BAY show in full on a slope.
- NPCs no longer walk through copied walls.

### For mod authors
- New `ObjectEffect.Paint` with `PaintLayer`, `PaintStrength`, `PaintPath` and `PaintWidth` paints ground under a
  rule's objects or along a path; leaving the state restores only what it painted.
- Layer files store copies, boxes and rules per world state; `mapedit state`, `mapedit restate` and `mapedit reload`
  edit and rebuild a state live.
- `MapExpansionsApi.ApiVersion` is 0.8.0.

## [1.4.1] - 2026-11-17

### Fixed
- The log no longer gets a line every time a worker walks between the old and the new floor of an expansion.

## [1.4.0] - 2026-11-17

### Added
- New rooms of an expansion can have their own wall switch, synced in co-op.
- The ambient sound of a property covers its new rooms.

### Fixed
- Co-op: a friend joining while a large build applies no longer times out.
- Co-op: a joining player no longer misses parts of a copied building, such as a sliding door, that the host sees.
- Walls of new rooms no longer look frayed or speckled under light.

### For mod authors
- New `ObjectEffect.ClearDetails` clears grass and bush tufts from a rule's area; `Remove` now also takes map trees.
- New `WorldStateDefinition.WeatherCover`: volumes under a roof without a floor, such as a carport, keep the rain out.
- `LightSwitch = "copy:<id>"` makes a copy's lamps follow a networked switch copy in the same world state.
- New `MapExpansionsApi.ReportPeerWorldStateProgress` keeps a join alive while the peer still applies a large state.
- `MapExpansionsApi.ApiVersion` is 0.7.0.

## [1.3.0] - 2026-11-16

### Fixed
- Co-op: joining a host whose property has an expanded floor or an added loading dock no longer disconnects after
  25 seconds.
- Parts of an expanded building no longer vanish or hide the building behind them when seen from close by.

### For mod authors
- New `PropertyExtensionDefinition.GridOrigin`: an extension builds its own floor grid at another height, with save
  and load, employee reach and the temperature view.
- New `CopyDefinition.Tilt`: tilts a copy placed with `At` in its own axes after its yaw, such as a rail along a stair.
- A world-state `Cut` rule now cuts its `Openings` as further areas in the same pass.
- A world state no longer fails to apply when a turned object far away stands next to it.
- `MapExpansionsApi.ApiVersion` is 0.6.0.

## [1.2.0] - 2026-11-06

### Added
- Floor under a moved room object, like the sink in Based's Sweatshop wing, opens for building as soon as another
  mod removes that object.

### For mod authors
- New `PropertyFixtureDefinition` in `PropertyExtensionDefinition.Fixtures`: tiles stay closed while their object
  stands, and open when it is removed, hidden or moved.
- New `MapExpansionsApi.IsFixture` and `SetFixtureReleased` (API 0.5.0) for a mod that takes such an object out of use.
- New `ObjectMoveDefinition.Optional`: a move whose object is missing is skipped instead of failing the world state.

## [1.1.0] - 2026-11-05

### Fixed
- Pay phones in expansions such as Serena Flats ring for a waiting call and can be answered.

### For mod authors
- New `WorldStateDefinition.NavigationExistingFloor`: floor the world's NavMesh already covers stays out of the
  state bake and is joined along its edges every 0.75 m.

## [1.0.4] - 2026-11-04

### Fixed
- Rain sounds muffled under an expansion's roof, like in any other building. It played as if you stood outside.
- Botanists use spawn stations in a freshly finished expansion room. They ignored them there before.

## [1.0.3] - 2026-11-03

### Fixed
- Rain stays out of a finished expansion room. It fell through the new roof, because the game's rain map does
  not know it.

## [1.0.2] - 2026-11-03

### Fixed
- An expansion finishes, and saving works, when something stands in the new room's walkway. Based blocked saving
  until the object moved.

### For mod authors
- A navigation probe without a path from the doorway is now a warning that names the colliders there; the world
  state still applies. Loose physics props stay out of the state bake.

## [1.0.1] - 2026-11-02

### Changed

- Thunderstore and Nexus Mods may now review the mod files: the license names their package review as an exception.

## [1.0.0] - 2026-11-02

### Added
- Mods like Based use this to add map areas and property upgrades. On its own it adds nothing you can see.

### For mod authors
- `MapExpansionsApi.Register(ExpansionDefinition)`: new areas, connections, regions and a sheet on the phone map.
- NPC and vehicle navigation, buildings, parking lots, deal locations, shops and a police station per area.
- Properties: copy one to a new place, or extend one with new floor, grids and docks.
- World states: `TrySetWorldState` switches named states at runtime and takes them back, also in co-op.
- Edits: hide, cut or copy main-world objects, in code or from a JSON layer.
