# ZBook Charge Control

[English](README.md)

这是一个为 ZBook 和其他型号的惠普笔记本编写的 Windows 托盘工具，用来设置电池充电上限，并查看电池相关信息。

<img src="assets/icons/logo-mode-eco.svg" width="72" alt="ZBook Charge Control 托盘图标">

对于长期插电使用的笔记本电脑，将电池电量维持在较低的值而非始终充满，有利于延长电池寿命。这个工具可以让您把日常充电上限设在 50%–100% 之间，并在需要时可直接切换到「允许充满」。同时，您还用它查看电池的功率、电压、健康度等信息。

惠普原生的电源管理工具只提供BIOS预设的充电模式，无法自由指定充电上限，并且部分机型在开启80%充电上限后，会将 Windows 电量显示为100%，造成对实际电量的误解。这个工具通过暂停充电来执行上限，Windows 可以继续按正常的满充容量显示电量。[惠普 Battery Health Manager 说明](https://support.hp.com/si-en/document/ish_5084029-5084079-16)

## 充电模式

| 模式 | 功能 |
| --- | --- |
| **日常限充** | 可设置 50%–100% 的充电上限。接电时达到上限便暂停充电，电量降至上限以下两个百分点时恢复。例如设置为 80%，降到 78% 或更低时恢复。 |
| **允许充满** | 恢复允许电池充满。 |

托盘图标会随电池状态变化。

| 图标 | 状态 |
| --- | --- |
| <img src="assets/icons/logo-mode-approach.svg" width="28" alt="绿色双右箭头"> | 正在充至设定上限 |
| <img src="assets/icons/logo-mode-held.svg" width="28" alt="绿色暂停符号"> | 已在上限附近暂停充电 |
| <img src="assets/icons/logo-mode-eco.svg" width="28" alt="黄色暂停符号"> | 已暂停充电，当前电量比上限高出超过 2 个百分点 |
| <img src="assets/icons/logo-mode-full.svg" width="28" alt="红色三右箭头"> | 正在充满 |
| <img src="assets/icons/logo-mode-charged.svg" width="28" alt="红色三竖杠"> | 已充满 |
| <img src="assets/icons/logo-mode-drain.svg" width="28" alt="黄色双左箭头"> | 正在使用电池供电 |

设置窗口显示实时电池功率。打开统计后，还可以查看近一分钟平均功率、近 30 分钟趋势和预计充至目标的时间。统计默认关闭，数据仅保存在内存中。电池信息页可查看设备提供的容量、健康度、循环次数、温度、电流和电芯电压等数据。

![简体中文设置页，显示充电上限和实时功率统计](assets/settings-zh-CN.jpg)

界面默认跟随 Windows 显示语言。Windows 使用中文时显示简体中文，使用其他语言时显示英文。您也可以在「关于 → 界面语言」手动选择，程序重启后会记住所选语言。

## 硬件兼容性

- 已在 **HP ZBook Studio x360 G5** 上验证，主板 ID 为 `844F`，BIOS 版本为 Q71 01.32.00，系统为 Windows 11 x64。
- 限充需要 HP 固件支持通过 WMI 命令 `0x2B` 暂停和恢复充电。其他机型也可以尝试。如果控制接口不可用，程序会提示，并继续显示 Windows 提供的电池数据。
- 程序获得管理员权限后，会在启动时检查 **Battery Health Manager**。如果固件提供 **Maximize my battery duration** 且允许修改，程序会在需要时切换并回读确认。退出后保留此 BIOS 设置。

详见[电池数据与兼容性说明](docs/BATTERY-TELEMETRY.md)和[实机验证记录](docs/DEVELOPMENT.md)。

## 启动和退出

1. [从源码构建](#从源码构建)，然后双击 `ZBookChargeControl.exe`。程序会在通知区域运行。如果图标被折叠，可以点击任务栏右下角的上箭头找到它。
2. 确认 Windows 管理员授权提示后即可控制充电。取消授权会进入只读模式。
3. 双击托盘图标打开「设置」，右键点击打开菜单。左键单击也能打开菜单，会等待系统双击间隔。首次启动使用「允许充满」模式，限充上限预设为 80%。
4. 如需退出，请在托盘菜单选择「恢复充满并退出」。关闭设置窗口后，程序仍在托盘运行。强制结束程序可能让充电保持暂停。

启动时可用 `--settings` 或 `--battery` 直接打开对应页面，也可用 `--monitor` 跳过管理员提示并进入只读模式。如需排查问题，请先退出当前实例，再加上 `--log` 启动。日志写入 `%LOCALAPPDATA%\ZBookChargeControl\debug.log`。

## 登录 Windows 后自动启动

如果您使用管理员账户登录 Windows，可以用任务计划程序自动启动限充工具。创建任务时需要管理员授权。任务保存后，Windows 会在您登录时直接以管理员权限启动程序，无需每次确认 UAC。程序默认在通知区域运行。[Microsoft Learn：计划任务的运行权限](https://learn.microsoft.com/zh-cn/windows/win32/taskschd/security-contexts-for-running-tasks)

1. 将 `ZBookChargeControl.exe` 放在固定位置。在「开始」菜单搜索「任务计划程序」，选择「以管理员身份运行」，然后在右侧选择「创建任务」。
2. 在「常规」页将任务命名为 `ZBookChargeControl`，确认运行账户是您平时登录 Windows 所用的管理员账户。选择「只在用户登录时运行」，勾选「使用最高权限运行」。
3. 在「触发器」页新建触发器，将「开始任务」设为「登录时」，并将「特定用户」设为同一账户。
4. 在「操作」页新建「启动程序」操作，浏览并选中 `ZBookChargeControl.exe`，将「添加参数」留空。
5. 在「条件」页，取消勾选「如果计算机改用电池电源，则停止」和「只有在计算机使用交流电源时才启动此任务」。在「设置」页，取消勾选「如果任务运行时间超过以下时间，停止任务」，让程序能一直在托盘运行。
6. 保存任务。如果程序已经在运行，先从托盘选择「恢复充满并退出」，再到「任务计划程序库」右键此任务并选择「运行」，确认托盘图标出现。要关闭登录自启，可以禁用此任务。

如果您只需要监测电量，按 `Win + R`，输入 `shell:startup` 并回车。在打开的文件夹中创建快捷方式，将目标设为 `"完整路径\ZBookChargeControl.exe" --monitor`。登录时会以只读模式运行，无需管理员授权。[Microsoft 支持：配置 Windows 启动应用](https://support.microsoft.com/en-gb/windows/experience/startup-boot/configure-startup-applications-in-windows)

## 从源码构建

在 Windows x64 上安装 PowerShell 7.2 或更新版本和 .NET 10 x64 SDK，然后在仓库根目录用 PowerShell 7 运行以下命令。

```powershell
.\build.ps1
```

构建生成 `bin\ZBookChargeControl.exe`。这是一个自包含的可执行文件，内含所需的 .NET 和 Windows App SDK 运行库。
