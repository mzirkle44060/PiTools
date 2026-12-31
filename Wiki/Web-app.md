.Net PI Utilities is the web app of PiTools, also called WebDevKit. It runs on the Pi, and works on a phone too.

![The Health page on a phone](images/phone.png)

## Turn it on

```bash
webdevkit on
```

This starts it now and after every restart, and shows the address, such as `https://10.0.0.20:5443`.

With [remote access](Remote-access), it also shows the address that works from anywhere. To get rid of the number at the end, see [Settings](Settings#address-of-this-web-app).

| Command | What it does |
|---|---|
| `webdevkit` | Show whether it runs, and where to open it |
| `webdevkit off` | Stop it |
| `webdevkit ports standard` | Also use the usual ports of websites, 80 and 443 |
| `webdevkit cert` | Show how to get rid of the browser's warning |
| `services log webdevkit` | Show its log |

## Log in
![The login page](images/login.png)

Use your name and password on the Pi. Users that may use `sudo` are admins: they see all pages and can change things. Everybody else with an account there only sees **Health** and **History**, and can [chat with Claude](Claude-on-the-Pi) with their own rights.

Your name at the top right shows when and from where you logged in last, and when this login ends.

![The menu behind the user's name](images/user-menu.png)

A login lasts 8 hours. After 5 wrong passwords, you have to wait a minute, and longer each time.

## On every page
- **At the top:** the name of the Pi, how long it has run, and anything that is wrong, with what to do about it.
- **Keep the change:** changes that could cut you off undo themselves after 2 minutes. This button is then at the top of the page where you made the change, with the time that is left.
- **Next to your name:** the language.
- **At the bottom right:** [Claude](Claude-on-the-Pi#in-the-web-app), if it is installed.

You can add the app to your phone's home screen, from the browser's menu.

## The certificate warning
The connection is encrypted, but the Pi made the certificate itself, so your browser doesn't know it yet. You can go on past the warning, or run `webdevkit cert`, which shows how a Windows PC can learn to trust it. In short, in PowerShell:

```powershell
scp pi@raspberrypi:/var/lib/webdevkit/https.crt webdevkit.crt
Import-Certificate -FilePath webdevkit.crt -CertStoreLocation Cert:\CurrentUser\Root
```

Use the exact command that `webdevkit cert` shows, with your own names. Then restart the browser.

## Pages

| Page | What it is for |
|---|---|
| [Health, History](Health-and-history) | How the Pi is doing now, and how it did over the last 90 days |
| [A service](Services) | Its log, and a button to restart it. Choose its name under Health |
| [Logs](Logs) | Search everything that the Pi and its programs wrote down |
| [All my Pis](All-my-Pis) | Several Pis at a glance |
| [GPIO pins](GPIO-pins) | What each pin does, and I2C, SPI and more |
| [Network, Wi-Fi](Network-and-Wi-Fi) | Addresses and Wi-Fi networks |
| [Router](Router-and-access-point) | Share the internet connection, or add Wi-Fi to your network |
| [RADIUS users](RADIUS-users) | The people who can sign in to that Wi-Fi |
| [Security](Security) | Firewall, SSH keys and blocking |
| [Remote access](Remote-access) | Reach the Pi from anywhere |
| [Containers](Containers) | Docker apps |
| [Backups](Backups) | Encrypted copies every night, and getting files back |
| [Alerts](Alerts) | An email when something goes wrong |
| [Updates](Updates) | New versions and security fixes |
| [Settings](Settings) | The look, the services shown under Health, the fan |

## Ask Claude
If Claude Code is installed, the round button at the bottom right opens a chat with [Claude](Claude-on-the-Pi) over any page.

## Settings
The gear next to the title opens the [settings](Settings): the look, which services the Health page shows, the fan and Wi-Fi power saving.

![Themes and icons](images/themes.png)

The theme and icon count for everybody who opens this Pi's app. Give each Pi its own look, and you see at once which one you are on.

## Languages
The app follows the language of your browser: English, Spanish, French, German, Japanese or Chinese. Choose another one next to your name.
