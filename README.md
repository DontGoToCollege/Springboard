# Springboard

A classic Start menu and taskbar for Windows 11, with your own themes.

Springboard brings back a Windows 7 style Start menu (pinned apps, all programs, search and power options on the Win key), lets you tweak the taskbar (position, never combine, labels, small icons), restores the classic File Explorer right-click menu and command bar, and lets you skin it all with your own colours and transparency.

## Download

Get the latest version from the [Releases page](https://github.com/DontGoToCollege/Springboard/releases). There's nothing to install: download it and run it.

## How to use it

Run `Springboard.exe`. It sits in the system tray: press the Win key or click Start to open the menu, and right-click the tray icon for settings. Every change can be undone from the settings window.

Springboard loads a small helper (`SpringboardHook-<version>.dll`, saved in `%LOCALAPPDATA%\Springboard`) into Windows' taskbar process so later versions can change the taskbar from the inside. It takes the helper back out when you quit Springboard. To close Springboard from a script, run `Springboard.exe --quit`.

*Springboard is in early development, so not all of this works yet.*

## License

MIT: free for anyone to use, change and share. See [LICENSE](LICENSE).

Includes [Microsoft Detours](https://github.com/microsoft/Detours) (MIT), see [its licence](src/SpringboardHook/detours/LICENSE.md).
