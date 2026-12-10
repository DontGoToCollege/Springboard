# Springboard

An original Start menu and taskbar customizer for Windows 11, in the spirit of StartAllBack, written from scratch.
**Never copy, unpack or reverse engineer StartAllBack/StartIsBack (or any repack of them):** Springboard is our own design and code.

## Build
- `.\publish.ps1`: Release single-file exe at the root plus `Versions\Archive\Springboard-<version>.exe`, after `--selftest` passes. Raise `<Version>` in `src\Springboard\Springboard.csproj` first.
- Quick check while working: `dotnet build src\Springboard\Springboard.csproj`, then `Springboard.exe --selftest` (results in `%LOCALAPPDATA%\Springboard\selftest.log`; app log `springboard.log` beside it).
- Tray app that stays running: uncompressed and no ReadyToRun on purpose (the release skill explains why).

## How it works (v0.1)
- **Separate app, no injection yet.** `InputHooks` runs low-level keyboard/mouse hooks on their own thread: a lone Win tap is swallowed and replayed after a dummy key (0xE8) so Windows' Start stays shut; a left click on the Start button is swallowed. Right-click on Start (Win+X) is left alone.
- Start button location: UI Automation `AutomationId=StartButton` (Windows 11 XAML taskbar), else the first square of the taskbar (classic taskbars such as StartAllBack draw an orb UIA can't see). Refreshed at most every 400 ms while the mouse is over the taskbar.
- `StartMenu` opens beside whichever edge the taskbar is on. Programs = both Start Menu\Programs folders merged + Store apps from the shell Apps folder (STA thread).
- `Tweaks` writes Windows' own registry values (TaskbarGlomLevel, IconSizePreference [community-documented], TaskbarAl, the classic context menu CLSID) and restarts Explorer via its 0x5B4 exit message.
- Settings: `%APPDATA%\Springboard\settings.json`; user themes: `%APPDATA%\Springboard\Themes\*.json`.

## Roadmap (owner chose the "patch Explorer" route, 2026-12-10)
Each stage is its own chat:
1. **Injection base:** a C++ x64 DLL (`src\SpringboardHook`, built with VS 18 Build Tools; hooking library: Microsoft Detours, MIT, vendored) loaded into the shell's explorer.exe by Springboard.exe, re-injected after Explorer restarts (TaskbarCreated). Talks to the app over a named pipe. Must unload cleanly.
2. **Start button inside Explorer:** take over Start clicks/Win key from inside the taskbar, replacing the outside hooks and the first-square guess.
3. **Taskbar on any edge / restyle:** Windows 11 24H2+ no longer contains the old taskbar code, so this means drawing our own taskbar. The biggest stage.
4. **Explorer command bar / ribbon** restyling.

## Known gaps in v0.1
- Secondary monitors' Start buttons aren't caught. No "recent programs" list. Blur shows square corners (use radius 0 with blur).
- Real-input tested 2026-12-10 (owner away) with StartAllBack's right-edge taskbar: Win/Start/search/pin/launch/Esc/Win+E/Explorer restart all pass. The taskbar tweaks' visual effect on Windows' own taskbar is untested (StartAllBack was drawing the taskbar).
- With another Start replacement (StartAllBack, Open-Shell) running, both fight over Win/Start; Springboard's hooks get the input first.
