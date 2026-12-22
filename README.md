<p align="center"><img src="docs/icon.png" width="96" alt="Kinesis"></p>

# Kinesis · 律动

为日常走动和站立待机换一套动作。走路时转向、疾跑时收步，或者停下来，动作会跟着节奏衔接。首套 **小刻 · Kelubi** 已内置，包含移动、跳跃和带表情、道具与声音的循环待机。

**国服 DX11 · Dalamud API 15 · 本机显示 · 中文界面**

![小刻动作套装及全局开关](docs/kelubi.png)

## 从卫月安装

1. 在卫月的「设置 → 实验性 → 自定义插件仓库」中添加下面的地址，点「+」并保存。
2. 在插件安装器中搜索 **Kinesis**，安装后输入 `/kinesis`。
3. 首次打开时，从左侧点选「小刻」。之后会记住选择。

```text
https://raw.githubusercontent.com/pascalial98-hue/Kinesis/main/repo.json
```

**从开发版切换**　先停用同名开发插件并关闭其自动加载，再装商店版。两版共用配置标识，请保留原有设置。旧版 SweetPie Motion 和对应的站立移动、抬爪待机模组也应停用。

## 日常使用

| 控件 | 效果 |
| --- | --- |
| 左下角全局开关 | 暂停时交还动作控制，界面退回黑白首页。恢复后载入上次的套装和设置 |
| 惯性移动 | 开启后，非战斗收步和折返会短暂延续或延后移动输入，实际位移可能随之改变。希望松键立即交还控制时可以关闭 |
| 高度微调 | 每套动作单独保存。拖动滑杆或点加减，范围 ±10 厘米，步进 0.1 厘米。正值抬高，负值降低，右侧箭头归零。仅调整显示姿态 |
| 待机演出 | 站定后自动进入，移动或跳跃打断。可设等待 1 至 15 秒和演出音量 0 至 100% |
| 演出声音 | 跟随游戏主音量、音效、语音与后台播放设置。切回前台时，原片段仍在进行就从对应位置继续。脚步声由游戏播放 |

`/kinesis` 打开或关闭设置。窗口关闭不影响运行。`/kinesis off` 暂停，`/kinesis on` 恢复。

**发型和衣摆**　移动、跳跃和待机时沿用游戏原生物理。长发、裙摆的摆动取决于外观本身的骨骼与权重。上下台阶时，前方和侧面的衣摆仍会随抬腿适当让位。

**左右折返**　面向左右移动时，快速反按 A、D 会像 W、S 一样完成转身。使用横移绑定时，转身后接回横移。改键后按游戏绑定的方向识别。

**八向换键**　从 W 经 W+A 转到 A 时，脚下方向立即改变，身体和重心平滑跟上。关闭「惯性移动」后，这段视觉过渡仍然保留。

<details>
<summary>查看初始页与暂停页</summary>

![首次打开](docs/library.png)
![全局暂停后](docs/paused.png)

</details>

## 兼容性

- 支持 Midlander 系兼容骨架。14 种身体骨架已通过离线映射检查，实机验证以 0801 为主。0901、1101、1201、1501 使用原生动作。脚型、鞋底和自定义身形可能需要微调。
- 无需安装外部动作模组或 Customize+。角色造型不随套装改变。面部骨骼不匹配时保留游戏表情。道具和小特效只在本机绘制。
- 日常地面移动可用。战斗、拔刀、骑乘、游泳、过场等状态交还游戏处理。地面 IK 另有国服客户端版本和冲突检测，检查未通过时跳过贴地。当前贴地适配版本为 `2026.11.25.0000.0000`。
- 插件不提供跨客户端动画同步。启用惯性移动产生的位移按游戏正常移动处理。

## Build and checks

Kinesis is a local movement and idle animation system for FFXIV CN. Add the feed above to the custom plugin repositories, install **Kinesis**, then use `/kinesis`. The global switch is at the bottom left. Disable the development copy before installing from the feed. Inertia can affect actual movement timing outside combat.

Use PowerShell 7, .NET SDK 10, Windows x64 and a matching Dalamud CN API 15 development directory. The runtime data, UI atlas and compiled shaders are included. The build uses local Dalamud references and does not redistribute the host libraries.

```powershell
./build.ps1
```

Pass `-Dalamud` and `-DotNet` to override the default SDK paths. The script builds the plugin, checks the compiled interface, runs isolated ImGui and WARP tests and exercises XAudio2 with silent buffers. It writes `artifacts/Kinesis.zip` without touching an installed plugin. Maintainers can use `-UpdateFeed` to prepare the versioned release entry. The project does not upload anything during a build.

Code and third-party credits are documented in [NOTICE.md](NOTICE.md) and [LICENSE.txt](LICENSE.txt). The code licence does not extend to character art, motion or audio. This is an unofficial fan project.
