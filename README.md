# PiTools
Tools and application used for Debian, and RPI

Looks after Raspberry Pis that have no screen, keyboard or mouse: over SSH with short commands, or in a browser with **.Net PI Utilities**, a web app that runs on the Pi itself.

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
| Services and their logs | `services`, `peek-logs` | |

`help` lists all commands. Settings that could cut off the connection undo themselves after two minutes, unless you confirm them.

## Needs
- A 64-bit Raspberry Pi OS or Debian, version 12 or later. The hardware pages are made for the Raspberry Pi.
- To build it: Windows with the .NET 10 SDK, and PowerShell. The Pi doesn't need .NET.

## Install
Build the package and install it on a Pi over SSH, from Windows:

```powershell
.\deploy.ps1 user@raspberrypi
```

Or build only the package, which ends up in `dist`:

```powershell
.\package.ps1 -Runtime linux-arm64
```

Copy it to the Pi, and install it there:

```bash
sudo apt install ./dotnet-linux-utils_*_arm64.deb
```

Then run `webdevkit` on the Pi to start the web app and see its address. Log in with a user of the Pi. Only users that may use `sudo` can change settings.

## What is where

| Folder | |
|---|---|
| `DotnetBash` | The library that does the work |
| `DotnetLinuxUtils` | The commands |
| `DotnetLinuxWeb` | The web app |
| `Packaging` | What the Debian package consists of, besides the programs |
| `Bin`, `Scripts` | Launchers and scripts to use without the package |

## License
[MIT](LICENSE). Parts by others keep their own licenses, see [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES.md).
