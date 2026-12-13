# ZBookChargeControl 工作约定

## 沟通

- 用敬语「您」称呼用户。
- 汇报验证结果时，写清是编译、隔离进程测试，还是 Windows 桌面实测。区分命令已提交、原生控件已回读和画面已确认。

## 项目入口

- 应用源码位于 `src/`，构建入口和 WinUI 应用资源位于根目录。用 PowerShell 7 运行 `.\build.ps1`，交付单个 `bin\ZBookChargeControl.exe`。图标源文件在 `assets/icons/`，由 `tools/Build-Icons.ps1` 转换。
- 授权启动时由 `src/BatteryMode.cs` 检查 Battery Health Manager，必要时设置 `Maximize my battery duration` 并回读。日常通过 HP WMI 0x2B 切换暂停和自动充电并回读确认。正常退出时恢复自动充电，保留 BIOS 最大续航模式和用户下次启动的设置。Windows 继续负责报告和显示电量。
- 隔离测试和硬件测试入口位于 `tests/`，HP 实验脚本位于 `experiments/hp-charge/`。本地历史、原始采样和旧版二进制保留在被 Git 忽略的 `archive/`。
- 变更模式或退出流程后，复测两种模式的写入回读及退出后恢复。正常关机、强制终止等场景按实际验证范围汇报。实现细节和新实测结果记在 [开发记录](docs/DEVELOPMENT.md)。
