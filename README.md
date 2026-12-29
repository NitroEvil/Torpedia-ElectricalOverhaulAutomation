# Torpedia Electrical Overhaul - Automation

Mod for Torpedia that adds the Automation Server, a device that runs the rules set in its window for generators,
pumps, sensors, lights, reserve batteries and low power.

In development.

## Automation Server

- Takes one tile, two high, and costs 4 steel, 3 electronics and 4 wire.
- Draws 5 kW, and more for 2 seconds when it switches something.
- One server runs the whole vessel. Any others are spares with the same settings, and one takes over when the first
  loses power.
- Click it to open its window, which holds the rules and a list of the vessel's devices.
- Untick a device's **Auto** box to keep the rules from switching it.

## Rules

Some rules are on from the start. Turn any of them on or off in the window. Most of the numbers can be
changed there too.

| Rule | What it does | At first |
|---|---|---|
| Switch generators on when batteries are low | Below 30% charge | On |
| Reserve battery | Keeps the batteries you pick out of use until the others are below 10% | On, with none picked |
| Low fuel warning | Warns when 6 game hours of fuel are left | On |
| Sonar by depth | On below 20 m | On |
| Radar near the surface | On only near the surface | Off |
| Indoor lights when dark | On at night, and by day below 50 m | Off |
| Underwater lights when dark | On at night, below 50 m | Off |
| Sprinkler pumps at fire | On while something aboard burns | On |
| Drain pumps | On only while there is water in their room | On |
| Low power emergency | Below 20% charge with no generator keeping up, sheds loads, then surfaces after 30 seconds | Off |

## Requirements

- [Electrical Overhaul](https://github.com/NitroEvil/Torpedia-ElectricalOverhaul/releases) 0.1.0 or later. The game
  does not load this mod without it.
- The [TorpediaML](https://github.com/TorpediaML/TorpediaML) mod loader, 0.7.0-preview.1 or later. Start the game with
  `TorpediaML.exe`. Started through `Torpedia.exe` alone, the game cannot load this mod.

## Install

1. Download `electrical-overhaul-<version>.zip` from the
   [Electrical Overhaul releases page](https://github.com/NitroEvil/Torpedia-ElectricalOverhaul/releases).
2. Download `electrical-overhaul-automation-<version>.zip` from this mod's
   [releases page](https://github.com/NitroEvil/Torpedia-ElectricalOverhaulAutomation/releases).
3. Extract the `ElectricalOverhaul` and `ElectricalOverhaulAutomation` folders into
   `Documents\My Games\Torpedia\Mods`, not the game folder. Create the `Mods` folder if it is not there.
4. Start the game with `TorpediaML.exe` and enable both in the mod list, with Electrical Overhaul above
   Electrical Overhaul - Automation.

If the game says "requires Electrical Overhaul", the message ends with the reason: it is not installed, not enabled,
too old, or below this mod in the list.

## Building

`refs\` is not in the repository. It holds the game's assemblies, `TorpediaML.Loader.dll`, `0Harmony.dll` and the
`ElectricalOverhaul` folder from a release of Electrical Overhaul. When a build needs something new from Electrical
Overhaul, replace that folder and raise the version in `requires` in `mod\mod.toml`.

## Licence

[MIT](LICENSE)
