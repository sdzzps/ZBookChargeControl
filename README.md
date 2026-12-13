# ZBook Charge Control

[简体中文](README.zh-CN.md)

A Windows tray utility for setting a battery charge limit and viewing battery information on HP ZBooks and other HP laptops.

<img src="assets/icons/logo-mode-eco.svg" width="72" alt="ZBook Charge Control tray icon">

If you keep your laptop plugged in for long periods, keeping the battery at a lower charge can help extend its lifespan. You can set a daily limit from 50% to 100%, switch directly to **Allow full charge** when needed, and check battery readings such as power, voltage, and health.

HP's built-in power management tools limit you to the charging modes preset in the BIOS. On some models, Windows reports 100% when the battery reaches HP's 80% charge limit, making it appear fully charged. This utility pauses charging at your chosen limit, so Windows can continue to show the charge level based on the battery's normal full-charge capacity. [HP Battery Health Manager documentation](https://support.hp.com/si-en/document/ish_5084029-5084079-16)

## Charging modes

| Mode | What it does |
| --- | --- |
| **Daily charge limit** | Set a limit from 50% to 100%. While plugged in, charging pauses at the limit and resumes once the battery falls two percentage points below it. For example, an 80% limit resumes charging at 78% or below. |
| **Allow full charge** | Lets the battery charge to 100% again. |

The tray icon shows what the battery is doing.

| Icon | Status |
| --- | --- |
| <img src="assets/icons/logo-mode-approach.svg" width="28" alt="Two green right arrows"> | Charging toward the set limit |
| <img src="assets/icons/logo-mode-held.svg" width="28" alt="Green pause bars"> | Charging paused near the limit |
| <img src="assets/icons/logo-mode-eco.svg" width="28" alt="Yellow pause bars"> | Charging paused, with the battery more than two percentage points above the limit |
| <img src="assets/icons/logo-mode-full.svg" width="28" alt="Three red right arrows"> | Charging in full-charge mode |
| <img src="assets/icons/logo-mode-charged.svg" width="28" alt="Three red bars"> | Fully charged |
| <img src="assets/icons/logo-mode-drain.svg" width="28" alt="Two yellow left arrows"> | Running on battery power |

The settings window shows live battery power and can track a one-minute average, plot the last 30 minutes, and estimate the time to reach the charging target. Statistics are off by default and stay in memory. The battery information page shows capacity, health, cycle count, temperature, current, and cell voltages when the device reports them.

![English Settings page showing the charge limit and live power statistics](assets/settings-en-US.jpg)

The interface follows the Windows display language by default. It uses Simplified Chinese for Chinese Windows and English for other languages. To choose explicitly, open **About → Display language**. The app remembers your choice across restarts.

## Hardware compatibility

- Verified on an **HP ZBook Studio x360 G5** with board ID `844F`, BIOS Q71 01.32.00, and Windows 11 x64.
- Charge control requires the HP firmware to support both pausing and resuming through WMI command `0x2B`. Other models can try it. If control is unavailable, the utility reports the problem and can still show the battery data Windows provides.
- With administrator access, the utility checks **Battery Health Manager** at startup. If the firmware offers **Maximize my battery duration** and allows the setting to be changed, the utility selects it when necessary and verifies it by reading it back. The BIOS setting stays in place after exit.

See [battery data and compatibility notes](docs/BATTERY-TELEMETRY.md) and [hardware test results](docs/DEVELOPMENT.md).

## Run and exit

1. [Build from source](#build-from-source) and double-click `ZBookChargeControl.exe`. The utility runs in the notification area. If the icon is hidden, click the up arrow near the clock.
2. Approve the Windows administrator prompt to enable charge control. Cancel the prompt to run in read-only mode.
3. Double-click the tray icon to open **Settings**, or right-click it to open the menu. A single left-click also opens the menu after the system's double-click interval. The first run starts in full-charge mode with an 80% limit ready to use.
4. Choose **Restore full charging and exit** from the tray menu to restore automatic charging and close the utility. Closing the settings window keeps the tray utility running. A forced exit can leave charging paused.

Use `--settings` or `--battery` to open the corresponding page on startup, and `--monitor` to start in read-only mode without an administrator prompt. To troubleshoot, exit the current instance and launch with `--log`. The log is written to `%LOCALAPPDATA%\ZBookChargeControl\debug.log`.

## Start automatically at Windows sign-in

If you sign in with a Windows administrator account, use Task Scheduler to start the utility with charge control enabled. Setting up the task requires administrator approval. Once saved, the task starts the utility with administrator permissions at sign-in without a UAC prompt each time. The utility opens in the notification area by default. [Microsoft Learn on scheduled task permissions](https://learn.microsoft.com/en-us/windows/win32/taskschd/security-contexts-for-running-tasks)

1. Put `ZBookChargeControl.exe` in a permanent location. Search for **Task Scheduler** in Start, select **Run as administrator**, then choose **Create Task**.
2. On **General**, name the task `ZBookChargeControl` and make sure it uses the administrator account you sign in with. Select **Run only when user is logged on** and check **Run with highest privileges**.
3. On **Triggers**, create a trigger that begins **At log on** and select the same account under **Specific user**.
4. On **Actions**, add a **Start a program** action, browse to `ZBookChargeControl.exe`, and leave **Add arguments** blank.
5. On **Conditions**, clear **Stop if the computer switches to battery power** and **Start the task only if the computer is on AC power**. On **Settings**, clear **Stop the task if it runs longer than** so the utility can stay in the tray.
6. Save the task. If the utility is already running, choose **Restore full charging and exit** from its tray menu. Then right-click the task in **Task Scheduler Library**, select **Run**, and check for the tray icon. To turn off automatic startup, disable the task.

For read-only monitoring, press `Win + R`, enter `shell:startup`, and create a shortcut in the folder that opens. Set the target to `"C:\path\to\ZBookChargeControl.exe" --monitor`, using the full path to your copy. The shortcut starts read-only monitoring at sign-in without administrator approval. [Microsoft Support on Windows startup apps](https://support.microsoft.com/en-gb/windows/experience/startup-boot/configure-startup-applications-in-windows)

## Build from source

On Windows x64, install PowerShell 7.2 or newer and the .NET 10 x64 SDK. Run this from the repository root in PowerShell 7.

```powershell
.\build.ps1
```

The build produces `bin\ZBookChargeControl.exe`, a self-contained executable with .NET and the Windows App SDK included.
