# The Bloom Swarm (TheBloomSwarm.dll)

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

- AI turrets, missiles and the HUD do not see the swarm yet. That needs the pack carrier unit (next build).
- Multiplayer: the swarm runs on the host only and clients see nothing.
- Spitters, breath attacks and flyers.
- The creature mesh is a placeholder built in code. The real Skitter mesh and its baked animation replace it later.

## Building

Copy these from the game into `lib\`: `NuclearOption_Data\Managed\` Assembly-CSharp, Mirage, UnityEngine, UnityEngine.CoreModule, PhysicsModule, IMGUIModule, InputLegacyModule, TextRenderingModule, Unity.Collections, netstandard; `BepInEx\core\` BepInEx and 0Harmony. Then run `dotnet build -c Release`.
