<img src="docs/icon.png" width="96" alt="BladeTune icon">

# BladeTune

Gives every game on a Razer Blade its own performance mode, and works out the right one while you play.

![The Now page: the mode for the running game and live readings](docs/now.png)

*Sample readings.*

Synapse has one Custom setting for everything. BladeTune keeps a list with a mode per game: it sets the CPU level, GPU level and fans when a game starts, and goes back to Balanced when it closes. While you play it records temperatures, power and FPS, and turns a level down when the game doesn't need it or up when the game is held back.

It changes power and fan settings through an unofficial tool, so use it at your own risk. Not affiliated with Razer.

## Supported laptops

BladeTune can control the laptops that [razer-laptop-tools](https://github.com/stvnksslr/razer-laptop-tools) v0.8.2 knows:

| Laptop | Model number | State |
|---|---|---|
| Blade 16 (2023), any NVIDIA GPU | RZ09-0483 + any letter | Tested on one: RZ09-0483U, Core i9-13950HX, RTX 4090 |
| Blade 14 (2023), any NVIDIA GPU | RZ09-0482 + any letter | Should work, not tested on a real one. It has an AMD processor, whose sensor names are handled but were only tried with made-up readings |

The power limits differ per GPU, so the installer measures yours instead of assuming them. Other Blades need support in razer-laptop-tools first. If you try one that isn't marked as tested, please open an issue and say how it went.

Your model number is on the bottom of the laptop, or run this in PowerShell:

```powershell
(Get-ItemProperty HKLM:\HARDWARE\DESCRIPTION\System\BIOS).SystemSKU
```

## What it does

- **A mode per game.** A new game brings up a small popup to pick one. Ctrl+Alt+Shift+P opens the same menu during a game. If a game reacts to those keys, let your keyboard program (in Synapse: Launch > Launch Program) start `app\BladeTune Menu.exe` instead: it opens the menu without sending the game a key. A keyboard that handles its own Fn key can send F22, which does the same.
- **Modes for every screen.** A game can have one mode on a 4K 60 Hz TV and another on a 120 Hz one: your picks, and what Autotune learns, are kept for each screen model and come back a few seconds after it becomes the main screen. On a new screen every game starts with the mode it had last. `app\screens\names.txt` has the screens' names; give two the same name and they share one set. An empty file named `screens-off` in the `app` folder keeps one set for all.
- **Autotune.** A game keeps its mode for its first hour of play, and only what is measured after that counts. A mode you pick yourself gets a new hour. After enough real play (menus, videos, idle time and time with another window in front don't count) it tries a neighbouring mode, compares FPS and stutter, and keeps the better one. It doesn't add power for frames your screen can't show, and each screen has its own memory, so a TV and the laptop can end up on different modes. It aims for FPS first, then for the lowest mode that keeps it, and looks for that sooner when the processor runs at 95 °C or more (5 below the limit of these processors). After about 45 minutes without a reason to change, the mode counts as settled, but autotune keeps watching. Time when other programs keep the processor or the NVIDIA chip busy doesn't count either. Games that run on the processor's own graphics are judged by FPS and the processor only.
- **A lock per game.** Lock a game on its mode (Now, Games or Autotune page, or the menu) and autotune leaves it alone. You can still pick another mode yourself, and the lock stays on that one.
- **Boost.** When a game on Full is held back by the processor's power limit, autotune tries CPU boost. It stays only if FPS goes up by at least 5% and the processor stays under 95 °C. To rule it out, delete the `Boost` line in `app\game-profiles.txt`. The installer switches it off by itself if your laptop doesn't have it.
- **Room for other programs.** If something else is busy (a compile, an image model) and the game loses FPS over it, the game gets a higher CPU or GPU level until that's done, when more power can help. It's never saved as the game's mode, the other program isn't slowed down, and it's off on battery.
- **Extra power for heavy work.** With no game running and the laptop on Balanced, a program that keeps the CPU or the GPU at its power limit for about 2 minutes (a compile, a render, an AI job) gets that part raised to High, with normal fans. It goes back after 2 quiet minutes. Windows Defender's scans don't count. Plugged in only, and a mode you picked yourself is left alone.
- **Benchmarks.** Cinebench, 3DMark and other common ones run in one fixed mode, so scores can be compared: Boost for CPU benchmarks, Full for the rest. Pick another mode while one is open to use that instead. One switch in Settings turns this and the extra power for work off.
- **Battery.** Unplugged, the laptop goes to Silent. Games still ask for their own mode and get what the battery can give.
- **A popup when the mode changes.** A small message at the bottom right of your main monitor for a few seconds: what happened and the new mode, for example a game starting or closing, heavy work, a movie, or plugging in. You can turn it off in Settings.
- **An overlay.** It comes back on the monitor it was on after a restart. Alt+B shows a slim strip with FPS, processor and graphics load and temperature, VRAM and RAM. On the Overlay page you choose what it shows, its order, size, place and rows, how see-through it is, and at which FPS and temperatures the colors change. In a game it uses the recorder's numbers, once a second. Without a game and plugged in it keeps HWiNFO running for the CPU temperature. A game in exclusive full screen covers it.
- **Fans.** Four choices on the Fans page: the laptop's own curve (standard, and then BladeTune sends the fans nothing), a custom curve, a fixed speed for each fan, or both at full speed. Plugged in and on battery each have their own choice. A custom curve has four graphs of temperature to speed: processor and graphics, each for fan 1 and fan 2. Drag the points and save it under your own name next to Medium, High and Aggressive. Those three have the shape of the laptop's own curve (measured on a 2023 Blade 16) and start 10, 20 and 30 degrees earlier, so they always run at least as fast as it does. Each fan runs at whichever side asks for more. The laptop's own curve is drawn too, as measured on your laptop, for the mode it is in (it runs its fans faster in Custom than in Balanced): while it runs, the app notes speeds and temperatures in `app\fan-log.csv` (an empty file named `fan-log-off` stops that). Processor temperatures are averaged, so a short spike doesn't make the fans jump, and when the laptop gets hot both go to full speed whatever you picked. The laptop itself limits how fast fans speed up, about 1,500 RPM a minute, also with Max fans. Quiet mode uses the laptop's own curve. In Custom modes the 2023 Blade 16 keeps fans set this way at 3,800 RPM or more. Made on a 2023 Blade 16, untested on the Blade 14.
- **Quiet mode.** Keeps everything on Silent with max fans off, games too: for an hour, until the next morning, until you power on again, or until you change it. Only the last one survives a PC restart.
- **Sleep with the controller (off by default).** Hold a button combination on a PlayStation controller for 2.5 seconds and the laptop goes to sleep. On a DualSense Edge that can be both Fn buttons and both back buttons, which games don't use. Turn it on in Settings.
- **Movies.** Silent for as long as VLC has a video open, with no game running and plugged in. To turn it off, make an empty file named `movie-off` in the `app` folder.
- **A clean start.** After a PC restart the laptop starts on Balanced, or on Silent on battery, and not on the mode Synapse saved. A game that is already running gets its own mode.
- **Active time.** Hours per game and per day, counted from the recordings: only while the game is in front and you did something in the last 5 minutes. It stays on your PC, in `app\playtime.txt`.
- **An app** with live readings, the game list, what autotune did and why, battery settings, and a history to compare sessions.
- **Claude lookups (optional, off by default).** With [Claude Code](https://claude.com/claude-code) installed and signed in, it can look up how a game runs and suggest a mode. It uses your own plan. See Privacy for what it sends.

![The Games page: one mode per game](docs/games.png)

| Mode | CPU | GPU | Fans | For games that |
|---|---|---|---|---|
| Boost | boost | high | max | need more than Full gives the CPU. The hottest mode |
| Full | high | high | max | need everything |
| CPU heavy | high | medium | max | lean on the CPU |
| CPU bound | high | low | max | are held back by the CPU only |
| GPU heavy | medium | high | max | lean on the GPU |
| GPU bound | low | high | max | are held back by the GPU only |
| Light | medium | low | auto | are easy to run |
| Low | low | low | auto | are very easy to run |

You can also use Balanced, Silent or `ignore` (not a game). The levels can be changed on the Settings page.

## Install

Needs a supported laptop (above), Windows 11, an NVIDIA GPU and .NET Framework 4 (part of Windows).

1. Download this repository and put it where it can stay, for example `C:\Tools\BladeTune`.
2. Get `bhelper.exe` from [razer-laptop-tools](https://github.com/stvnksslr/razer-laptop-tools/releases) (made and tested with v0.8.2) and put it in the `app` folder. Run `app\bhelper.exe status`: it should show your performance mode.
   If it says your 2023 Blade 14 or 16 is not supported, the letter at the end of your model number is probably different from the one it knows (X for the Blade 14, T for the Blade 16). `setup\Patch-Bhelper.ps1` makes a copy with yours; read the top of that file first.
3. In PowerShell, in the BladeTune folder:

   ```powershell
   powershell -ExecutionPolicy Bypass -File Install.ps1
   ```

   This builds `BladeTune.exe` from the source, measures your laptop's power limits and starts it. No admin rights needed. Measuring takes about a minute and a half with the charger in and no games open: it tries each GPU level, then keeps the processor busy, so the fans spin up. Your mode is put back afterwards. `-NoMeasure` skips it, and `setup\Measure-Laptop.ps1` does it later.
4. For FPS, temperatures and autotune, install the two sensor tools:

   ```powershell
   winget install Intel.PresentMon.Console
   ```
   ```powershell
   winget install REALiX.HWiNFO
   ```

   Then run this once in an **admin** PowerShell:

   ```powershell
   powershell -ExecutionPolicy Bypass -File setup\Setup-Sensors-Admin.ps1
   ```
5. Optional, for longer battery life: `setup\Setup-Battery-Caps-Admin.ps1` (admin) limits CPU and GPU clocks on battery (3000 and 1500 MHz; `-CpuMHz` and `-GpuMHz` change that).

**Updating:** close your games, copy the new files over the old ones (your settings and recordings stay), and run `Install.ps1` again. It tells you if the sensor setup has to run again too. Versions before December 29, 2026 used the power limits of an RTX 4090 Blade 16 on every laptop, so those are measured again once. Game lists from before Boost don't have that mode: add `Boost = CPU boost, GPU high, fans max` under `[modes]` in `app\game-profiles.txt` if you want it.

Synapse can stay installed. It sets a mode of its own when it closes, starts or opens its window, and BladeTune puts yours back. After a Synapse restart that takes about 20 to 30 seconds. A mode you pick in Synapse during a game is left alone until the game closes, but wait about a minute after Synapse starts before you pick one there. While the laptop's own screen is off, BladeTune also closes Synapse's "Screen Refresh Rate" message, which otherwise pops up whenever you plug in. An empty file named `synapse-note-off` in the `app` folder leaves that message alone.

**Optional: the laptop screen at 60 Hz in quiet mode.** This needs a small extra program that Windows can't build by itself. With the Visual C++ Build Tools installed, run this in their command prompt, in the BladeTune folder:

```
cl /EHsc /O2 /MT /std:c++20 src\panelhz.cpp /Fe:app\panelhz.exe user32.lib
```

An empty file named `quiet-60hz-off` in the `app` folder turns it off again.

## Settings

Most are on the app's Settings page. `app\config.json` has the rest:

| Name | What it is |
|---|---|
| `gpuWatts` | What your GPU may draw at each level, plugged in. `setup\Measure-Laptop.ps1` fills these in, and the checks and autotune use them. While they are empty (`null`), whatever needs them is skipped |
| `laptop`, `screens` | Filled in by the installer. Only used in Claude lookups |
| `gameFolders` | Extra game folders for the first start. After that, use the Settings page |
| `ignoreFolders` | Folders that never count as games |
| `fixGraphicsChip` | If a game runs on the processor's own graphics by mistake, set it to use the NVIDIA chip from the next start |
| `workCpuWatts` | From how many watts the CPU counts as held back by Balanced's power limit. Also measured. While it is empty, heavy work only raises the GPU |
| `claude` | `auto`, or the full path to `claude.exe` |

## Undervolting or benchmarking

Turn on **Pause changes** (or run `app\Toggle-Hold.ps1`) so the mode never changes during a test, and give the run a name under **Test label** to compare it in History. `app\Check.ps1` shows what the hardware is really doing before you start.

**An undervolt or overclock, on the CPU or GPU, can cause unexpected results.** BladeTune can't tell that you changed one, so what autotune learned before may no longer fit. Choose "Tune again" for your games after a change.

## Remove it

If you ran the admin setups, undo them first in an admin PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File setup\Setup-Battery-Caps-Admin.ps1 -Undo
```
```powershell
powershell -ExecutionPolicy Bypass -File setup\Setup-Sensors-Admin.ps1 -Undo
```

Then:

```powershell
powershell -ExecutionPolicy Bypass -File Uninstall.ps1
```

Your settings and recordings stay in the `app` folder until you delete it.

## Privacy

Recordings, logs and the game list stay on your PC and are left out of git. "Last input" only records how long ago a key, mouse or controller was used, never which one. While a game runs, recordings also note the name of the other program that uses the most processor or graphics time, and the log notes which program got extra power for heavy work. Nothing goes online unless you turn on Claude lookups.

A lookup goes to Claude, which searches the web. It sends the game's name and Steam number or program file name, the laptop and screens from `config.json`, your modes and GPU limits, and what BladeTune measured for that game. To tell games from apps it sends a new program's file name, folder name, product and company name, and which common game or app libraries are next to it. It never sends the full path.

## Credits

BladeTune doesn't include these programs; you install them yourself.

- [razer-laptop-tools](https://github.com/stvnksslr/razer-laptop-tools) by stvnksslr (MIT): `bhelper.exe`, which talks to the laptop
- [razer-ctl](https://github.com/sqmagellan/razer-ctl) by sqmagellan and Tarek Dakhran (MIT): the fan commands in `src\Ec.cs` and what they do on this laptop come from its documentation
- [PresentMon](https://github.com/GameTechDev/PresentMon) by Intel (MIT): frame times
- [HWiNFO](https://www.hwinfo.com/): temperatures, voltages and power. The free version is for personal use

Written with [Claude Code](https://claude.com/claude-code). [MIT license](LICENSE).
