# Twinkle Night

A small Windows tray app for getting ready for bed. Double-click its icon and every monitor goes to
brightness 0 with Night Light at 100%. Double-click again and everything goes back to how it was. If
you leave it on, it ends by itself when your night does (11 AM unless you change it).

![The panel over the tray: brightness and night light sliders, Bed mode and Rules](panel.png)

(Picture from before rules; the notes next to the sliders read a little differently now.)

## What it does

- **Panel:** click the tray icon for brightness and Night Light sliders. Click anywhere else and it closes.
- **Bed mode:** double-click the tray icon, or use the button in the panel. It beats every rule. It ends
  when you switch it off or when its night ends: where the night light rule it started in ends, or at 11 AM
  if none was running.
- **Brightness:** one slider for all monitors. Scrolling on the tray icon changes it too, 5% a step.
- **Rules:** as many as you want, one row each, in words: "Every night, 11 PM to 9 AM: after 3 min away,
  brightness 0% and night light 100%". Under it the row says what the rule is doing now, like "On now until
  9:00 AM" or "Next at 11:00 PM". Click a row to change it. Each rule has a window of time (it can cross
  midnight, and the same start and end means all day), the days it starts on (a 10 PM to 8 AM rule on
  weekdays runs Monday to Friday nights), and whether it waits for you to be away: some minutes without
  mouse, keyboard or game controller. It sets brightness, night light or both, and doesn't change the rest.
  The label is optional and only names the rule in the list. A switch turns a rule off without deleting it,
  and Duplicate makes a variant, like a weekend night that ends later. Delete can be undone from the line at
  the bottom. It starts with night light 50% from 11 PM to 11 AM, in place of your Windows schedule, plus
  a rule you can switch on: brightness 0 and night light 100% once you're away 5 minutes.
- **Saving:** there is no Save button. Every change saves by itself a moment later, and the line at the
  bottom of the window says "Saved". Times save when you leave their box; one it can't read turns red.
- **Which rule wins:** where rules overlap, the lower one in the list wins, and a rule that waits for you
  to be away beats one that doesn't. Brightness and night light are decided apart, so a rule that doesn't
  change brightness leaves it to the others. A full screen game or video doesn't count as away.
- **When rules end:** night light goes off if a rule turned it on, and the screens go back to the
  brightness they had before the rules changed it. A change you make by hand stays until the rules change
  their answer, and it wins over that old brightness.
- **Pause:** the button at the top of the Rules window pauses them until the rules running now end (6 AM
  if none is). Right-clicking the tray icon also pauses them for an hour. While paused, night light goes
  off and brightness comes back. Bed mode still works.

Rules and starting with Windows are behind the Rules button in the panel.

It uses Windows' own Night Light, so screenshots and color profiles stay as they are. If the PC crashes
in bed mode, the screens go back to their old brightness the next time the app starts.

## Install

You need Windows 10 or 11. There is nothing to download besides this repo: Windows already has the
compiler.

1. Download the repo (Code, then Download ZIP) and unzip it where you want the app to live.
2. Double-click `build.cmd`. It makes `TwinkleNight.exe` and runs its tests. If Windows warns about a
   file from the internet, pick More info, then Run anyway. PCs with Smart App Control on may block it.
3. Open `TwinkleNight.exe` and switch on "Start with Windows" at the bottom of its window.

Windows hides new tray icons. Drag this one out of the `^` menu onto the taskbar so you can double-click
it.

Night Light has to have been turned on at least once in Windows Settings. Brightness needs monitors with
DDC/CI, which is often a switch in the monitor's own menu. Laptop screens don't have it, so there only
Night Light changes.

While it runs, Windows' own Night Light schedule is off, because two schedules would fight. Quit from the
tray menu turns it back on. Don't run it next to another brightness app, for the same reason.

To update, quit the app from its tray menu, then run `build.cmd` again. Settings are in
`%APPDATA%\TwinkleNight\settings.txt`, one rule per line, and you can edit them by hand while the app is
closed:

```
rule on 23:00-11:00 days=every when=always brightness=as-is light=50
rule on 23:00-09:00 days=fri,sat when=idle-3min brightness=0 light=100 name=Weekend
```

`days` is `every`, `weekdays`, `weekends` or a list like `mon,wed,fri`. `brightness` and `light` are a
percent or `as-is`, and `light` can also be `off`. Settings from an older version, with night light
times and one idle option, turn into rules the first time the new version starts.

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
