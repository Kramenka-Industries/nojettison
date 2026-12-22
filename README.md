# NoJettison

A BepInEx 5 plugin for Nuclear Option 0.35.3 that jettisons empty external stores and returns their empty-rack radar cross section, drag and mass to the aircraft, plus a radial-menu emergency action that drops all external air-to-ground stores.

## What it does

- **Automatic empty-store jettison.** After the last round of an external store is gone, the rack is jettisoned after a short delay (default 1 s): the plug replaces the rack, the rack's renderers/colliders are hidden, and exactly the mount's `emptyMass`, `emptyDrag` and `emptyRCS` are removed from the airframe. Because the game derives radar signature and handling from `Unit.RCS`, mass and `AeroPart.dragArea`, removing those values returns the matching amount of radar cross section and maneuverability. `AircraftInfo.maneuverability` is a static encyclopedia value and is never modified.
- **Rearm restore.** When a rearmed station gets rounds again, the rack's empty values and visuals are restored; the mount prefab is kept alive while jettisoned so rearming works normally.
- **Rack replacement cost.** The stock rearm charges only missing rounds (`Rearmer.ProcessRearmRequest`), never the mount's `emptyCost`. With `[Rearm] ChargeJettisonedStores` (default on) the mount's `emptyCost` is charged again for every jettisoned rack being replaced, so dropping racks—especially an empty gun pod—costs more to rearm. Scale with `[Rearm] JettisonedStoreCostScale` (default `1`).
- **Emergency "Jettison A2G" radial action.** A synthetic entry in the main radial menu zeroes every eligible external air-to-ground station (bombs, glide bombs, anti-ship/anti-surface and anti-radar stores) and jettisons the empty racks. It is toggled per client by `[EmergencyJettison] Enabled` and is only offered while the aircraft actually has eligible external A2G stores with rounds; the wheel re-evaluates both on every menu open.
  - **Cost:** zeroing makes the station's missing rounds equal its full load, so the next rearm charges `FullAmmo * costPerRound` for every discarded live round, plus the mount `emptyCost` rack fee per jettisoned rack. The player therefore pays full price for the racks and all munition. (The mission `MunitionCost` tracker only counts rounds actually fired, so discarded rounds are not added to the mission stats, but they are paid for at rearm.)
- **Cosmetic debris.** Jettisoned stores spawn a client-side, collision-free falling copy of their meshes on the ignore-collisions layer. It carries no game components and cannot affect damage, ammo or network state; disable it under `[Visuals]` if unwanted.

## Scope rules

- **Internal bays are excluded.** A hardpoint with bay doors, `WeaponMount.missileBay`, cargo or troop mounts is not an external store. Set `[AutoJettison] IncludeInternalBays` to change this.
- **Empty external guns are kept by default.** Set `[AutoJettison] EmptyGuns` to also jettison empty external gun pods on the aircraft you are flying. This is a per-client setting: only the peer flying the aircraft decides, the server mirrors the jettison to every peer, and the player pays the gun's full rearm price (all rounds plus the `emptyCost` rack replacement). Aircraft you do not fly (AI or another player's) are not affected by your setting.
- Cargo, troops, sling load, radar, jammer, countermeasure, JATO, mounted units and built-in airframe weapons are never auto-jettisoned. Emergency A2G never touches guns, A2A, cargo or internal bays.
- Stores that spawned with no rounds are left alone until they have actually carried and fired rounds.

## Configuration

| Section | Key | Default | Purpose |
| --- | --- | --- | --- |
| AutoJettison | Enabled | `true` | Auto-jettison empty external stores |
| AutoJettison | DelaySeconds | `1` | Seconds empty before jettisoning |
| AutoJettison | EmptyGuns | `false` | Also jettison empty external gun pods on your aircraft (per-client; server mirrors and re-charges) |
| AutoJettison | IncludeInternalBays | `false` | Treat internal bay mounts as jettisonable |
| EmergencyJettison | Enabled | `false` | Offer the radial-menu `Jettison A2G` action (per-client; the wheel refreshes on the next open) |
| Visuals | Debris | `true` | Spawn cosmetic falling copies |
| Visuals | DebrisLifetimeSeconds | `12` | Lifetime of a falling copy |
| Rearm | ChargeJettisonedStores | `true` | Re-charge the mount `emptyCost` for jettisoned racks on rearm |
| Rearm | JettisonedStoreCostScale | `1` | Multiplier on the `emptyCost` charged per jettisoned rack |
| Diagnostics | LogEvents | `false` | Log capture, jettison and restore events |

## Multiplayer

Both the host/server and every client must run the same version of this mod.

- Non-gun auto-jettison runs locally on every peer from replicated ammo state and uses the same mount definitions, so each peer removes the same `emptyMass`/`emptyDrag`/`emptyRCS`.
- Gun-pod jettison is a per-client policy. The host's own aircraft uses the host's `EmptyGuns` setting and broadcasts a `StoreJettisonNotice`. A remote client's own aircraft sends a `GunJettisonRequest`; the server validates ownership and that the guns are actually empty, jettisons them on the server (which records the rack replacement fee), and broadcasts `StoreJettisonNotice` so every peer hides the same hardpoints.
- The emergency action on a remote client sends a small custom Mirage `EmergencyJettisonRequest` (protocol version + aircraft persistent id). The server validates that the sender owns the aircraft, zeroes the eligible stations locally, replicates the stock `Aircraft.RpcSetStationAmmoLevel` client RPC, jettisons the empty racks on its own copy, and broadcasts a `StoreJettisonNotice`.
- A server that does not run this mod will not handle the requests and the actions report that a modded host is needed.
- The rack replacement cost is charged on the server for every hardpoint the server has jettisoned, whether by auto-jettison, mirrored gun jettison or emergency A2G. Client-only settings therefore cannot skip the replacement fee.

## Build and install

Run `just build` or `just install`. `just install` copies `bin/NoJettison.dll` into the game's `BepInEx/plugins/` directory; quit the game first. Set `NUCLEAR_OPTION_GAME='/path/to/Nuclear Option'` for a nondefault installation. The plugin targets .NET Standard 2.0 with C# 7.3 and builds against the installed game, BepInEx and Mirage assemblies.

Use `just inspect <Type> [method]` to inspect game assembly types; see the [inspector guide](tools/AssemblyInspector/README.md).

## Implementation map

- `Plugin.cs` — BepInEx entry point, config and update tick.
- `JettisonPatches.cs` — Harmony hooks on `Hardpoint.SpawnMount`/`RemoveMount`, `WeaponStation.Rearm`/`SetAmmoLevel` and the radial-menu setup/action methods.
- `StoreRegistry.cs` — per-hardpoint store records, empty detection, jettison/restore math.
- `EmergencyJettison.cs` — A2G predicate and server-side emergency execution.
- `EmergencyRadialAction.cs` — synthetic radial-menu action.
- `JettisonNet.cs` — Mirage `EmergencyJettisonRequest` serializer, sender and validated server handler.
- `JettisonDebris.cs` — cosmetic falling copies.
