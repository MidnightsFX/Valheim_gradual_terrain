# Gradual Terrain

The goal of this mod is to help enforce terrain modifications which prevent frequent pits or earth walls which tend to be the optimal way to fortify a base or trap and kill a creature.

Additionally, this mod provides configuration that allows you to control what that slope limitation is AND how high/low terrain modifications can go.

## Smooth Terrain Changes

Digging down lowers terrain to ensure it forms a gradual decrease.

![DigDown](https://github.com/MidnightsFX/Valheim_gradual_terrain/blob/master/resources/GradualTerrain_LowerOre.gif?raw=true)

Increasing terrain raises nearby terrain to prevent earthen walls

![DigDown](https://github.com/MidnightsFX/Valheim_gradual_terrain/blob/master/resources/GradualTerrain_Raise.gif?raw=true)


## Pickaxe range

Hold `Left Alt` and scroll while holding a pickaxe to choose how far each swing smooths the ground around it: small for a narrow shaft, large for a wide slope. The range is shown with the attack key hints and is saved with your character.

- The server's `AdjustmentRange` is the furthest a player can choose
- Servers can turn this off for everyone with `EnablePickaxeRangeScroll`; everyone then digs with the server's range
- The key can be changed with `PickaxeRangeModifierKey`. With `None` the scroll wheel alone changes the range, and no longer zooms the camera while you hold a pickaxe


## Voxheim

With [Voxheim](https://thunderstore.io/c/valheim/p/Voxheim/Voxheim/) installed, a pickaxe digs a sphere around the spot it hits, so you can dig into walls and make tunnels.

- `VoxheimDigRadius` sets the size of the sphere; players can scroll theirs smaller in the same way as the pickaxe range
- Install both mods on the server and on every player's game
- Voxheim's own surface dig (holding run while swinging) works as before
- The height limits, slopes and smoothing below do not apply to ground dug with Voxheim


## Configuration

- Configurable Height limits for digging/raising ground
	- Optional: Every biome can be configured separately, allow razing mountains, but prevent turning the plains into an ocean

- Configurable influence for gradual digging
	- Radius impacted by raising or lowering terrain is configurable
	- Min/Max slopes are configurable (default always walkable)


## Need help? Chat about the mod?

[![discord logo](https://i.imgur.com/uE6umQE.png)](https://discord.gg/Dmr9PQTy9m) [![github logo](https://i.imgur.com/lvbP5OF.png)](https://github.com/MidnightsFX/Valheim_gradual_terrain)

<!--
AI_Assisted_Creation: This assembly was partially or fully created with the assistance of generative AI (Claude Code, using Anthropic's Claude models).
AI_Model_Vendor: Anthropic
-->

---

If you enjoy my mods donations are appreciated. My mods will never be paid and donations are not required.

<a href="https://ko-fi.com/midnightsfx"><img height="36" src="https://storage.ko-fi.com/cdn/kofi2.png?v=3" alt="Support me on Ko-fi"></a>
