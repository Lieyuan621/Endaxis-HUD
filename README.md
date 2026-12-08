# Endaxis HUD

Endaxis HUD 是一个配合 Endaxis 时间轴使用的游戏内悬浮提示工具。打开 `.endaxis-hud` 提示包后，可以按原时间轴播放动作，也可以在练习模式中按实际输入逐步推进。动作与干员图标随提示包导入。

## 快速开始

1. 在 Endaxis 时间轴中打开「文件 → 导出」，选择「导出 HUD 提示包」。
2. 下载 Windows x64 便携包，解压后双击 `Endaxis-HUD.exe`。发布包已包含 .NET 运行时。
3. 点击「打开提示包」，选择导出的文件。拖动顶部的方案名称可调整浮窗位置或移到另一台显示器。游戏内使用时可先将游戏设为无边框窗口模式。
4. 在顶部选择「定时播放」或「按键练习」，再点击「播放」开始。右上角的「鼠标穿透」可让游戏继续接收鼠标操作。

后台键鼠与 XInput 手柄输入、鼠标穿透、全局快捷键及屏幕识别目前支持 Windows。

键位、布局等偏好保存在 `%LOCALAPPDATA%\Endaxis HUD\preferences.json`，倒计时参考图样保存在同目录的 `countdown-reference.json`。更换程序版本或移动 EXE 后，同一 Windows 账号会继续使用这些设置。

## 播放与练习

| 模式 | 轨道如何推进 |
| --- | --- |
| 定时播放 | 开播等待结束后，提示随时间轴滚动。窗口宽度越大，能预看的时间越长。可选择单行或按干员分行。 |
| 按键练习 | 动作按顺序在单行等距排列，识别到对应输入后推进。可用左右箭头跳到上一项或下一项。 |

定时单行会为每个动作留出独立位置。相邻动作相隔 0.1 秒以内时用细线相连，当前动作按原定时刻突出。浅蓝色圆形提示表示下落攻击，红色圆形提示表示处决。轨道默认按屏幕可用高度和行数调整。可在「设置」里输入每行高度，或拖动轨道底边中央的手柄。「自动」可恢复随屏幕调整。

「设置」里可切换键盘键位、手柄键位或动作名称标签，并调整最短预看时长、开播等待、匹配容差和显示内容。悬浮窗默认全宽，也可以切换到「居中 80%」，给屏幕两侧留出空间。轨道默认不透明度为 50%，输入 `0` 可隐藏底色。精简模式在判定线附近显示倒计时、下一动作和键位，省去资源条和时间刻度，保留轨道底色。设置保存在本机。

战技和终结技的键帽用描边区分属性。按住战技键准备释放终结技时，圆形图标外圈会显示长按进度。匹配到正确按键时会闪出白色圆环，已完成的提示会显示对勾。按键练习中，HUD 收到已绑定但与当前动作不符的输入时，当前键帽会短暂亮起浅珊瑚色描边。动作没有键帽时，描边会出现在技能图标外沿。

| 默认输入 | 对应操作 |
| --- | --- |
| 短按 `1`–`4` | 对应队伍槽位的战技 |
| 长按 `1`–`4` 或按 `Alt+1`–`Alt+4` | 对应队伍槽位的终结技 |
| `E` | 连携 |
| `F1`–`F4` | 切换到对应队伍槽位 |
| 鼠标左键 | 普攻 |

### 自定义战斗键位

在 HUD 的「设置 → 自定义键位」中，点击已有键位可以重录或清除，点加号可以添加绑定。录入组合键时先按住修饰键或肩键，再按主键，全部松开后完成。鼠标按键请在录入框内按下，手柄录入目前支持 Windows 上的 XInput 手柄。保存后，录制、练习判定和提示键帽共用这份设置，键帽优先显示第一组绑定。

战技键短按触发战技，长按可触发终结技。终结技也可以设置独立的组合键。设置保存在本机，已保存的录制带有各自的键位快照。

### Windows 全局快捷键

| 快捷键 | 操作 |
| --- | --- |
| `Ctrl+Alt+O` | 切换鼠标穿透 |
| `Ctrl+Alt+Space` | 播放或暂停 |
| `Ctrl+Alt+Home` | 回到开头 |
| `Ctrl+Alt+←` / `Ctrl+Alt+→` | 定时模式微调 0.25 秒，练习模式前后移动一步 |
| `Ctrl+Alt+R` | 重新读取当前提示包 |
| `Ctrl+Alt+F10` | 开始战斗录制或停止并保存 |
| `Ctrl+Alt+Q` | 退出 HUD |

开启穿透后，将鼠标移到浮窗范围内即可唤出控制栏。

## 录制战斗按键

Windows 上点击 HUD 顶部的「录制」，可选择保存目录并开始录制。也可使用 `Ctrl+Alt+F10`，录制功能可以在未打开提示包时使用。开始录制会暂停 HUD 播放和倒计时识别。

切回终末地后，HUD 开始采集键鼠和 XInput 手柄输入。离开游戏窗口时暂停采集，回到游戏后继续。停止录制后，可将生成的 `.record.json` 文件拖入 Endaxis 时间轴。导入前，在编辑器里配好队伍和初始战斗状态。

默认保存目录是 `%LOCALAPPDATA%\Endaxis HUD\recordings`，可以在录制窗口更改。录制开始时从 HUD 设置读取战斗键位，并将当时的键位写入录制文件。

录制文件格式及输入采集沿用 [Endaxis Recorder](https://github.com/Lieyuan621/Endaxis-Recorder)，窗口使用 HUD 的 Avalonia 界面。

## 识别游戏倒计时

1. 将 HUD 移到游戏所在的显示器。打开提示包，切到「定时播放」并暂停，再打开「设置」中的「屏幕倒计时自动开播」。
2. 游戏倒计时出现时点击「框选图样」，选中下次倒计时还会出现的一小块固定图样。
3. 让 HUD 和其他窗口避开选区，再点击「开始识别」。如果选区内已有相同图样，程序会先等待它消失，随后连续两帧识别到图样时自动开播。

每次开始识别只触发一次自动开播。自动开播跳过手动开播等待，并补偿图样确认所耗的时间。选区和缩小后的灰度图样保存在本机。游戏分辨率、界面比例或倒计时位置变更后，请重新框选。

## 从源码启动

安装 .NET 10 SDK，在仓库根目录运行以下命令。也可在命令末尾加上 `-- "方案.endaxis-hud"` 直接打开指定提示包。

```powershell
dotnet run --project src/Endaxis.Hud.Desktop -c Release --artifacts-path artifacts/build
```

## 测试与构建

运行自动化测试。构建输出统一放在 `artifacts/` 下。

```powershell
dotnet test Endaxis-HUD.slnx -c Release --artifacts-path artifacts/build
```

在仓库根目录运行脚本即可测试并打包 Windows x64 便携版。ZIP 生成在 `artifacts/releases/`，解压后只有 `Endaxis-HUD.exe`。脚本会保留已有的同名 ZIP，请为新版本指定新的版本号。

```powershell
.\scripts\package-windows.ps1 -Version 0.1.0
```

可用命令行从[内置样例](examples/demo-plan.json)生成提示包、检查内容并演示定时和练习流程。重复执行 `pack` 时请使用新的输出文件名。

```powershell
New-Item -ItemType Directory -Force artifacts | Out-Null
dotnet run --project src/Endaxis.Hud.Cli --artifacts-path artifacts/build -- pack examples/demo-plan.json artifacts/demo.endaxis-hud
dotnet run --project src/Endaxis.Hud.Cli --artifacts-path artifacts/build -- inspect artifacts/demo.endaxis-hud
dotnet run --project src/Endaxis.Hud.Cli --artifacts-path artifacts/build -- demo artifacts/demo.endaxis-hud
```

## 项目结构

- [Endaxis.Hud.Core](src/Endaxis.Hud.Core) 负责验证、读取提示包，管理播放状态并比对倒计时图样。
- [Endaxis.Hud.Desktop](src/Endaxis.Hud.Desktop) 使用 Avalonia 显示浮窗，处理桌面输入和屏幕采集。
- [Endaxis.Hud.Cli](src/Endaxis.Hud.Cli) 提供提示包检查和命令行演示。
- [tests](tests) 包含核心逻辑测试和无窗口的桌面测试。

`.endaxis-hud` 是 ZIP 容器，包含记录动作和可选模拟资源的 `plan.json`，以及可选的 `assets/` 图标。当前格式版本为 1，时间以毫秒记录，允许负值表示开场前的准备动作。若图标缺失，HUD 会回退到文字显示。提示包及解压后的总内容各限 32 MiB，清单限 2 MiB，单张图标限 4 MiB。
