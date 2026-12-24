Modded Aircraft Mission Integration
A BepInEx 5 plugin for Nuclear Option (game 0.35).

When the game loads, the plugin finds every modded aircraft and matches it to the
stock aircraft closest to it in mass. In missions it then does two things:

1. Starting inventory. Each faction gets the same starting count of the modded
   aircraft as it has of the matched stock aircraft.
2. Factories. When a factory finishes building the matched stock aircraft, the
   faction also gets one of each modded aircraft matched to it.

Example: a light helicopter mod matched to the SAH-46 Chicane starts with the
Chicane's numbers and is built by Chicane factories.

INSTALL
Copy ModdedAircraftIntegration.dll into
  Nuclear Option\BepInEx\plugins\Modded Aircraft Mission Integration\
It works with aircraft added through Blueprinter. Only the host or server needs it
for the mission changes; clients see the results through the normal supply sync.

MATCHING
- Helicopters only match stock helicopters, and fixed wing aircraft only match
  stock fixed wing aircraft (Matching.SameKindOnly).
- Matching.WeightSource picks the mass used: PartsMass (default) is the mass the
  game adds up from the aircraft's parts, EmptyWeight is the number shown in the
  encyclopedia.
- Matching.Overrides sets matches by hand, as a comma separated list of
  ModdedKey=StockKey using JSON keys. The default is
  P220Primrose=EW1,UL2Airtrike=COIN.
- The BepInEx log lists every match, both masses for each aircraft, and every
  stock key.

MISSION OPTIONS
- MatchStartingInventory, MatchFactories: turn each part on or off.
- KeepMissionCounts: if a mission already lists a modded aircraft in a faction's
  starting inventory, the mission's number is kept.
- MatchRestrictions: if a mission restricts the stock aircraft for a faction, the
  modded aircraft is restricted too.

The config file is BepInEx\config\nick.nuclearoption.moddedaircraftintegration.cfg,
created on first launch.

BUILD
dotnet build -c Release in plugin\. The project reads the game DLLs from the
default Steam install folder, or from plugin\lib if you copy them there.
