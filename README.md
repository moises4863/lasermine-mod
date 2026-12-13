# Lasermine Mod

A Counter-Strike 2 server plugin for Zombie Mod. Players can buy laser trip mines, mount them on walls or floors, and recover mines they placed. The **V1.0** package includes all five HW20 model variants and a blue laser preset.

![Lasermine Mod HW20 variants](Otakku_Laser_Mine_HW20_Variants.png)

## Requirements

- A Counter-Strike 2 dedicated server with Metamod:Source and CounterStrikeSharp 1.0.381 or later.
- The matching CounterStrikeSharp .NET runtime bundle. The plugin targets .NET 10.
- A mounted server addon that makes the included model and material resources available to clients.
- For Zombie Mod, humans and zombies must use opposing CS2 teams. The default lets CT players buy and place mines.

## Install

1. Download `Lasermine_Mod_V1.0.zip` from [Releases](../../releases).
2. Extract the contents of its `game/` folder into the server's `game/` directory. The archive contains the DLL, the required `lang/en.json`, a server config, and the compiled HW20 resources.
3. Mount the bundled `otakku_models` resources as part of your server's addon setup and distribute that addon to clients. If you already use an addon with this name, merge the included files into it.
4. Start or change the map to precache the model. Change the map again after switching `ModelPath`.

When upgrading from the original V1.0 build, stop the server, back up your existing plugin settings, and move the old plugin folder out of the CounterStrikeSharp plugins directory. Install the new build and merge your saved settings into the new `LasermineMod.json` before restarting. Keep `lang/en.json` next to the DLL inside its `lang` directory.

## Player controls

| Control | Action |
| --- | --- |
| `!lm` | Buy one mine for $1,500 using in-game money. |
| `!lasermine` | Place a mine while aiming at a nearby fixed wall or flat floor. |
| `N` | Optional client-side shortcut for placement. |
| `!removemine` | Cancel placement or recover a nearby mine you own. |
| `E` | Recover your mine while close to it and aiming at it. |

To enable **N**, enter this in the CS2 client console:

```cfg
bind "n" "css_lasermine"
```

The release also includes `client/lasermine_mod_bind.cfg`. Copy it to your local `game/csgo/cfg/` and run `exec lasermine_mod_bind` if you prefer a config file. Each player controls their own key bindings.

## How the mine works

1. **Buy.** The default is two mines in inventory, two active mines per player, and 24 active mines on the map. Purchases are allowed outside buy zones by default.
2. **Place.** Look at a wall or flat floor within 100 units. Placement takes 1.5 seconds. Moving too far, changing the target surface, or dying cancels placement. A mine is consumed from inventory only when placement succeeds.
3. **Arm.** The model appears and plays its placement sound. For the next three seconds, it has no collision or active beam. A single beep plays when the beam activates. Collision waits for overlapping players to move clear.
4. **Detect.** A wall-mounted beam points straight out. A floor-mounted beam points up. Map geometry and closed doors clip it. Teammates can cross it, while a living opponent crossing it triggers one detonation.
5. **Detonate.** The mine uses the HE explosion sound. Damage falls off with distance, requires line of sight, and is applied to opponents only. Kills currently do not award the owner kill credit.
6. **Destroy or recover.** Bullets, pellets, and knife hits can destroy an armed mine, including hits from its owner. The HUD displays its remaining health and state up close. A recovered mine returns at full HP when planted again. With a full inventory, recovery still disarms the mine, but does not add an inventory item.

The plugin clears placed mines and inventory at round end and map changes. The public release uses English for the HUD and player messages.

## Included HW20 models

Use one of these virtual paths for `ModelPath`. All five share the same emitter alignment.

| Variant | Path under `models/otakku/lasermine/lm_hw20/` |
| --- | --- |
| Blue (default) | `lm_hw20_blue.vmdl` |
| Black | `lm_hw20_black.vmdl` |
| 1 | `lm_hw20_1.vmdl` |
| 2 | `lm_hw20_2.vmdl` |
| 3 | `lm_hw20_3.vmdl` |

The actual addon files use the compiled `.vmdl_c`, `.vmat_c`, and `.vtex_c` extensions. The game-facing config path uses `.vmdl`. Custom models need a compiled collision hull for weapon hits. Adjust the mount orientation and emitter offsets for a different model.

## Server configuration

Edit `game/csgo/addons/counterstrikesharp/configs/plugins/LasermineMod/LasermineMod.json`.

| Settings | What they control |
| --- | --- |
| `Enabled`, `PlantTeam` | Feature toggle and allowed team. `0` allows both teams, `2` allows T, and `3` allows CT. |
| `PurchasePrice`, `BuyZoneOnly`, `MaxCarry` | Price, optional buy-zone restriction, and inventory capacity. |
| `MaxMinesPerPlayer`, `MaxMinesOnMap` | Limits for placed mines. |
| `PlantDistance`, `PlantSeconds`, `PlantMoveTolerance`, `ArmSeconds` | Placement range and timing, allowed movement while placing, and arming delay. |
| `PickupDistance`, `HudDistance`, `MineHealth` | Pickup range, HUD range, and maximum health. Set `HudDistance` to `0` to hide the HUD. |
| `BeamWidth`, `BeamColor` | Beam thickness and RGB hex color. The HW20 preset uses width `0.30` and color `#3399FF`. |
| `BlastRadius`, `BlastDamage` | Explosion radius and peak damage. |
| `ModelPath`, `WallOffset`, `ModelPitchOffset`, `ModelYawOffset`, `ModelRollOffset` | Model asset, surface spacing, and rotation offsets. `WallOffset` also applies to floor mounting. |
| `LaserOffsetForward`, `LaserOffsetUp`, `LaserOffsetSide`, `LaserEmitterClearance` | Local emitter position and clearance beyond the lens. |
| `PlantSound`, `ArmSound`, `PickupSound`, `ExplosionSound` | CS2 sound-event names. An empty string disables that sound. |

## Build from source

With the .NET 10 SDK installed:

```sh
dotnet build src/LasermineMod.csproj -c Release
```

Find the DLL and language file under `src/bin/Release/net10.0/`. Model assets are distributed with the release package.

## Credits

Developed by Otakku. The buy, placement, and recovery workflow was inspired by [AoiKagase's Laser/Tripmine Entity for AMX Mod X](https://github.com/AoiKagase/Amxx-Laser-TripMine-Entity).
