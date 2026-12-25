# MSIRGBController — Standalone RAM & Case Fan RGB Control Tool

A lightweight, **zero-bloatware, zero-background-process** hardware RGB controller for **MSI Mystic Light Motherboards** (185-byte USB HID protocol, e.g., MSI B550-A PRO / MPG B550 Gaming Plus `MS-7C56`) and **DDR4 ENE SMBus RGB RAM modules** on AMD B550/X570 systems.

Operates 100% independently of **MSI Center**, **Mystic Light**, **OpenRGB**, or any other background software suite.

---

## Key Features

- **Zero Background Footprint:** Sends direct hardware packets over USB HID and SMBus and exits in `< 0.5 seconds`. Nothing stays running in the background.
- **Direct Case Fan & Motherboard RGB Control (No Admin Required):**
  - Talks directly to the onboard MSI Mystic Light USB microcontroller (`VID_1462&PID_7C56`) via native Windows `hid.dll` (`Feature Report 0x52`, 185-byte protocol).
  - Controls `JRAINBOW1`, `JRAINBOW2`, `JRGB1`, `JRGB2`, and onboard motherboard LEDs.
  - Saves your active lighting profile before turning off so enabling restores your exact previous lighting configuration.
  - Includes the MSI B550 `JRAINBOW2` hardware bitmask fix (`& 0xFC`) to prevent color channel bleeding.
- **Direct DDR4 RAM RGB Control via Signed PawnIO SMBus Driver:**
  - Embeds the signed `SmbusPIIX4.bin` module and communicates with the AMD FCH SMBus (`0x0B00`) via `PawnIOLib.dll`.
  - Automatically remaps uninitialized ENE RAM slots from `0x77` and controls standard ENE DRAM (`0x70–0x77`, `0x39–0x3D`, `0x4F`, `0x66`, `0x67`) and `E0xx` variants.
  - Synchronizes safely with hardware monitoring tools (HWiNFO64, FanControl) using the global `Global\Access_SMBUS.HTP.Method` mutex.
- **Persistent RAM Off Across Reboots & Sleep (UAC-Free):**
  - Because DDR4 RAM RGB chips use volatile SRAM and reset to rainbow at BIOS POST on cold boots/restarts, the tool includes a one-click **Boot / Logon / Wake Scheduled Task** (`RgbControlAutoApply`).
  - Applies your saved state (`rgb_state.ini`) at boot/logon/wake and exits immediately.
  - Once installed, standard user commands and `.bat` scripts trigger the elevated task via `schtasks /Run`, eliminating UAC prompts when toggling RAM RGB.
- **Modern Dark RGB Lighting GUI, System Tray & CLI in One Executable:**
  - Run **`open_gui.bat`** (or `RgbControlTool.exe` without arguments) for a dark-themed RGB control panel with a live color preview, hex input (`RRGGBB`), 9 quick color presets, brightness (`10%–100%`) & speed (`Low`/`Med`/`High`) sliders, and separate effect/mode dropdowns for Case Fans and RAM.
  - Minimizes cleanly to the Windows System Tray or runs headlessly via CLI flags.

---

## Quick Start

1. Download the latest release (`MSIRGBController-v1.0.0.zip` or `RgbControlTool.exe` + `PawnIOLib.dll`).
2. *(Prerequisite for RAM SMBus control)* Ensure the signed [PawnIO](https://pawnio.eu/) driver is installed on your system (bundled automatically with tools like FanControl or LibreHardwareMonitor).
3. Run **`enable_boot_persistence.bat`** (or check *"Keep state across PC restarts/wake"* in the GUI) once as Administrator to enable boot persistence and UAC-free RAM control.
4. Launch **`open_gui.bat`** / **`RgbControlTool.exe`** for the full GUI, or use **`disable_rgb.bat`**, **`enable_rgb.bat`**, and **`toggle_rgb.bat`**.

---

## Command-Line Usage

```powershell
# Open GUI + System Tray utility
.\RgbControlTool.exe

# Start minimized in the Windows System Tray
.\RgbControlTool.exe tray

# Disable or enable both RAM and Case Fan RGB LEDs
.\RgbControlTool.exe off
.\RgbControlTool.exe on
.\RgbControlTool.exe toggle

# Control Case Fans only (instant, no Admin required)
.\RgbControlTool.exe fans-off
.\RgbControlTool.exe fans-on
.\RgbControlTool.exe fans-color FF0055

# Control RAM only (SMBus)
.\RgbControlTool.exe ram-off
.\RgbControlTool.exe ram-on
.\RgbControlTool.exe ram-color 00FF88

# Set both RAM and Case Fans to a static hex color
.\RgbControlTool.exe color 00A2FF

# Install or remove the one-shot Boot/Logon/Wake persistence task
.\RgbControlTool.exe install-startup
.\RgbControlTool.exe remove-startup

# Display current hardware status
.\RgbControlTool.exe status
```

---

## Building from Source

No external SDKs or NuGet packages are required. Compile directly using the built-in Windows .NET Framework C# compiler (`csc.exe`):

```powershell
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:exe /out:RgbControlTool.exe /resource:SmbusPIIX4.bin,SmbusPIIX4.bin /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll RgbControlTool.cs
```
