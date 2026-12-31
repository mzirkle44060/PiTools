.Net PI Utilities is the web app of PiTools, also called WebDevKit. It runs on the Pi, and works on a phone too.

![The Health page on a phone](images/phone.png)

## Turn it on

```bash
webdevkit on
```

This starts it now and after every restart, and shows the address, such as `https://10.0.0.20:5443`.

| Command | What it does |
|---|---|
| `webdevkit` | Show whether it runs, and where to open it |
| `webdevkit off` | Stop it |
| `webdevkit cert` | Show how to get rid of the browser's warning |
| `services log webdevkit` | Show its log |

## Log in
Use your name and password on the Pi. Users that may use `sudo` are admins: they see all pages and can change things. Everybody else with an account there only sees **Health** and **History**, and can [chat with Claude](Claude-on-the-Pi) with their own rights.

Your name at the top right shows when and from where you logged in last, and when this login ends.

![The menu behind the user's name](images/user-menu.png)

## The certificate warning
The connection is encrypted, but the Pi made the certificate itself, so your browser doesn't know it yet. You can go on past the warning, or run `webdevkit cert`, which shows how a Windows PC can learn to trust it.

## Pages

| Page | What it is for |
|---|---|
| [Health, History](Health-and-history) | How the Pi is doing now, and how it did over the last 90 days |
| [Logs](Logs) | Search everything that the Pi and its programs wrote down |
| [All my Pis](All-my-Pis) | Several Pis at a glance |
| [GPIO pins](GPIO-pins) | What each pin does, and I2C, SPI and more |
| [Network, Wi-Fi](Network-and-Wi-Fi) | Addresses and Wi-Fi networks |
| [Router, RADIUS users](Router-and-access-point) | Share the internet connection, or add Wi-Fi to your network |
| [Security](Security) | Firewall, SSH keys and blocking |
| [Remote access](Remote-access) | Reach the Pi from anywhere |
| [Containers](Containers) | Docker apps |
| [Backups](Backups), [Alerts](Alerts), [Updates](Updates) | Keep it safe and up to date |

## Ask Claude
If Claude Code is installed, the round button at the bottom right opens a chat with [Claude](Claude-on-the-Pi) over any page.

## Settings
The gear next to the title opens the settings: the look, which services the Health page shows, the fan and Wi-Fi power saving.

![Themes and icons](images/themes.png)

The theme and icon count for everybody who opens this Pi's app. Give each Pi its own look, and you see at once which one you are on.

## Languages
The app follows the language of your browser: English, Spanish, French, German, Japanese or Chinese. Choose another one next to your name.
