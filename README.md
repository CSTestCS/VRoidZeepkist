# VRoid Zeepkist

A client-side mod for the Steam version of **Zeepkist** that replaces your soapbox driver with any
**VRoid / VRM avatar**. The avatar keeps its own proportions and is scaled to the height of the
default Zeepkist character.

Bonus **On Foot** mode: the soapbox is hidden and your avatar walks / runs / falls along with it,
driven by **Mixamo** animations you provide.

## Download & install (players)

Grab a zip from [`release/`](release/):

| File | Use it when |
|---|---|
| `VRoidZeepkist-1.0.2-with-BepInEx.zip` | You have never modded Zeepkist (includes the BepInEx 5 mod loader) |
| `VRoidZeepkist-1.0.2.zip` | You already have BepInEx / Modkist / ZeepSDK mods |

1. Steam → right-click Zeepkist → *Manage* → *Browse local files*.
2. Drag everything from the zip into that folder.
3. Put your `.vrm` in `Zeepkist\VRoidZeepkist\Avatars`.
4. Start the game and press **F8**.

No command prompt, scripts or extra tools are needed. See [`package/README.txt`](package/README.txt) (also inside the zip)
for the full player guide and [`package/Animations-README.txt`](package/Animations-README.txt) for Mixamo animations.

## Features

- Loads **VRM 0.x and VRM 1.0** files directly at runtime (VRoid Studio exports, VRoid Hub downloads):
  skinned meshes, blend shapes, textures, cut-out / transparent / double-sided materials.
- **Height matching**: the default character's standing height is measured live and the avatar is
  scaled uniformly to it (proportions untouched). Adjustable with a multiplier or an absolute height.
- **Seated mode**: the avatar's hips, arms (including the "arms up" move), legs and head follow the
  default character, and it follows the ragdoll when you crash. Optional Mixamo *Sit* clip for the base pose.
- **On Foot mode**: idle / walk / run / sprint blending by speed (the speed of each clip is adjustable
  in the menu, with a live readout of your speed and the playing clip), playback rate matched to speed,
  fall clip when airborne, faces the travel direction, sticks to the track surface (loops included).
- **VRM spring bones** (hair, skirts) with colliders, and automatic blinking.
- In-game **F8 menu**: choose avatar, mode, height, toggles, open the avatar / animation folders.
- **Materials editor**: per-material transparency, glow, brightness, tint, shininess, back faces,
  trimming and hiding, applied live and saved to `VRoidZeepkist/AvatarConfigs/<avatar>.cfg`,
  which loads automatically with that avatar. Glow now only appears where the avatar has a glow map
  (this fixes VRoid hair that glowed).
- **Footsteps** in On Foot mode: a step whenever a foot lands, with a slightly different pitch per
  foot plus small random variation. Sounds: Sneakers (road, default), Hard shoes, Heels, Boots,
  Barefoot, Soft ground (all synthesized, heel + toe impacts with sole resonances) or Custom `.wav`
  files from `VRoidZeepkist/Footsteps`. Played through the game's FMOD SFX bus.
- **Other players as avatars** (optional): every online player gets a random avatar from your
  Avatars folder, in the same mode as you. Visual only, on your screen only.

## Multiplayer safety

Everything is visual and local:

- Your own avatar touches only `SetupCar` objects (local players). With "other players as avatars"
  on, online players' models are only hidden from rendering on your client; their game objects,
  positions and network data are read, never changed.
- The default character is hidden with `Renderer.forceRenderingOff` on this client only; the game's
  own `enabled` state, physics, colliders, inputs and network data are never changed.
- The avatar has no colliders or rigidbodies and lives outside the car hierarchy.

Other players keep seeing the normal Zeepkist character.

## How it works

| Area | File |
|---|---|
| Plugin, config, F8 menu, local-car discovery | `src/Plugin.cs` |
| GLB / VRM parsing (Unity-free) | `src/Formats/Gltf.cs`, `src/Formats/VrmData.cs`, `src/Formats/Json.cs` |
| FBX (binary + ASCII) parsing, Mixamo skeleton & curves (Unity-free) | `src/Formats/FbxReader.cs`, `src/Formats/FbxAnimation.cs` |
| Building the Unity avatar, materials | `src/Avatar/VrmBuilder.cs`, `src/Avatar/ShaderSet.cs` |
| Avatar instance, spring bones, humanoid helpers | `src/Avatar/*.cs` |
| Mixamo → humanoid muscle-space baking | `src/Animation/*.cs` |
| Reading the default character / ragdoll, posing the avatar | `src/Game/GameRig.cs`, `src/Game/AvatarDriver.cs` |

Mixamo clips are retargeted through Unity's humanoid muscle space (`HumanPoseHandler`): the Mixamo
skeleton is rebuilt from the FBX, straightened into a T-pose, baked to muscles at 30 fps, and applied
to the VRM's own humanoid avatar, so any VRM proportions work.

Zeepkist's driver is not a Mecanim humanoid (a body plus separate arm/leg pieces), so seated mode
measures the game character's shoulders, hands, hips, feet and head every frame and poses the VRM
with two-bone IK using *directions* and *relative reach* rather than absolute positions — that is what
lets an avatar with completely different proportions mirror it.

## Building (developers)

Requires the .NET SDK (6+). References come from NuGet (`BepInEx.Core`, `Zeepkist.GameLibs`), nothing is
copied from a game install.

```
dotnet build src/VRoidZeepkist.csproj -c Release
tools/package.sh /path/to/extracted/BepInEx_win_x64_5.4.23.2   # builds both zips into release/
```

## Notes / limitations

- The game's own shaders are used (mods cannot ship compiled shaders without the Unity editor), so
  avatars are rendered with Unity's Standard shader (or unlit, toggle in F8), not MToon outlines /
  toon shading. Fully transparent parts of cut-out textures are trimmed from the mesh so they look
  right even if the game build lacks transparent shader variants.
- Mixamo `.fbx` only (FBX Binary, FBX for Unity, or FBX ASCII). Use "In Place" for walk/run clips.
- Fine-tuning knobs (seat offset, arm reach, walk/run speeds, menu key) are in
  `BepInEx/config/com.vroidzeepkist.avatar.cfg`.

## License

MIT (this mod). The `-with-BepInEx` zip redistributes unmodified BepInEx 5 under LGPL-2.1.
VRM avatars and Mixamo animations are subject to their own licenses / terms.
