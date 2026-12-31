# Kinesis · 律动

Kinesis is an independent movement and idle system for the CN build of Dalamud. Original code and modifications © 2026 pascalial98-hue. Kinesis code is distributed under the GNU Affero General Public License, version 3 or later. See [LICENSE.txt](LICENSE.txt). It is provided without warranty.

Kinesis grew out of SweetPie Motion 5.5.1.0. It embeds motion banks, separates the performance timeline from game idle events, uses local rendering and audio, and leaves ground footstep playback to the game. During the staff ride it suppresses recognized footsteps of the local airborne character.

## Terrain adaptation

Adapted from Living World 0.1.2.0 and [Lightwarden's Dalamud plugin](https://github.com/hbyunjoe/FFXIV-Lightwarden/tree/99799a2703bb385001b106bbb3d6cfd0a5f6db2a/plugin) by hbyunjoe, Copyright (C) 2026. The adapted files retain their SPDX-License-Identifier notices. See the [upstream licence](https://github.com/hbyunjoe/FFXIV-Lightwarden/blob/99799a2703bb385001b106bbb3d6cfd0a5f6db2a/LICENSE.md).

On 2026-12-19 we ported FootIk.cs and Steps.cs to TerrainLayer.cs and TerrainPose.cs. FootIkMath.cs contains the two-bone and support planning math. StepState.cs implements the stair filter. WorldGround.cs, WorldGroundMath.cs, GroundMaterials.cs and TerrainCompatibility.cs handle geometry, material lookup and compatibility checks. Changes include local pose staging, removal of draw-offset stores, same-frame pelvis compensation, animated knee direction, visual support gating, and checks for other terrain controllers. We also added predictive support in StairFoot.cs, replaced the stair classifier, and refined per-joint limits.

On 2026-12-20 Kinesis added checks for compatible bodies, per-kit visual height adjustment after terrain adaptation and a separate settings interface.

## Media

Kelubi (小刻), Gilberta (洁尔佩塔), Zhuang Fangyi (庄方宜), Rossi (洛茜) and related character artwork, source motion, performance audio and prop designs are from *Arknights: Endfield* (HYPERGRYPH and the respective rights holders). FINAL FANTASY XIV and its associated marks belong to SQUARE ENIX. The code licence does not grant rights to third-party material, including the media in all four runtime sets, the character art in the panel atlas and the corresponding previews. This fan project is unaffiliated with the original developers.

代码许可仅适用于代码。小刻、洁尔佩塔、庄方宜及洛茜等相关素材与图像归各自权利人所有。本项目为非官方作品。

Source and versioned releases are available at [pascalial98-hue/Kinesis](https://github.com/pascalial98-hue/Kinesis).
