# Twinkle Night

A small Windows tray app for getting ready for bed. Double-click its icon and every monitor goes to
brightness 0 with Night Light at 100%. Double-click again and everything goes back to how it was. If
you leave it on, it ends by itself when your night does (11 AM unless you change it).

![The panel over the tray: brightness and night light sliders, Bed mode and More settings](panel.png)

## What it does

- **Panel:** click the tray icon for brightness and Night Light sliders. Click anywhere else and it closes.
- **Bed mode:** double-click the tray icon, or use the button in the panel.
- **Brightness:** one slider for all monitors. Scrolling on the tray icon changes it too, 5% a step.
- **Night Light times:** as many as you want, each with its own strength. Windows has one strength for
  the whole night. It starts with 50% at 11 PM and off at 11 AM, in place of your Windows schedule.
  Bed mode ends at the next time set to 0%.
- **Idle (off by default):** a different strength after some minutes without mouse or keyboard, and
  brightness 0 too if you tick it. Touch the mouse or keyboard and it all comes back. A full screen game or
  video doesn't count as idle.

Times, idle and starting with Windows are under More settings:

![The settings window: night light times, the idle option and starting with Windows](window.png)

It uses Windows' own Night Light, so screenshots and color profiles stay as they are. If the PC crashes
in bed mode, the screens go back to their old brightness the next time the app starts.

## Install

You need Windows 10 or 11. There is nothing to download besides this repo: Windows already has the
compiler.

1. Download the repo (Code, then Download ZIP) and unzip it where you want the app to live.
2. Double-click `build.cmd`. It makes `TwinkleNight.exe` and runs its tests. If Windows warns about a
   file from the internet, pick More info, then Run anyway. PCs with Smart App Control on may block it.
3. Open `TwinkleNight.exe` and tick "Start with Windows".

Windows hides new tray icons. Drag this one out of the `^` menu onto the taskbar so you can double-click
it.

Night Light has to have been turned on at least once in Windows Settings. Brightness needs monitors with
DDC/CI, which is often a switch in the monitor's own menu. Laptop screens don't have it, so there only
Night Light changes.

While it runs, Windows' own Night Light schedule is off, because two schedules would fight. Quit from the
tray menu turns it back on. Don't run it next to another brightness app, for the same reason.

To update, quit the app from its tray menu, then run `build.cmd` again. Settings are in
`%APPDATA%\TwinkleNight`.

## Credit

This app exists because of [Twinkle Tray](https://github.com/xanderfrangos/twinkle-tray) by Xander
Frangos (MIT). The idea and the name come from there, and the icon is a new drawing modeled on its star
in a ring. Twinkle Tray does far more for brightness: a slider per monitor, hotkeys, profiles, contrast,
laptop screens. If you don't need the double-click, use that one. Twinkle Night is a separate app with its
own code, and isn't made or endorsed by Twinkle Tray.

The Night Light registry format comes from the notes in
[win-nightlight-cli](https://github.com/kvnxiao/win-nightlight-cli) by kvnxiao (MIT).

## License

MIT
