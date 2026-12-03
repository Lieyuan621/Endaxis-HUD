# Endaxis HUD

Endaxis HUD 用于播放预先编排的游戏操作。它可以按时间自动播放，也可以根据玩家的输入逐步推进。动作名称、时间和可选的角色与动作图标均从提示包读取。

当前版本包含桌面浮窗原型、提示包读取器、播放核心和命令行演示。使用源码启动需要 .NET 10 SDK，请先进入仓库根目录。

## 启动桌面浮窗

```powershell
dotnet run -c Release --project src/Endaxis.Hud.Desktop
```

进入浮窗后点「打开提示包」，也可以把文件路径作为启动参数。

```powershell
dotnet run -c Release --project src/Endaxis.Hud.Desktop -- ".\your-plan.endaxis-hud"
```

- 拖动顶部的方案名称栏移动浮窗。定时模式开播倒计时结束后，接下来约 3 秒内的动作向判定线移动。练习模式按操作顺序等距显示，匹配当前输入后才前进一步。
- 定时模式可在「单行」和「按干员分行」之间切换。分行按队伍槽位顺序排列，空槽不占行。练习模式固定单行，回到定时模式时恢复所选布局。
- 键盘与旧桌面版一致。数字键 `1–4` 短按为战技，长按为对应槽位的终结技。`E` 连携，`F1–F4` 切人，鼠标左键普攻。标签可在键盘、手柄和动作名称之间切换。
- Windows 播放期间，浮窗失去焦点后仍可读取上述键位及 XInput 手柄。鼠标穿透用 `Ctrl+Alt+O` 切换，`Ctrl+Alt+Space` 播放或暂停，`Ctrl+Alt+Home` 回到开头。`Ctrl+Alt+←/→` 在定时模式下校时 0.25 秒，在练习模式下移动一步。`Ctrl+Alt+R` 重新读取本机提示包。
- 穿透后把鼠标移到浮窗附近可唤出控制栏，点击控制栏可播放、步进或解除穿透。`Ctrl+Alt+Q` 退出。
- 「设置」可调整预看时长、开播等待、匹配容差、背景透明度，以及普攻、重击、动作状态和精简显示。布局、标签、播放模式和窗口位置尺寸会保存在本机。

当前原型的后台输入、穿透、全局快捷键和屏幕识别仅支持 Windows。游戏内覆盖效果请在目标游戏的无边框窗口模式下确认。苹果端的窗口行为等待真机验证。

## 识别游戏倒计时并自动开播

1. 打开提示包并切到「定时」，在暂停状态下打开「设置」里的「屏幕倒计时自动开播」。
2. 游戏倒计时图样出现时，点击「框选图样」。HUD 会暂时隐藏，并冻结它所在显示器的画面。框住下一次倒计时会再次出现的小块图样，然后确认。多屏时先把 HUD 移到游戏所在的屏幕。
3. 保持选区可见，点击「布防」。如果画面已经有相同图样，程序会先等它消失。随后连续两帧检测到图样才开播。
4. 自动开播会跳过手动设置的开播等待，并补上从首帧命中到确认所用的时间。每次布防只触发一次。手动播放、步进、重置、切换模式或重载提示包都会解除布防。

选区坐标和缩小后的灰度图样保存在本机，下次可直接布防。整屏冻结画面只用于当次框选。识别比对的是图样，游戏分辨率、界面比例或倒计时位置变化后请重新框选。布防时请让 HUD 和其他窗口避开选区。

## 读取 Endaxis 导出的方案

在 Endaxis 时间轴中打开「文件 → 导出」，选择「导出 HUD 提示包」。下载的 `.endaxis-hud` 文件包含当前方案的动作、模拟资源和图标。

```powershell
dotnet run --project src/Endaxis.Hud.Cli -- inspect "C:\path\to\your-plan.endaxis-hud"
dotnet run --project src/Endaxis.Hud.Cli -- demo "C:\path\to\your-plan.endaxis-hud"
```

`inspect` 列出包内的计划信息。`demo` 使用虚拟时钟和模拟输入在终端演示两种播放模式。

## 运行内置样例

```powershell
dotnet test Endaxis-HUD.slnx -c Release
dotnet run --project src/Endaxis.Hud.Cli -- pack examples/demo-plan.json demo.endaxis-hud
dotnet run --project src/Endaxis.Hud.Cli -- demo demo.endaxis-hud
```

`pack` 从 JSON 样例生成提示包，每次运行请指定一个尚未存在的输出文件。

## 提示包格式

`.endaxis-hud` 提示包采用 ZIP 格式，包含 UTF-8 编码的 `plan.json`，也可在 `assets/` 下附带 PNG 或 WebP 图标。样例采用 `schemaVersion: 1`。时间以计划时间轴上的有符号整数毫秒表示。开始时间相同的动作按文件中的顺序排列。资源列表为可选项，用于记录模拟数值。引用的图标缺失时，会使用文本作为后备显示。

桌面定时播放在最后一项动作结束和模拟终止线之间取较早的时间。新版导出可附上动作技力费用、附着变化和敌方状态。以前导出的包可以继续播放，重新导出后便可查看这些信息。

提示包文件与解压后的总内容各限 32 MiB，`plan.json` 限 2 MiB，每张图片限 4 MiB。ZIP 最多包含 512 个条目。读取器将条目内容保存在内存中，图片由调用方解码。

## 项目结构

- `Endaxis.Hud.Core` 负责提示包验证、播放状态管理和倒计时图样比对。宿主提供时钟和操作指令，并读取用于绘制的状态。
- `Endaxis.Hud.Desktop` 使用 Avalonia 显示浮窗，在 Windows 接入鼠标穿透、全局控制快捷键和屏幕采集。
- `Endaxis.Hud.Cli` 使用样例提示包和模拟输入演示播放核心。
- `Endaxis.Hud.Core.Tests` 覆盖无效提示包、计时、播放控制以及输入与计划动作的匹配。
- `Endaxis.Hud.Desktop.Tests` 在无桌面窗口的环境测试输入映射、提示布局、资源采样与读包回退。
