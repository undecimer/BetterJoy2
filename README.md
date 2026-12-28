<p align="center">
  <img src="title.png">
</p>

# BetterJoy2 v9.0.0 RC3

#### What's new in v9.0.0 RC3
- **True Linux USB-C HidHide & Zombie Slot Fix:** Claims Switch 2 USB Interface 0 directly via `libusb` (`SetAutoDetachKernelDriver`) when `UseHidHide` is enabled so Wine/Proton/Steam never see duplicate raw `/dev/hidraw*`, `/dev/input/event*`, or `/dev/input/js*` nodes while leaving USB-C audio interfaces untouched. `Switch2Device.Detach()` now unconditionally unsubscribes transport events and tears down virtual gamepads so zombie slots never linger.
- **Complete Sony DualSense & DualShock 4 UHID Descriptors (Linux):** Authentic USB HID report descriptors on `/dev/uhid` exposing full axes, hat switch, and buttons.
- **Proton Wayland / `PROTON_NO_STEAMINPUT` Compatibility Banner:** Detects running Wine/Proton games with `PROTON_ENABLE_WAYLAND=1`, `PROTON_USE_WAYLAND=1`, or `PROTON_NO_STEAMINPUT=1` (unless `PROTON_DISABLE_HIDRAW`/`PROTON_PREFER_SDL`/`PROTON_USE_SDL` is set) while a controller is in `DualSense`, `DS4`, or `Switch Pro` mode. Shows a localized, dismissible banner in all 3 Linux UIs with a 1-click **Switch to Xbox 360** button.
- **Self-Healing Tray, Single-Instance Wake-Up & Quick Settings Quit:**
  - `LinuxStatusNotifierTray` watches D-Bus `NameOwnerChanged` / `StatusNotifierHostRegistered` signals plus an 8 s watchdog so the tray icon automatically recovers after GNOME `appindicatorsupport` reloads.
  - Launching `betterjoy-gui` when an instance is already running wakes and focuses the existing window via IPC `ui.show` instead of spawning a duplicate window (`--allow-multiple` to bypass).
  - Hiding to tray gracefully minimizes to the dock when no StatusNotifier host is active so the app never disappears invisibly.
  - Explicit **Quit** in `Daemon IPC` mode sends IPC `shutdown` to close the owning process, plus new **`betterjoy quit`** CLI command and localized **Quit BetterJoy2** actions in the GNOME Quick Settings extension and KDE Plasma 6 applet.
- **Cross-Platform BLE Auto-Discovery Toggle & Passive Monitoring:**
  - New `AutoDiscoverSwitch2Ble` setting (**ON by default** on both Linux and Windows) plus a **Pair Switch 2** button on **both** platforms (header & tray menu on Windows WinUI 3 Fluent).
  - Linux background scanner upgrades to BlueZ **`org.bluez.AdvertisementMonitor1`** (`0x0553` manufacturer filter) when supported, with automatic fallback to active LE discovery.
- **Beautified Native Doctor & Logs Across All 4 Frontends:**
  - **GNOME GTK4/Libadwaita:** Native `Adw.Dialog` System Doctor with symbolic status icons, summary header, **Re-check**, and inline **Update System Rules** actions; Logs page with `Gtk.SearchEntry`, linked level filter buttons (`All` / `Info` / `Warnings & Errors`), **Clear**, **Copy**, and color-coded `Gtk.TextTag` output.
  - **KDE Breeze:** Collapsible Kirigami-style Doctor card with status pills and inline fix button, plus search bar, level filter pills, **Clear**, **Copy**, and color-coded log rows.
  - **Avalonia:** Collapsible Diagnostics panel, search box, **Warnings & Errors** filter toggle, and **Clear** button.
  - **Windows WinUI 3 Fluent:** Live **System Health (Doctor)** status cards on the Drivers & Tools page (ViGEmBus, VIIPER `:3242`, DSU server, Switch 2 BLE scanner) + **Re-check**, plus search, level filter dropdown, **Copy**, **Clear**, and color-coded logs.

#### What's new in v9.0.0 RC2
- **12-Language Live Localization:** Full live-switching translations (`en`, `es`, `fr`, `de`, `ja`, `zh`, `ru`, `pt`, `gl`, `ca`, `eu`, `ast`) across GTK4/Libadwaita, KDE Breeze, Avalonia, Windows WinUI 3 / WinForms, trays, close dialogs, and GNOME Quick Settings.
- **Ultra-Low-Latency Gyro-to-Mouse & BLE Tuning:** Gyro auto-zero drift calibration, `MouseMotionPacer` (250 Hz smooth motion), Player 1 default gyro target, per-controller gyro & Joy-Con 2 optical desk mouse overrides, serialized multi-controller BLE connect queue, and BlueZ `[LE]` low-latency polling intervals (`v4` udev rules, 67–133 Hz).
- **Audio & Windows Polish:** Pro Controller 2 PipeWire 3.5 mm headset sink + `Pro2AudioMirror` desktop audio mirroring on Linux; Windows Pro 2 BLE loopback `MMDevice` lifetime fix, VIIPER disconnect deadlock fix, and live headset badge.
- **UI & Power Integration:** Sculpted 2×2 SDF controller icons with live hardware colors, unified Joy-Con pair rows and logical player numbering, collapsed-by-default controller cards, Linux UPower battery reporting (`b110` gaming-input labels), and configurable close behavior (`ask` / `tray` / `quit`).

#### Core Platform Features (from v9.0.0 RC1)
- **Native Multi-Desktop UIs (Single Binary per Platform):**
  | Platform / Desktop | Default Native Frontend | Panel / Quick Settings Integration | Override |
  | --- | --- | --- | --- |
  | **Linux — GNOME** | GTK4 + Libadwaita (`GirCore.Adw-1`) | GNOME Shell 45–51 Quick Settings extension (`betterjoy@undecimer.github.io`) | `--ui=adwaita` |
  | **Linux — KDE Plasma** | Kirigami/Breeze UI (reads `~/.config/kdeglobals`) | Plasma 6 system tray / Quick Settings applet (`org.betterjoy.plasma`) | `--ui=kde` |
  | **Linux — Other / Fallback** | Avalonia Fluent | Freedesktop StatusNotifierItem (`betterjoy-symbolic`) | `--ui=avalonia` |
  | **Windows 10/11** | WinUI 3 Fluent + Mica/Acrylic (`WPF-UI 4.2`) | System tray + Driver Readiness InfoBar + live settings | `--ui=winui` / `--ui=winforms` |

  You can also set the `BETTERJOY_UI` environment variable to force any frontend.
- **Linux DualSense/DS4 UHID Race Fix:** Emits an immediate 64-byte `0x01` report on `UHID_START`/`UHID_OPEN`, increments `rgucPacketSequence`, reports USB connected state (`0x08`), and parses SDL `enhanced_rumble` output reports (`0x02`) so Steam picks up Switch 2 Pro Controller DualSense mode cleanly over BLE.
- **Selectable Virtual Controller Output Modes (Windows & Linux):**
  - Default remains **Xbox 360** (`xbox360`), with both a **global switcher** and **per-controller overrides** (with synchronized **Joy-Con pair** mode & stereo Left/Right HD Rumble split):
    - **Xbox 360**, **Switch Pro (Native)**, **DualSense (PS5)**, **DualShock 4 (PS4)** (now with 6-axis Gyro/Accel), and **None (DSU Only)**
  - **Linux:** Native `/dev/uhid` virtual Switch Pro (`057e:2009`), DualSense (`054c:0ce6`), and DualShock 4 (`054c:09cc`) HID devices with Gyro & HD Rumble (automatic `/dev/uinput` fallback when `/dev/uhid` is unavailable).
  - **Windows:** `ViGEmBus` for Xbox 360 & DualShock 4 (with 6-axis motion), and `VIIPER` (`usbip-win2` on `127.0.0.1:3242`) for native Switch Pro & DualSense.
  - **HD Rumble Codec:** Full Switch 1 & Switch 2 dual-band HD Rumble synthesis and stereo forwarding.
- **Integrated Linux System Rules Self-Upgrade:** Version-stamped embedded udev rules (`v4`) with automatic outdated/missing rule detection, one-click **"Update System Rules"** banner in `betterjoy-gui` (Polkit/`pkexec` + `/etc/modules-load.d/betterjoy.conf`), and `betterjoy setup-udev` CLI command — hot-reloads active virtual controllers to `/dev/uhid` without restarting.
- **Upstream `d3xMachina/BetterJoy` Sync (Dec 2026):** Ported `hidapi 0.16.0` (`hid_read_interrupt` with dynamic Linux symbol probing so system `libhidapi-hidraw.so.0` never crashes), non-spinning reconnect timeouts (`941729f0`), `Nefarius.Drivers.HidHide 3.5.1`, single-file publish exclusions, and `UdpServer` cleanup while keeping the entire solution on `.NET 10`.
- **Linux Polish:** High-resolution vector app logo, Freedesktop symbolic tray icon, and fixed close-time UI deadlock / D-Bus observer shutdown crash.
- **Native Nintendo Switch 2 controller support** (Bluetooth LE & USB-C) alongside full Switch 1 controller support (`Joycon.cs` untouched):
  - **Nintendo Switch 2 Pro Controller (`0x2069`)** over BLE and USB-C
  - **Joy-Con 2 (Left `0x2067` & Right `0x2066`)** — single horizontal mode, joined dual-controller mode, and optical mouse sensor mode (place a Joy-Con 2 sensor-down on a surface; `ZL`/`ZR` = Left Click, `L`/`R` = Right Click, `L3`/`R3` = Middle Click)
  - **Nintendo Switch Online GameCube Controller (`0x2073`)** — analog `L`/`R` shoulder triggers plus digital full-press click (`ZL`/`ZR`)
  - **Switch 2 buttons & haptics:** `C` (Chat) mapped to Back/Touchpad, `GL`/`GR` grip buttons mapped to `L3`/`R3` on virtual Xbox 360 / DualShock 4 outputs, HD Rumble 2 voice-coil vibration (BLE & USB-C), and GameCube ERM rumble
  - **Automatic BLE discovery & host bonding:** connects to Switch 2 controllers in sync mode or reconnect mode directly without requiring manual Windows Bluetooth Settings pairing
  - **Calibration & 6-axis IMU motion:** reads factory and user SPI stick calibration, feeds Cemuhook UDP (`DSUController` on `127.0.0.1:26760`), and emits DualShock 4 `DS4_REPORT_EX` motion reports when `ShowAsDS4` is enabled (enabling SDL motion)
  - **3.5 mm headset jack audio (Pro Controller 2, firmware 2.x+):**
    - **Headphone audio output (`EnablePro2Audio`):** supported over both **USB-C** (UAC1 48 kHz stereo endpoint with automatic Windows default audio bridging) and **Bluetooth LE** (48 kHz stereo 96 kbps CBR CELT-only Opus loopback stream enabled automatically when headphones are plugged in)
    - **Headset microphone input (`EnablePro2UsbMic`, `AutoSwitchPro2UsbMic`):** supported over **USB-C** with a 4-pole TRRS headset (automatically unmutes the native UAC1 `Switch 2 Pro Controller` microphone while plugged in, mutes it while empty, and temporarily switches Windows default recording/communications input cleanly)
- **Upstream base ([d3xMachina/BetterJoy](https://github.com/d3xMachina/BetterJoy) v8.5 LTS):**
  - Switch 1 Pro Controller, Joy-Con (L/R), SNES, N64, NES/Famicom, and 3rd-party controllers
  - Controller calibration, deadzone, range, anti-deadzone, and stick shape (`circle`, `square`, `n64`) settings
  - .NET 10, updated `hidapi`, and HidHide driver support

> **Beta note:** Switch 2 Pro Controller over both USB-C (including 3.5 mm headphone output and TRRS microphone input) and BLE (including 3.5 mm headphone output) has been verified on Windows hardware. Joy-Con 2 (single/joined/mouse) and NSO GameCube Controller support are included in this beta based on protocol specifications and welcome hardware feedback.

#### Description

Allows Nintendo Switch and Switch 2 controllers (Pro Controller, Pro Controller 2, Joy-Con, Joy-Con 2, SNES, N64, NES/Famicom, and NSO GameCube) to be used with [Cemu](http://cemu.info/) using [Cemuhook](https://sshnuke.net/cemuhook/) / `DSUController` / `SDLController`, [Citra](https://citra-emu.org/), [Dolphin](https://dolphin-emu.org/), [Yuzu](https://yuzu-emu.org/), and system-wide across Windows and Linux — exposing Xbox 360 (XInput), Native Switch Pro, DualSense (PS5), or DualShock 4 virtual controllers with 6-axis motion and HD Rumble (via `/dev/uhid` & `/dev/uinput` on Linux, and `ViGEmBus` & `VIIPER` on Windows).

It also allows using the gyro to control your mouse, using the Joy-Con 2 optical mouse sensor directly on a desk surface, and remapping special buttons (SL, SR, Capture, Home) to keyboard/mouse bindings.

If anyone would like to donate to the original creator (Davidobot), [you can do so here](https://www.paypal.me/DavidKhachaturov/5).

#### Original creator note
Thank you for using my software and all the constructive feedback I've been getting about it. I started writing this project a while back and have since then learnt a lot more about programming and software development in general. I don't have too much time to work on this project, but I will try to fix bugs when and if they arise. Thank you for your patience in that regard too!

It's been quite a wild ride, with nearly **590k** (!!) official download on GitHub and probably many more through the nightlies. I think this project was responsible for both software jobs I landed so far, so I am quite proud of it.

### Screenshot
![Example](https://github.com/d3xMachina/BetterJoy/assets/16732772/2cb06404-5484-480b-a733-2db72fdf043d)

# Downloads
Go to the [Releases tab](https://github.com/undecimer/BetterJoy2/releases/)!

> **Requirements:**
> - **Windows:** [.NET 10.0 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) on Windows 10/11 (build `10.0.22621.0` or newer recommended for full Switch 2 BLE support).
> - **Linux:** Self-contained `linux-x64` tarball — no `.NET` runtime installation required.

# How to use
1. Install drivers
    1. Read the READMEs (they're there for a reason!)
    2. Run *Drivers/ViGEmBus_1.22.0_x64_x86_arm64.exe*
    3. Run *Drivers/HidHide_1.5.230_x64.exe* (optional but recommended to hide the default device)
    4. Restart your computer
2. Run *BetterJoy.exe*
    1. Run as Administrator if your keyboard/mouse button mappings don't work
3. Connect your controllers.
4. Start your game or emulator and configure your controller.
5. If you use Cemu:
    1. For motion controls via the built-in UDP server (`MotionServer = true`), ensure Cemu uses **DSUController** (`127.0.0.1:26760`), or enable `ShowAsDS4 = true` (with `ShowAsXInput = false`) in `BetterJoy.dll.config` (or the app configuration panel) to expose a virtual DualShock 4 controller with 6-axis IMU for **SDLController**.
    2. If using Joy-Cons, CemuHook will detect two controllers - each will give all buttons, but choosing one over the other just chooses preference for which hand to use for gyro controls.
    3. Turn rumble up to 70-80% if you want rumble.

* You can use Pro Controllers, Joy-Cons, and NSO controllers as Xbox 360 (XInput), Native Switch Pro, DualSense (PS5), or DualShock 4 controllers on your PC — switch globally or per controller (with synchronized Joy-Con pairs)!

# Linux Support (Beta — Fedora / Arch / Ubuntu / SteamOS)

BetterJoy2 now includes a **native Linux backend** (`BetterJoy.Linux` daemon + CLI) and **native multi-desktop GUIs** (`BetterJoy.App`: GTK4/Libadwaita, KDE Breeze/Kirigami, and Avalonia fallback), sharing the exact same Switch 1 & Switch 2 protocol/calibration/DSU/Opus engine via `BetterJoy.Core`.

**Zero kernel modules or out-of-tree BlueZ patches required:**
- **Virtual gamepads & input:** Native Linux `/dev/uhid` virtual **Switch Pro** (`057e:2009`), **DualSense** (`054c:0ce6`), and **DualShock 4** (`054c:09cc`) HID devices with complete Sony report descriptors, 6-axis Gyro & HD Rumble, plus `/dev/uinput` (Xbox 360 `xpad`, Force Feedback fallback, and relative mouse & keyboard for **Joy-Con 2 optical desk mouse**, gyro-to-mouse, and remaps on Wayland/X11/Gamescope).
- **Double-input hiding:** True kernel-level `libusb` Interface-0 claim for Switch 2 USB-C (leaving USB Audio untouched) + `EVIOCGRAB` physical evdev grab (Linux equivalent of HidHide).
- **Switch 1 & Switch 2 USB-C:** `libhidapi-hidraw` (UTF-32 `wchar_t` aware) + `PF_NETLINK` hotplug + `libusb-1.0` vendor bulk channel (with HID output-report fallback).
- **Switch 2 BLE wireless:** Raw `AF_BLUETOOTH` L2CAP ATT sockets (`BT_SECURITY_LOW`) + BlueZ `AdvertisementMonitor1` / D-Bus LE advertisement scanner (`Tmds.DBus.Protocol`) with live `AutoDiscoverSwitch2Ble` toggle — bypasses BlueZ GATT/SMP pairing quirks!
- **Pro Controller 2 3.5 mm headset audio (PipeWire/PulseAudio):**
  - **BLE:** 48 kHz stereo 96 kbps CBR CELT-only Opus loopback stream (`libpulse-simple` + `Concentus`).
  - **USB-C:** UAC1 sink/source management via `pactl`, auto-unmute/mute TRRS mic on plug/unplug, and optional default microphone auto-switching.
- **Cemuhook DSU gyro server:** `127.0.0.1:26760` (compatible with Cemu, Dolphin, Eden/Yuzu, Ryujinx, RetroArch).

### Linux Quick Install

**Option A — Prebuilt release (no .NET SDK required):**
Download `BetterJoy2-v9.0.0-rc.3-linux-x64.tar.gz` from the [Releases tab](https://github.com/undecimer/BetterJoy2/releases/), then:

```bash
tar -xzf BetterJoy2-v9.0.0-rc.3-linux-x64.tar.gz
cd BetterJoy2-v9.0.0-rc.3-linux-x64
./install.sh
```

**Option B — Build from source:**
Requirements: `.NET 10 SDK`, `hidapi`, `libusb`, `pipewire-pulse`/`libpulse`, `bluez` (for BLE).

```bash
./linux/install.sh
```

Both options install `betterjoy` (CLI/daemon) and `betterjoy-gui` (GNOME GTK4/Libadwaita, KDE Breeze/Kirigami, Avalonia fallback) to `~/.local/lib/betterjoy`, link launchers into `~/.local/bin`, install the desktop entry, icons, `systemd --user` service, GNOME Shell Quick Settings extension (`betterjoy@undecimer.github.io`), KDE Plasma 6 applet (`org.betterjoy.plasma`), and udev rules (`/etc/udev/rules.d/70-betterjoy.rules` + `/etc/udev/rules.d/99-betterjoy-uinput.rules`).

### Linux Usage
```bash
betterjoy doctor              # Verify /dev/uinput, /dev/uhid, libs, udev v4, Bluetooth, DSU port
betterjoy setup-udev          # Install/upgrade udev rules and load uinput/uhid modules
betterjoy mode global switchpro  # Switch global output (xbox360|switchpro|dualsense|ds4|none)
betterjoy run                 # Start daemon (DSU :26760 + USB/HID + BLE + IPC socket)
betterjoy quit                # Cleanly stop the running daemon or GUI
betterjoy status              # Show connected controllers
betterjoy pair --timeout 15   # Hold SYNC on a Switch 2 controller to pair over BLE
betterjoy config set SwapAB true
betterjoy-gui                 # Launch native desktop app (auto-wakes existing instance or runs in-process)
```

To run BetterJoy2 automatically on login:
```bash
systemctl --user enable --now betterjoy.service
```

> **Tip:** If `joycond` is installed and running, stop it (`sudo systemctl disable --now joycond`) to avoid duplicate virtual controllers for Switch 1 devices.

# More Info
Check out the [wiki](https://github.com/Davidobot/BetterJoy/wiki)! There, you'll find all sorts of goodness such as the changelog, description of app settings, the FAQ and Problems page, and info on how to make BetterJoy work with Steam *better*.

# Connecting and Disconnecting the Controller
## Switch 2 Controllers (BLE & USB-C)
### Bluetooth LE Mode
* Ensure Windows Bluetooth is enabled and BetterJoy is running (do **not** manually pair the Switch 2 controller in Windows Bluetooth Settings).
* Hold the **Sync** button on the top of the controller until the player LEDs start flashing - BetterJoy's BLE watcher automatically discovers the controller, completes in-protocol host bonding, and initializes input/IMU/rumble.
* Once bonded to your PC, press any button to wake and reconnect automatically while BetterJoy is running.

### USB-C Mode
* Plug the Switch 2 Pro Controller or NSO GameCube Controller into your PC with a USB-C cable. BetterJoy detects the controller via USB HID hotplug and filters out duplicate/synthetic Bluetooth HID nodes automatically.
* **3.5 mm Headset Jack Audio (Pro Controller 2, firmware `2.x+`):**
  * **Output (`EnablePro2Audio = true`):** Over **USB-C**, Windows exposes the controller's UAC1 `Switch 2 Pro Controller` stereo headphone endpoint via `usbaudio.sys`; BetterJoy unmutes it and automatically bridges your default Windows playback audio while a headset is plugged in (or yields cleanly if `Switch 2 Pro Controller` is already selected as the Windows default output device). Over **BLE**, plugging headphones into the 3.5 mm jack starts a low-latency Opus CELT loopback stream from your default Windows audio playback device directly to the controller.
  * **Microphone Input over USB-C (`EnablePro2UsbMic = true`, `AutoSwitchPro2UsbMic = true`):** Requires a wired USB-C connection and a 4-pole (CTIA TRRS) headset. While a headset is plugged into the 3.5 mm jack, BetterJoy unmutes the native UAC1 `Switch 2 Pro Controller` microphone (`Microphone` / `Micrófono`) and can temporarily switch Windows' default recording and communications device to it, automatically muting the mic and restoring your previous default microphone when unplugged or disconnected. *(BLE microphone capture is not supported because the BLE mic packet codec is undocumented.)*

## Switch 1 Controllers
### Bluetooth Mode
 * Hold down the small button (sync) on the top of the controller for 5 seconds - this puts the controller into broadcasting mode.
 * Search for it in your bluetooth settings and pair normally.
 * To disconnect the controller - hold the home button (or capture button) down for 2 seconds (or press the sync button). To reconnect - press any button on your controller.

### USB Mode
 * Plug the controller into your computer.

## Disconnecting \[Windows 10\]
1. Go into "Bluetooth and other devices settings"
1. Under the first category "Mouse, keyboard, & pen", there should be the pro controller.
1. Click on it and a "Remove" button will be revealed.
1. Press the "Remove" button

# Building

## Visual Studio (IDE)

1. If you didn't already, install **Visual Studio Community 2026** via
   [the official guide](https://docs.microsoft.com/en-us/visualstudio/install/install-visual-studio?view=vs-2026).
   When asked about the workloads, select **.NET Desktop Development** (including the **.NET 10.0 SDK** and **Windows 11 SDK 10.0.22621.0**).
2. Get the code project via Git (`git clone --recurse-submodules https://github.com/undecimer/BetterJoy2.git`)
3. Open Visual Studio Community and open the solution file (*BetterJoy.sln*).

### For a production build :

4. Right click on "BetterJoy" in The Solution Explorer -> "Publish..." -> Click "Publish".
5. The build is in the `build\` folder

### For a standard build :

4. Open the NuGet manager via *Tools > NuGet Package Manager > Package Manager Settings*.
5. You should have a warning mentioning *restoring your packages*. Click on the **Restore** button.
6. You can now run and build BetterJoy.

## Visual Studio Build Tools / .NET CLI
1. Install **.NET 10.0 SDK** and **Visual Studio Build Tools** via
   [the official link](https://visualstudio.microsoft.com/downloads/#build-tools-for-visual-studio-2026).
2. Install **NuGet** by following
   [the official guide](https://docs.microsoft.com/en-us/nuget/install-nuget-client-tools#nugetexe-cli).
   You should follow the section for ***nuget.exe***.
   Verify that you can run `nuget` from your favourite terminal.
3. Get the code project via Git (`git clone --recurse-submodules https://github.com/undecimer/BetterJoy2.git`)

### For a production build :

4. Ensure local native submodules (`hidapi.dll`, `ViGEm.NET`, `WindowsInput`) and driver installers in `dist\Drivers\` are built/present.
5. Run `PUBLISH.bat` (or `dotnet publish BetterJoy\BetterJoy.csproj -p:PublishProfile=Properties\PublishProfiles\FolderProfile.pubxml`).
6. The build and `BetterJoy.zip` package are in the `build\` folder.

### For a standard build :

4. Open a terminal (*cmd*, *PowerShell*, ...) and enter the folder with the source code.
5. Restore and build the app:
   ```
   dotnet build BetterJoy\BetterJoy.csproj -c Release
   ```
   Or using `nuget restore` and MSBuild:
   ```
   msbuild .\BetterJoy.sln -p:Configuration=CONFIGURATION -p:Platform=PLATFORM -t:Rebuild
   ```
   The available values for **CONFIGURATION** are *Release* and *Debug*.
   The available values for **PLATFORM** are *x86* and *x64* (you want the latter 99.99% of the time).
6. You have now built the app. See the next section for locating the binaries.

## Binaries location
The built binaries are located under

*BetterJoy\bin\Release\net10.0-windows10.0.22621.0* (or *BetterJoy\bin\PLATFORM\CONFIGURATION* with MSBuild)

where `PLATFORM` and `CONFIGURATION` are the ones provided at build time.

# Acknowledgements
* Switch 2 protocol research and implementation references:
  * [TommyWabg/Switch2Connect](https://github.com/TommyWabg/Switch2Connect) — BLE initialization, host LTK pairing, input/IMU/rumble/mouse protocol documentation and implementation
  * [FingerlessCoder/joycon2pc](https://github.com/FingerlessCoder/joycon2pc) — WinRT BLE scanning and Switch 2 input/subcommand decoding in C#
  * [LeonChrome/XinHeLianSheng-Pro2-Bridge](https://github.com/LeonChrome/XinHeLianSheng-Pro2-Bridge) — Switch 2 Pro Controller USB/HID protocol reference
* Fork base: [d3xMachina/BetterJoy](https://github.com/d3xMachina/BetterJoy) (BetterJoy v8.5 LTS) and original creator [Davidobot/BetterJoy](https://github.com/Davidobot/BetterJoy).

A massive thanks goes out to [rajkosto](https://github.com/rajkosto/) for putting up with 17 emails and replying very quickly to my silly queries. The UDP server is also mostly taken from his [ScpToolkit](https://github.com/rajkosto/ScpToolkit) repo.

Also I am very grateful to [mfosse](https://github.com/mfosse/JoyCon-Driver) for pointing me in the right direction and to [Looking-Glass](https://github.com/Looking-Glass/JoyconLib) without whom I would not be able to figure anything out. (being honest here - the joycon code is his)

Many thanks to [nefarius](https://github.com/ViGEm/ViGEmBus) for his ViGEm project! Apologies and appreciation go out to [epigramx](https://github.com/epigramx), creator of *WiimoteHook*, for giving me the driver idea and for letting me keep using his installation batch script even though I took it without permission. Thanks go out to [MTCKC](https://github.com/MTCKC/ProconXInput) for inspiration and batch files.

A last thanks goes out to [dekuNukem](https://github.com/dekuNukem/Nintendo_Switch_Reverse_Engineering) for his documentation, especially on the SPI calibration data and the IMU sensor notes!

Massive *thank you* to **all** code contributors!

Icons (modified): "[Switch Pro Controller](https://thenounproject.com/term/nintendo-switch/930119/)", "[
Switch Detachable Controller Left](https://thenounproject.com/remsing/uploads/?i=930115)", "[Switch Detachable Controller Right](https://thenounproject.com/remsing/uploads/?i=930121)" icons by Chad Remsing from [the Noun Project](https://thenounproject.com/). [Super Nintendo Controller](https://thenounproject.com/themizarkshow/collection/vectogram/?i=193592) icon by Mark Davis from the [the Noun Project](https://thenounproject.com/); icon modified by [Amy Alexander](https://www.linkedin.com/in/-amy-alexander/). [Switch Nintendo 64 Controller](https://thenounproject.com/icon/game-controller-193588/) icon by Mark Davis from the [the Noun Project](https://thenounproject.com/); icon modified by [d3xMachina](https://www.github.com/d3xMachina). [NES Controller](https://thenounproject.com/icon/nes-gamepad-949405/) icon by Viktor Korobkov from [the Noun Project](http://thenounproject.com/); icon modified by anon.
