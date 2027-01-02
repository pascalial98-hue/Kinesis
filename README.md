<p align="center"><img src="docs/icon.png" width="96" alt="Kinesis"></p>

# Kinesis · 律动

为日常移动和站立待机换一套动作。输入 `/kinesis`，从左侧选择 **小刻 · Kelubi**、**洁尔佩塔 · Gilberta**、**庄方宜 · Zhuang Fangyi** 或 **洛茜 · Rossi**。四套动作均包含移动、转向、跳跃与循环待机，角色外观保持原样。

首次加载时，Kinesis 在后台将内置资源解压到 `%LOCALAPPDATA%\Kinesis\Assets`，请预留约 320 MB 的缓存空间。准备期间使用游戏原生动作。输入 `/kinesis` 可查看进度，关闭窗口不会打断解压。后续加载校验并复用缓存，资源全部随插件提供，无需另外安装解压软件。遇到 K07 可检查磁盘空间和目录权限，点击「重试」或复制诊断信息。

**国服 DX11 · Dalamud API 15 · 默认本机显示 · 中文界面**

![庄方宜套装与化雷疾行开关](docs/zhuang.png)

## 从卫月安装

1. 在卫月的「设置 → 实验性 → 自定义插件仓库」中添加下面的地址，点「+」并保存。
2. 在插件安装器中搜索 **Kinesis**，安装后输入 `/kinesis`。
3. 从左侧选择一套动作。窗口会记住上次选择。

```text
https://raw.githubusercontent.com/pascalial98-hue/Kinesis/main/repo.json
```

**从开发版切换**　先停用同名开发插件并关闭其自动加载，再装商店版。两版共用配置标识，请保留原有设置。旧版 SweetPie Motion 和对应的站立移动、抬爪待机模组也应停用。

## 四套动作

**洛茜**　选择第四张卡片或输入 `/kinesis kit 4`。持续步行或慢跑时偶尔会跳几步，套装内可单独关闭「轻快跳步」。站定后有旋刀待机演出。

**庄方宜**　站定后展开投影，悬坐时会和小兽互动。地面连续疾跑约 3 秒后，角色在本机画面里化作雷光。快速折返时雷光延续，停步或结束疾跑时从雷光中跃出落地。右上角的「化雷疾行」默认开启，可单独关闭。化雷本身不追加移动输入。

**洁尔佩塔**　连续疾跑满 3 秒后自动侧坐上杖，转向时法杖跟随身体。停止移动或结束疾跑时，她会从杖上跳下来，接回站立、慢跑或步行。乘杖只改变本机画面，实际高度、移动速度和碰撞仍由游戏决定。游戏跳跃优先。尾巴沿用游戏动作。

![洁尔佩塔套装](docs/gilberta.png)

**小刻**　站稳后进入抬爪待机，接着会张望、拿罐头和用刀开盖。移动或跳跃可中断演出。

![小刻套装及全局开关](docs/kelubi.png)

**拍照**　在动作播放时进入集体动作模式（GPose），自己的拍照分身会原地接续最近显示的动作。暂停时保留姿势和道具，恢复后继续。原生侧跑使用对应基础步态。拍照期间不会输出移动输入或进行地形修正。

**道具**　法杖、罐头和刀具等随插件提供。可使用 Penumbra 默认合集时，Kinesis 会临时登记专用路径，由游戏绘制实体道具。结束或打断演出后撤销登记，不改变装备和合集设置。未安装 Penumbra 或临时加载失败时，插件会自行绘制。

## Lightless 待机动作同步（实验）

默认关闭。使用 Penumbra 个人合集和 Lightless Sync 时，在顶部开启「Lightless待机动作同步」，并开启套装内的待机演出。四套共用此开关。只同步待机，移动、乘杖和化雷仍在本机显示。

- 支持与本机动作相同的 14 种体型。通过「变换姿势」选择站姿 01–06，男性高地之民使用 01–04。好友自己的角色种族不限。
- 本机遵循「站立等待」，好友按游戏站姿播放，进度可能不同。开启后本机待机衔接可能出现短暂停顿或跳变。**从第二轮起，双方都没有待机特效和音效。**
- 面板状态只反映本机情况。资源可能同步给多个配对方，关闭后对方仍可保留收到的文件。Penumbra 中的同步资源由插件管理，无需手动启用。

## 装备联动与宏

输入 `/kinesis`，打开顶部「装备联动」。每条规则包含一组 FF14 装备套装编号和一套动作。输入 `1、3、8-12`，选择洁尔佩塔并保存，这七个编号就会共用一条规则。可编辑和删除已有规则。编号范围是 1 到 100，按角色分别保存。一个编号只能归属一条规则，遇到重复请先编辑原规则。

联动读取游戏当前装备套装的编号，同职业的不同套装也能分别绑定。重排编号后，规则仍跟随编号。登录、重新启用或换装后，如果有匹配的规则，插件会自动切换动作。未绑定的编号保留当前动作。使用宏或点选卡片后，选择会保持到下一次切换装备套装。插件不会帮你换装。

| 游戏宏中可直接使用的指令 | 效果 |
|---|---|
| `/kinesis kit 1` | 小刻 |
| `/kinesis kit 2` | 洁尔佩塔 |
| `/kinesis kit 3` | 庄方宜 |
| `/kinesis kit 4` | 洛茜 |
| `/kinesis 洁尔佩塔` | 按角色名选择，也可以用 `kelubi`、`gilberta`、`zhuangfangyi`、`rossi` |
| `/kinesis auto` | 立即应用当前装备的绑定 |
| `/kinesis bind 1,3,8-12 2` | 新增一条绑定到洁尔佩塔的规则。宏内的编号之间不要加空格 |
| `/kinesis unbind 8` | 只移除编号 8，保留同一规则中的其他编号 |
| `/kinesis off`、`/kinesis on` | 暂停、启用。暂停期间可以维护规则，切换动作前需要重新启用 |
| `/kinesis help` | 在本机聊天栏查看指令说明 |

![装备套装编号与动作套装的绑定规则](docs/gearsets.png)

## 日常使用

- 点击右上角的「−」，面板会缩成随套装变色的悬浮 K 图标。拖动图标调整位置，单击图标或输入 `/kinesis` 即可展开。收起和展开都有过渡动画。
- 面板与图标分别记住本次运行中的位置。收起时保留装备联动草稿。出现红点时，展开面板即可查看并复制诊断信息。
- 拖动标题栏可将面板移出游戏画面，超出部分自动裁切。露出的标题栏可拖回，双击标题栏空白处可让面板回到中央。

| 控件 | 效果 |
| --- | --- |
| 左下角全局开关 | 暂停时交还动作控制，界面退回黑白首页。恢复后载入上次的套装和设置 |
| 惯性移动 | 开启后，非战斗收步和折返会短暂延续或延后移动输入，实际位移可能随之改变。希望松键立即交还控制时可以关闭 |
| 高度微调 | 每套动作单独保存。拖动滑杆或点加减，范围 ±10 厘米，步进 0.1 厘米。正值抬高，负值降低，右侧箭头归零。仅调整显示姿态 |
| 待机演出 | 站定后自动进入，移动或跳跃打断。站立等待可调 1 至 15 秒 |
| 演出与飞行音量 | 音量可调 0 至 100%，跟随游戏音量与后台播放设置。脚步声沿用游戏原声，乘杖离地时跳过确认属于本机角色的脚步声 |

`/kinesis` 打开或关闭设置。窗口关闭不影响运行。`/kinesis off` 暂停，`/kinesis on` 恢复。

**发型和衣摆**　移动、跳跃和待机时沿用游戏原生物理。长发、裙摆的摆动取决于外观本身的骨骼与权重。上下台阶时，前方和侧面的衣摆仍会随抬腿适当让位。

**左右折返**　面向左右移动时，快速反按 A、D 会像 W、S 一样完成转身。使用横移绑定时，转身后接回横移。改键后按游戏绑定的方向识别。

**八向换键**　从 W 经 W+A 转到 A 时，脚下方向立即改变，身体和重心平滑跟上。关闭「惯性移动」后，这段视觉过渡仍然保留。

<details>
<summary>查看初始页与暂停页</summary>

![首次打开](docs/library.png)
![全局暂停后](docs/paused.png)

</details>

## 切换遇到问题

如果本机站着没动，待机却突然从头播放，请记下发生时间，在卫月的 `dalamud.log` 中搜索 `Kinesis idle reset`。这行记录了中断原因、帧耗时（`dtMs`）、丢失采样的时长（`gapMs`）、套装、体型与演出进度。`Kinesis idle keep` 表示保住了待机进度。连续同类事件会合并，`suppressed` 是省略的条数。反馈时附上前后约 10 秒的 Kinesis 日志即可。

本机静止时，短暂读不到站姿或骨架会保留最多 250 毫秒的进度。角色、模型或骨架实际更换时会重新识别。单独出现 `terrain paused` 只表示暂停地形修正。

输入 `/kinesis`，在窗口下方点击 **复制诊断信息**，再粘贴给作者。请附上出错前做的操作，例如「换装备时进了拍照模式」。复制内容包含时间、插件、卫月和 ClientStructs 版本、当前和目标套装、等待状态、异常类型及插件内部调用位置。不会自动发送，不包含账号、角色名、文件路径或完整日志。

| 错误码 | 可以怎么处理 |
| --- | --- |
| K01 动作更新异常 | 先复制诊断信息，再到卫月插件管理器停用并重新启用 Kinesis。只切换插件内的全局开关无法恢复 |
| K02 切换失败 | 已保留原套装，可重新选择。若再次失败请反馈 |
| K03 装备列表读取失败 | 可以手动切换。重新加载插件后再试装备联动 |
| K04 套装准备超时 | 稍后重试。若仍然超时，请反馈并重新加载插件 |
| K05 未确认装备编号 | 等切图或拍照结束后，手动选套装或输入 `/kinesis auto` |
| K06 卫月组件与动作接口不匹配 | 请复制诊断信息反馈，检查卫月和 Kinesis 更新。无需手动替换卫月组件 |
| K07 资源准备失败 | 检查本地磁盘空间和缓存目录权限，点击「重试」或复制诊断信息 |

## 兼容性

- 支持 Midlander 系兼容骨架。14 种身体骨架已通过离线映射检查，实机验证以 0801 为主。0901、1101、1201、1501 使用原生动作。脚型、鞋底和自定义身形可能需要微调。
- 无需安装外部动作模组、Customize+ 或 Penumbra。角色造型不随套装改变。面部骨骼不匹配时保留游戏表情。待机同步需另行开启。
- 日常地面移动可用。战斗、拔刀、骑乘、游泳、过场等状态交还游戏处理。地面 IK 另有国服客户端版本和冲突检测，检查未通过时跳过贴地。当前贴地适配版本为 `2026.11.25.0000.0000`。
- 默认仅在本机显示。启用惯性移动产生的位移按游戏正常移动处理。

## Build and checks

Kinesis is a local movement and idle animation system for FFXIV CN. Add the feed above to the custom plugin repositories, install **Kinesis**, then use `/kinesis`. The global switch is at the bottom left. Disable the development copy before installing from the feed. Inertia can affect actual movement timing outside combat.

Use PowerShell 7, .NET SDK 10, Windows x64 and a matching Dalamud CN API 15 development directory. The runtime data, UI atlas and compiled shaders are included. The build uses local Dalamud references and does not redistribute the host libraries.

```powershell
./build.ps1
```

If you change the compressed source assets or the packer, regenerate the bundle with `python Packaging/pack.py` (Python 3.11+ and NumPy). Players do not need Python.

Pass `-Dalamud` and `-DotNet` to override the default SDK paths. The script builds the plugin, checks the compiled interface, runs isolated ImGui and WARP tests and exercises XAudio2 with silent buffers. It writes `artifacts/Kinesis.zip` without touching an installed plugin. Maintainers can use `-UpdateFeed` to prepare the versioned release entry. The project does not upload anything during a build.

Code and third-party credits are documented in [NOTICE.md](NOTICE.md) and [LICENSE.txt](LICENSE.txt). The code licence does not extend to character art, motion or audio. This is an unofficial fan project.
