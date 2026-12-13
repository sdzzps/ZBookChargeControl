# ZBookChargeControl 电池信息与兼容性评估

2026-12-13 · Windows 11 · HP ZBook Studio x360 G5 · 主板 844F · BIOS Q71 01.32.00

面向 ZBook 和兼容的 HP 笔记本。本文保留接入前的能力评估。现版在设置窗口显示实时功率和可选统计，在电池信息页按需读取扩展数据。实现与验证范围见 [开发记录](DEVELOPMENT.md)。

## 字段与跨型号复用

“高”表示有通用 Windows 接口。“中”表示通用接口的字段可能缺失、受固件策略影响，或需要另行确认。“条件支持”表示依赖特定 HP 固件实现。评级描述开发路径，不代表已统计的机型覆盖率。当前 Windows 实测仅覆盖上述一台设备。

| 建议信息 | 读取方式 | 复用性及本机证据 |
| --- | --- | --- |
| 系统电量、是否接电、节电状态 | GetSystemPowerStatus、WinRT PowerManager | 高。系统口径 89%，已接电，节电关闭。与 HP 原始百分比分开标注 |
| 正在充电、放电、接电未充电、临界电量 | WinRT BatteryReport.Status、root/WMI BatteryStatus | 高。状态与电源在线分开取值。接电未充电可能由充满、温控或其他策略引起 |
| 电池充放电功率 | WinRT ChargeRateInMilliwatts、BatteryStatus、BATTERY_STATUS.Rate | 中高。两路实测充电 32.376 W。曾在放电时得到未知速率。不能据此计算适配器输入功率或整机功耗 |
| 剩余、满充、设计容量 | WinRT BatteryReport 或电池设备查询 | 中高。实测 81.208 / 90.945 / 95.981 Wh。优先使用同一电池、同一口径。多电池区分系统合计与单包 |
| 容量健康度、损耗 | 同一电池的完整满充容量 ÷ 设计容量 | 中。当前 94.75%，损耗约 5.25%。只说明容量保持率，不能诊断故障或预测寿命 |
| 循环计数 | root/WMI BatteryCycleCount 或 BATTERY_INFORMATION.CycleCount | 中。实测 176；零可能表示未提供，不能自动当作新电池 |
| 电池端电压 | BatteryStatus.Voltage、BATTERY_STATUS.Voltage | 中高。实测 13.113 V。区分当前端电压与设计电压 11.55 V |
| 供电是否充足 | PowerManager.PowerSupplyStatus | 中。实测 Adequate。接电却放电时可以提示，但无法据此识别适配器额定瓦数或故障 |
| 剩余续航、充至目标所需时间 | Windows 放电时间估计，或基于近期稳定功率估算 | 中至低。只在相应方向有有效读数时显示。充电会降速，接近上限时误差增大 |
| 厂商、型号、化学体系、生产日期 | 电池设备 IOCTL_BATTERY_QUERY_INFORMATION 及 BATTERY_INFORMATION | 中至低。取决于驱动。本机 Win32_Battery 只给出 Primary 和未知化学体系。序列号默认隐藏 |
| 电池温度 | 标准 BatteryTemperature 或 HP 0x07 | 条件支持。本机 WMI 类无实例，未测试标准设备查询。不要拿 CPU 或 ACPI 热区温度代替 |
| 实际电流、分组电压、分组压差、计量误差 | HP 0x07 | 条件支持。固件有字段，需核对单位、符号、有效通道数。不要将压差直接解释为电池损坏 |
| HP 模式、实际控制状态 | HP_BIOSEnumeration、0x2B | 条件支持。分别探测。用户目标、固件控制和实际功率是三种信息 |
| 功率趋势、接电时长、最近一次暂停或恢复原因 | 应用自己记录 | 基础字段可用时复用性高。默认可只记录当前会话，睡眠和数据中断处留空，不推断未采样时段 |

## 这台 G5 上需要特别处理的情况

1. 22:52:34 普通权限相邻采样中，WinRT 和 root/WMI 的剩余容量、满充容量、充电功率一致。Win32_Battery 的 DesignCapacity、FullChargeCapacity 和 TimeToFullCharge 为空，DesignVoltage 随实时电压变化。BatteryStaticData 查询报常规故障。不能把单一 WMI 类当成完整数据源。
2. 接电时 BatteryRuntime 返回 4294967295，Win32_Battery.EstimatedRunTime 返回 71582788，WinRT RemainingDischargeTime 返回 TimeSpan.MaxValue。都应当隐藏。过滤空值、未知哨兵和相对单位；0 W 与未知功率必须区分。Windows 若按标称电压换算功率，用该功率除以端电压不能保证得到真实电流。
3. 本机的 HP WMI 样本读到设计容量 8,310 mAh、满充容量 7,874 mAh，与 Windows 报告的比率一致。若同一块电池按 80% 上报满充容量，直接算健康度将约为 75.8%。应依据实际容量口径及可验证的独立参考判断。遇到冲突时标注系统报告值，暂停健康度判定，不固定乘除 0.8，也不根据 BIOS 模式直接推断分母。
4. 本机 DSDT 的 GBTI 方法将主电池数据写入 HP 0x07 返回包。前 28 字节为小端双字节字段。已回读容量和设计电压。此次追加的管理员采样收到 UAC 取消，未验证下表中其他 HP 字段的具体值。HP 查询需要额外权限且此前发生过一次超时，建议仅按需采集，不阻塞托盘。

| 字节偏移（十六进制） | 字段 |
| --- | --- |
| 00、02、04 | 设计、满充、剩余容量，mAh |
| 06、08、0A | 电量计最大误差、循环计数、温度。此固件将温度转换为整数摄氏度 |
| 0C、0E、10、12 | 端电压、有符号电流、设计电压、状态字。电流正负需同充放电状态对照 |
| 14、16、18、1A | 最多四路电芯组电压，需排除无效通道并核对总和与端电压 |

## 接入建议

先通过 Windows 获取基础状态并订阅 ReportUpdated。查看详情时按需查询设备信息；主电池实例或 Tag 变化、唤醒和重新接电时重新绑定并确认口径。针对多电池只在确定 HP 索引与物理电池对应后显示单包扩展字段。0x07 可用、0x2B 可用、Battery Health Manager 可用是三项独立能力。未知布局、错误码、权限不足或数据过期时保留有效标准数据，避免盲目探测写命令。

## 参考

- Microsoft [WinRT 单包与聚合报告](https://learn.microsoft.com/en-us/windows/apps/develop/devices-sensors/get-battery-info)、[系统电源状态](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-system_power_status)、[外部电源状态](https://learn.microsoft.com/en-us/uwp/api/windows.system.power.powersupplystatus)。
- Microsoft [容量、相对单位与循环数](https://learn.microsoft.com/en-us/windows/win32/power/battery-information-str)、[实时功率与电压](https://learn.microsoft.com/en-us/windows/win32/power/battery-status-str)、[温度及设备信息](https://learn.microsoft.com/en-us/windows/win32/power/battery-query-information-str)。
- HP [限充时满充容量的调整](https://support.hp.com/si-en/document/ish_5084029-5084079-16)。[Linux hp-wmi 的 0x07 查询](https://github.com/torvalds/linux/blob/master/drivers/platform/x86/hp/hp-wmi.c)和[第三方 HP 诊断读取实现](https://github.com/ugurkrl/StandaloneHPBatteryReader#how-it-works)用于交叉核对，不构成 HP 全系列接口保证。
