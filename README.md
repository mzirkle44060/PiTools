# PiTools
Headless PI

## Install the current release
On a 64-bit Raspberry Pi OS, Debian or Ubuntu. Once per Pi:

```bash
curl -fsSL https://github.com/mzirkle44060/PiTools/releases/latest/download/pitools.asc | sudo tee /etc/apt/keyrings/pitools.asc >/dev/null
echo "deb [signed-by=/etc/apt/keyrings/pitools.asc] https://github.com/mzirkle44060/PiTools/releases/latest/download /" | sudo tee /etc/apt/sources.list.d/pitools.list
sudo apt update && sudo apt install pitools
```

Then start the web app with `webdevkit on`, which also shows its address. New versions come with your system's other updates.

The [wiki](https://github.com/mzirkle44060/PiTools/wiki) explains everything step by step.

## What it is

Looks after Raspberry Pis that have no screen, keyboard or mouse. There are three ways in, and they work side by side:

- **A tmux screen over SSH.** Log in, and your Pi's activity (`htop`), its live system log and a shell are side by side. If the connection drops, everything keeps running, and the next login brings you back to where you were.
- **Claude on the Pi, with `claude-pi`.** Claude Code gets a pane of its own in that screen, and knows this toolkit. Ask it why something is slow or failing, and it looks for itself. It asks before it does anything that needs administrator rights.
- **A web app, .Net PI Utilities.** It runs on the Pi itself, and has a page for almost everything below. It works on a phone too. Choose a theme and an icon for each Pi on the Settings page, light or dark. It speaks English, Spanish, French, German, Japanese and Chinese.

```
+----------+-------------------------+
|  htop    |  live system log        |
|          |                         |
+----------+-------------------------+
|  Claude  |  your shell             |
|          |  $ health               |
+----------+-------------------------+
```

Turn on what you want to use. The screen and Claude are for your own user on the Pi, the web app is for the whole Pi:

```bash
login-screen on          # opens at every SSH login
claude-pi install        # installs Claude Code. Needs a Claude account or an API key
login-screen claude on   # gives Claude its pane
webdevkit on             # starts the web app, now and after every restart
```

`webdevkit on` shows the address to open, such as `https://10.0.0.20:5443`. Log in there with your name and password on the Pi. Only users that may use `sudo` can change settings. The browser warns about the certificate the first time, because the Pi made it itself: `webdevkit cert` shows how to trust it. `webdevkit off` turns the web app off again.

New to tmux? `tmux-keys` shows the keys that matter.

## What it does

| Area | Command | Page in the web app |
|---|---|---|
| Health, temperature, power and drives | `health`, `voltage`, `fan`, `disk`, `usbstatus` | Health |
| History of temperature, load, memory and voltage | `machine-history` | History |
| Several Pis at a glance | `pis` | All my Pis |
| Network, Wi-Fi, router and access point | `network`, `wifi`, `router` | Network, Wi-Fi, Router |
| Users for Wi-Fi sign-in with RADIUS | `radius-users` | RADIUS users |
| GPIO pins, I2C, SPI and more | `pins` | GPIO pins |
| Docker containers | `containers` | Containers |
| Backups to a drive, another machine or the cloud | `backup` | Backups |
| Email when something is wrong | `alerts` | Alerts |
| System updates | `updates` | Updates |
| Firewall, SSH keys and blocking of attackers | `security` | Security |
| Remote access with Tailscale | `remote` | Remote access |
| Services and the system log | `services`, `peek-logs` | Health, Logs |
| The screen at SSH login | `login-screen`, `tmux-keys` | |
| Claude on the Pi | `claude-pi` | The chat button on every page |

`help` lists all commands. Settings that could cut off the connection undo themselves after two minutes, unless you confirm them.

## Needs
- A 64-bit Raspberry Pi OS or Debian, version 12 or later. The hardware pages are made for the Raspberry Pi.
- To build it: Windows with the .NET 10 SDK, and PowerShell. The Pi doesn't need .NET.

## Build it yourself
Build what is in this folder and install it on a Pi over SSH, from Windows, to try it out:

```powershell
.\deploy.ps1 user@raspberrypi
```

It counts as a test build of the version in `Directory.Build.props`. The release of that version replaces it with the next updates.

Or build only the package, which ends up in `dist`:

```powershell
.\package.ps1 -Runtime linux-arm64
```

Copy it to the Pi, and install it there:

```bash
sudo apt install ./pitools_*_arm64.deb
```

To publish a release, raise the version in `Directory.Build.props`, commit and push that, and then push a tag with the same version. GitHub builds, signs and publishes it:

```powershell
git tag v1.31.0
git push origin v1.31.0
```

## What is where

| Folder | |
|---|---|
| `DotnetBash` | The library that does the work |
| `DotnetLinuxUtils` | The commands |
| `DotnetLinuxWeb` | The web app |
| `Packaging` | What the Debian package consists of, besides the programs |
| `Bin`, `Scripts` | Launchers and scripts to use without the package |

## Languages
The web app and its alert emails follow the browser's language, or the one chosen next to the user's name. The commands are in English.

The translations are in `DotnetBash/Languages`, one file for each language, with the English text and its translation side by side. A text without a translation is shown in English. To correct one, change it there. To add a language, add a file, and its name to `Languages` in `DotnetBash/Texts.cs`.

## License
[MIT](LICENSE). Parts by others keep their own licenses, see [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES.md).
