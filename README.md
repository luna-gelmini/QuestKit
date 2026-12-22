# QuestKit

![QuestKit](Documentation~/header.png)

A Quest Planner for VRChat avatars. It looks at a PC avatar, works out the best Quest version of
each part, shows you why, and lets you change anything before it builds a separate Quest copy.

The PC avatar is never modified. The only thing added to it is an editor-only component that
remembers your choices, and it is stripped on upload.

## Requirements

- Unity 2022.3 with the VRChat Avatars SDK 3.7 or newer (tested on 3.10)

## Install

- **VRChat Creator Companion (recommended):** open https://vpm.ladyluh.dev/ and press
  **Add to VCC** (or add `https://vpm.ladyluh.dev/index.json` under Settings →
  Packages), then add **questkit** to your project. VCC keeps it updated.
- **.unitypackage:** download `QuestKit-<version>.unitypackage` from
  [Releases](https://github.com/luna-gelmini/QuestKit/releases) and drag it into Unity.
- **Git URL:** Window → Package Manager → **+** → *Add package from git URL* →
  `https://github.com/luna-gelmini/QuestKit.git`

## Use

1. Open **Tools > Quest Kit** and pick the PC avatar.
2. Press **Analyze**.
3. Pick a **target rank**. Very Poor is the default; Poor and above make the plan stricter.
4. Go through the plan. Every row shows the recommendation and the reason, and anything you change
   is marked and remembered.
5. Press **Apply**. A confirmation lists the meshes it will merge and any existing Quest texture
   sizes it will change, then it builds `<Name>_Quest` next to the PC avatar.

The header shows the projected value of each performance stat against the target, and which
limits make Quest remove things outright.

After a build the planner also shows:

- **Upload check:** the VRChat SDK's own Quest rating for the copy, category by category, plus
  anything that would block the upload (components or shaders Quest doesn't allow, missing
  scripts, empty material slots).
- **Preview:** the PC avatar and the Quest copy side by side, full body and face. Areas that came
  out much brighter (red) or darker (blue) on Quest are outlined, with a one-line summary.
- **Build report:** triangles, material slots, PhysBones, contacts and parameter cost, next to the
  previous build's numbers.
- **Expected vs result:** after each build, compares what the plan promised with what came out
  (triangles, slots, PhysBones, download size) and the Quest copy with the PC avatar (visemes,
  blinking, animation targets, bone positions, view point, height, PC materials left in the upload).
  Both are also photographed from the front and compared by colour, and bent into four poses to
  find vertices that lost their bone.
  Anything that doesn't match is listed with both values. Synced parameters are compared too:
  VRChat matches them between PC and Quest by their place in the list.
- **Check every Quest copy in this scene:** the same comparison for copies you already built,
  without rebuilding them (... menu, or the button shown before you press Analyze).
- **What takes up space:** after measuring the real size, every texture, mesh, animation and sound
  in the Android bundle by unpacked size, and the total against VRChat's 40 MB unpacked limit.
- **Build to fit:** rebuilds until the measured download size fits a target in MB. It first turns on
  mesh compression (Medium, then High for hidden meshes), then lowers textures, and only then
  reduces triangles.
- **Keep my edits:** change the Quest copy by hand (delete or toggle objects, move bones, swap
  materials, set shapes, remove components) and every rebuild re-applies those changes. Each edit
  is listed and can be forgotten one by one.
- **Restore texture sizes:** the original Quest (Android) settings of every texture questkit
  changed are saved before the first build; this button puts them back.

## What it decides

| Part | What it measures | Options |
| --- | --- | --- |
| Materials | Shader, how much of the texture is actually clear, brightness, emission | Toon Standard, Toon Standard (Outline), Toon Lit, MatCap Lit, Additive, Multiply, any other VRChat/Mobile shader, Drop |
| Textures | Surface area each texture covers, how much of it is on the head | 128 to 2048, or Auto |
| PhysBones | How many vertices each one moves, bone count, colliders | Keep, thin or remove |
| Contacts | Whether a receiver's parameter is used by any animator | Keep or remove |
| Triangles | Mesh detail, how much of each mesh is on the head, viseme/blink shapes | Target count, split across meshes |
| Meshes | Which meshes are toggled by the same things, which shape keys and bones nothing uses | Merge, strip blend shape normals, remove unused shape keys and bones |
| Atlas | Which materials share Quest settings, whether their UVs tile | Combine into one texture or not |
| Components | Lights, cloth, cameras, audio, physics, particles, Unity constraints, custom scripts | Remove or keep |

How it decides:

- **See-through materials:** Quest has no alpha blending. Bright or glowing parts become Additive,
  dark overlays (shadows, blush, lines) become Multiply, and the texture is baked to suit that
  shader. A material only marked transparent but with a solid texture converts to Toon Standard,
  and so does a mostly solid cutout (a face or fur with clipped edges), so it doesn't turn
  see-through. Glow only counts when the source shader has emission turned on.
- **Poiyomi looks:** Flat lighting maps to a flat ramp and a weak shadow strength to a very soft
  one. The stronger of the first two matcaps carries over; its mixed part is weighted by the surface
  colour, as Poiyomi's mixed mode is, so black cloth stays matte while hair keeps its sheen. Normal
  maps carry over only on lit (non-Flat) materials. Matcaps ship at 256 on Quest.
- **Masked glow:** Quest shaders have no emission mask, so Poiyomi and lilToon glow with a mask is
  baked into one emission texture with its colour and strength. A matcap in full replace mode
  replaces the surface on Quest too.
- **Pose test:** pick a pose under the live preview (VRChat's, GoGo Loco's if it is in the project,
  or the avatar's own) to see how both versions bend, with an optional floor. On the Result tab the
  right half is the copy you built. PhysBones don't move in the preview.
- **PC colour toggles:** FX layers that only animate PC shader settings with no Quest
  equivalent (Poiyomi decal alpha, hue shift, decal colour) are removed from the Quest copy, with
  their menu controls. Their synced parameters stay, so PC and Quest keep syncing. The first hue radial becomes a colour radial: those meshes
  get a brightened texture and a darker material colour, so the default look is unchanged and the
  radial tints them through a hue wheel. Turn off with *Replace PC colour toggles*.
- **Poiyomi decals and alpha masks:** enabled decal slots (any blend mode, position, scale,
  rotation, decal mask channel) are baked into the Quest base texture. Poiyomi's alpha mask counts
  when judging see-through parts, so masked lashes become a Multiply overlay instead of a solid
  sheet. A dark see-through part with only a faint glow (an iris) becomes Multiply, which keeps its
  colour over a white eye; Additive would wash it out.
- **Layered surfaces:** a surface lying directly on another (decals, makeup, clothing over skin) is
  lifted slightly along its normals so it doesn't z-fight on Quest.
- **Texture sizes:** the budget comes from the 10 MB Quest download limit minus the meshes. Every
  texture starts small and the one with the most surface per pixel is doubled until the budget is
  spent. Face textures start at 1024. Sizes are set as Android overrides, so the PC build keeps
  full resolution. A texture that is one colour everywhere ships at 32.
- **Duplicates:** textures with identical files and import settings, and Quest materials that came
  out identical, are shared. Materials stay apart when Modular Avatar's Material Swap is used.
- **PhysBones:** above the Poor limits Quest disables every PhysBone, even on a Very Poor avatar.
  The planner picks the set that moves the most of the mesh within those limits, counting the
  extra endpoint bone VRChat adds to every chain end. Three or more sibling chains with the same
  settings become one PhysBone. A PhysBone with
  several parallel chains (hair strands, skirt panels) can be thinned: every other chain leaves
  the simulation and copies its neighbours through rotation constraints, which roughly halves its
  bones. Collision checks are shared out so each PhysBone first gets its most useful collider
  (floors first), and left/right colliders are only kept in pairs.
- **Contacts:** receivers that drive an animator parameter come first, then senders. Receivers
  nothing listens to are dropped.
- **Atlas:** Toon Standard materials with the same shading settings are packed into one texture
  (glow goes into a second, half-resolution one). Recommended when it costs no resolution, or when
  the target rank needs fewer material slots.
- **lilToon looks:** matcap, rim light and normal maps carry over to Toon Standard, shadows-off
  materials get a flat ramp, and extra main texture layers are baked into the base texture.
- **Animations:** the Quest copy gets its own controllers and clips wherever the PC ones would
  break: lilToon glow animation (remapped to Toon Standard), material swaps (pointed at the Quest
  materials) and curves on merged meshes. This covers the descriptor and Modular Avatar and
  VRCFury components.
- **Swapped-in materials:** a material that is on no mesh but appears in an animation, a Modular
  Avatar Material Setter or Swap, or a VRCFury material action gets a Quest version too.
- **Triangles:** a built-in simplifier collapses edges by quadric error. Surviving vertices keep
  their UVs, weights and shape keys; UV islands are never torn; viseme and blink vertices are
  locked; and no collapse may move the surface more than 0.4% of the mesh size, so a mesh stops
  short of its share rather than losing parts. The target is split so head meshes keep the most.
- **Unused shape keys and bones:** shape keys no animation, viseme, blink or shape changer uses are
  removed (ones turned up are baked in first). Bones that deform nothing and that no component,
  PhysBone or animation needs are dropped from the bone count and deleted.
- **Mesh size without decimation:** Quest meshes lose tangents when no material uses a normal map,
  and extra UV sets and vertex colours the Quest shaders don't read. Unity mesh compression
  (default Medium) is then set on the generated meshes; PC mesh assets are never touched. Medium
  keeps positions practically exact, UVs within a pixel at 1024 and normals within about 5°. An
  optional High setting for meshes hidden by default saves a little more (about 0.1-0.6% shape
  error, up to 3 px UV, about 11° normals). Meshes whose open edge meets another mesh's (a separate
  head and body at the neck) stay uncompressed so no crack opens, and any renderer can be excluded
  by hand. Compression only happens in the built bundle, so the preview can't show it: each build
  packs the compressed meshes into a throwaway Windows bundle, loads them back and reports the
  largest position, UV and normal change per mesh in the Meshes tab and the Console.
- **Merging:** meshes are only grouped when the same toggles control all of them, so toggles keep
  working. A mesh whose material is swapped by an animation, or a second mesh with animated blend
  shapes, is left out. Merging also combines slots that share a material.

## Limits

- The download size is an estimate until you press **Measure real size**, which builds the Quest
  copy as an Android bundle (no platform switch). Modular Avatar and VRCFury don't run in that
  build, so what they add at upload isn't counted.
- Animated material properties other than lilToon glow only get a warning.
- Scripts that change the Quest copy after a build should pass those steps to
  `QuestBuilder.Build(plan, afterBuild)`, so they aren't recorded as hand edits.

## License

MIT

## Support

If this tool helps you, you can support me on [Ko-fi](https://ko-fi.com/luna_wolf).
