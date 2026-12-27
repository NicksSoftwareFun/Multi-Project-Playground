# The Bloom Swarm (TheBloomSwarm.dll) 0.2.0

BepInEx 5 plugin for Nuclear Option 0.35 that runs the small Bloom creatures as a swarm. Creatures are rows in arrays, drawn with GPU instancing. They have no GameObject, collider, Animator or AI of their own, so 800 of them cost far less than 800 stock vehicles. This code will move into TheBloom.dll before release.

## What 0.1.0 does

- Packs of 10 to 40 creatures follow the map's roads in a wide column. Every pack routed over a road makes that road cost 12% more for the next pack, so packs spread over parallel roads.
- The crowd is a sphere fluid: each creature is a 0.9 m sphere pushed apart from its neighbours three times a frame, one layer deep. Columns squeeze down to 5 m on bridges.
- Ground height comes from one batched raycast job per frame. Creatures swim at 35% speed in water.
- A pack attacks the nearest valid target inside 600 m. Otherwise it heads for the nearest target on the map. Valid targets are ground vehicles, buildings up to armour tier 4, containers, pilots on foot, and aircraft on the ground. Nothing above 6,000 m.
- Creatures take slots on the ground around a target's footprint and claw it. They never climb onto vehicles. Each attacking creature takes 10% off a vehicle's top speed, down to 15%. Claws deal 1.25 damage per second per creature, divided by (1 + armour tier).
- Vehicles moving faster than 5 m/s crush creatures under them.
- Bullets hit creatures through a hook on the game's bullet step, so gun runs work. HE shells of blast 0.3 and up splash nearby creatures.
- Every blast (bombs, missiles, shells, nukes) damages each creature by its own distance with the game's falloff. Hills block it.
- Worn-down packs merge with a neighbour. Groups of three or fewer with nothing to attack die off after 30 s. Chases give up after 60 s.
- Corpses lie for 25 s, then sink. Each corpse adds strength to a 20 m creep grid (numbers only; drawing the creep is separate work).

## Flocks (0.2.0)

- Skate flocks (40 by default) fly loose, about 14 m apart, head for the nearest target and circle it at 550 m.
- Each flock carries a hidden stock aircraft (CI-22 by default) so air defences detect and lock it. It has no colliders, no sound and no visible parts.
- Guns locked on a flock aim at one Skate and its lead, with the game's bullet drag and drop. Each gun keeps its Skate for 3 to 5 s or until it dies, and guns spread over different Skates.
- Proximity fuses on those rounds burst at the nearest Skate. Bullets and blasts damage each Skate on its own. Small flyers splat in the air into falling chunks.
- The Skate model's Fly clip is baked into 24 meshes inside the DLL.
- Shift+F8 spawns a flock 2.6 km from the nearest AeroSentry (or other target).

## Recording

Shift+F11 starts and stops recording JPEG frames (1280 wide, 30 fps of game time) into BloomFrames next to the game. Starting the game with `-bloomflockdemo 50` runs a flock demo by itself: once a mission is running it spawns a flock near an AeroSentry, films 50 s with a scripted camera, and writes done.txt beside the frames. Test mission: TEST - Bloom Flock vs AeroSentry (spectator, one AeroSentry and two trucks on the Heartland desert plain).

## Testing keys

| Key | Action |
|---|---|
| F9 | Spawn a wave on the ground where the camera looks |
| Shift+F9 | Remove every creature |
| F10 | Show or hide the Bloom Log |
| Shift+F10 | Start or stop automatic waves at the last spawn point (needs WaveInterval above 0) |

The Bloom Log shows the faction under attack, creature and pack counts, the swarm's frame cost in ms, kills by cause, and the targets being clawed with their armour tier and hit points.

## Settings

All in `BepInEx\config\nick.nuclearoption.thebloom.swarm.cfg` after the first run. LiveCap is 200. Set StressMode to true for the 800 cap. TargetFaction picks who the Bloom attacks; empty means the player's faction, or the faction with the most units when spectating.

## Not in 0.1.0

- AI turrets, missiles and the HUD do not see the ground swarm yet (flocks have a carrier, see above). That needs the pack carrier unit (next build).
- Multiplayer: the swarm runs on the host only and clients see nothing.
- Spitters and breath attacks. Flocks attacking ground units.
- The creature mesh is a placeholder built in code. The real Skitter mesh and its baked animation replace it later.

## Building

Copy these from the game into `lib\`: `NuclearOption_Data\Managed\` Assembly-CSharp, Mirage, UnityEngine, UnityEngine.CoreModule, PhysicsModule, IMGUIModule, InputLegacyModule, TextRenderingModule, Unity.Collections, netstandard; `BepInEx\core\` BepInEx and 0Harmony. Then run `dotnet build -c Release`.
