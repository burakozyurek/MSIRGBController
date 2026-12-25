# MSIRGBController — Standalone RAM & Case Fan RGB Control Tool

A lightweight, **single-file, zero-bloatware, zero-background-process** hardware RGB controller for **MSI Mystic Light Motherboards** (185-byte USB HID protocol — B450 Max, B550, X570/X570S, A520, Z490, B560, Z590, B660, Z690, B760, Z790, A620, B650, X670E) and **DDR4 ENE SMBus RGB RAM modules** on AMD systems.

Operates 100% independently of **MSI Center**, **Mystic Light**, **OpenRGB**, or any other background software suite.

---

## Highlights

- **True Single-File Executable (`RgbControlTool.exe`):**
  - Embeds both `SmbusPIIX4.bin` and `PawnIOLib.dll` directly inside `RgbControlTool.exe` (~160 KB total) with a native multi-resolution Windows icon and zero black console window flashes.
  - Stores user settings cleanly in `%LOCALAPPDATA%\MSIRGBController` — zero config or state litter in your download or program folder.
- **Turnkey Setup for New Users (`Install Setup...` / `RgbControlTool.exe install`):**
  - **Auto-detects any MSI Mystic Light 185-byte motherboard** (`VID_1462` / `VID_0DB0`) and displays your exact motherboard model.
  - **1-Click PawnIO Driver Installer:** Automatically detects if the Microsoft-signed [PawnIO](https://pawnio.eu/) SMBus driver is missing and installs it via `winget` or the official signed GitHub installer.
  - **Optional Windows System Install:** Installs to `C:\Program Files\MSIRGBController`, creates a **Start Menu** shortcut, enables **UAC-free Boot/Logon/Wake persistence**, and registers a clean uninstaller in **Windows Settings > Installed Apps** (or run 100% portably from any folder).
- **Zero Background Footprint:**
  - Sends direct hardware packets over USB HID and SMBus and exits in `< 0.5 seconds`.
  - Optional one-shot **Boot / Logon / Wake Scheduled Task** (`RgbControlAutoApply`) reapplies your saved RAM & Fan RGB state on cold boots/restarts/wake and exits immediately — keeping volatile DDR4 RAM LEDs off (or set to your chosen effect) with **0 MB background RAM/CPU usage** and **no UAC prompts**.
- **Modern Dark GUI, System Tray & Full CLI:**
  - Live color preview, Hex input (`RRGGBB`), custom color dialog, and 9 quick color presets.
  - Brightness (`10%–100%`) and Effect Speed (`Low` / `Med` / `High`) sliders.
  - Independent mode selectors for **Case Fans & Motherboard** (`Off`, `Static`, `Breathing`, `Flashing`, `Double Flashing`, `Lightning`, `Rainbow`, `Rainbow Wave`) and **RAM Modules** (`Off`, `Static`, `Breathing`, `Flashing`, `Spectrum Cycle`, `Rainbow`).
  - Full **System Tray icon & right-click context menu** with quick color swatches, zone toggles, single-instance focus handling, and optional *"Start minimized in System Tray when Windows starts"*.

---

## Quick Start (New Users)

1. Download **`RgbControlTool.exe`** from the [Latest Release](https://github.com/burakozyurek/MSIRGBController/releases/latest).
2. Double-click **`RgbControlTool.exe`** to open the RGB Lighting GUI:
   - **Case Fans & Motherboard LEDs** work immediately out of the box (no admin rights or drivers needed).
   - Click **`Install Setup...`** in the top-right corner (or run `RgbControlTool.exe install`) to install to `Program Files` + Start Menu, automatically install the signed **PawnIO** driver for RAM RGB (if not already present), and enable **UAC-free Boot/Wake persistence**.
   - *Prefer portable mode?* Just leave `RgbControlTool.exe` wherever you want and check **"Keep state across PC restarts/wake"** in the GUI.

---

## Command-Line Usage

```powershell
# Open the RGB Lighting GUI
.\RgbControlTool.exe

# Start minimized in the Windows System Tray
.\RgbControlTool.exe tray

# One-step Windows system install or clean uninstall
.\RgbControlTool.exe install
.\RgbControlTool.exe uninstall
.\RgbControlTool.exe install-pawnio

# Disable, enable, or toggle both RAM and Case Fan RGB LEDs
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

# Enable or remove the one-shot Boot/Logon/Wake persistence task (portable mode)
.\RgbControlTool.exe install-startup
.\RgbControlTool.exe remove-startup

# Display detected hardware & persistence status
.\RgbControlTool.exe status
```

---

## Repository Structure

```text
MSIRGBController/
├── src/
│   ├── RgbControlTool.cs    # Complete single-source C# application
│   ├── app.ico              # Multi-resolution application icon
│   ├── PawnIOLib.dll        # Embedded PawnIO user-mode interface
│   └── SmbusPIIX4.bin       # Embedded signed AMD PIIX4/FCH SMBus PawnIO module
├── RgbControlTool.exe       # Prebuilt single-file standalone executable
├── build.bat                # Zero-dependency build script (uses built-in Windows csc.exe)
├── LICENSE                  # MIT License
└── README.md
```

---

## Building from Source

No external SDKs, Visual Studio, or NuGet packages are required. Run **`build.bat`** on any Windows PC (uses the built-in .NET Framework 4.x `csc.exe` compiler):

```bat
.\build.bat
```
