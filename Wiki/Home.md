PiTools looks after Raspberry Pis that have no screen, keyboard or mouse. You work with it over SSH and in the browser, and it runs on the Pi itself.

![The Health page of the web app](images/health.png)

## Start here
1. [Install](Install) it with `apt`.
2. Turn on [the tmux screen](Tmux-screen), if you work over SSH.
3. Turn on [the web app](Web-app), .Net PI Utilities, with `webdevkit on`.
4. Set up [backups](Backups) and [email alerts](Alerts), so that a broken SD card or power supply doesn't surprise you.

## Three ways in

| | What it is | Turn it on with |
|---|---|---|
| [Tmux screen](Tmux-screen) | Activity, live log and a shell side by side at every SSH login | `login-screen on` |
| [Claude on the Pi](Claude-on-the-Pi) | Claude Code in that screen, which knows these tools | `claude-pi install` |
| [Web app](Web-app) | A page for almost everything here, also on a phone | `webdevkit on` |

They work side by side, and use the same settings.

## What do you want to do?

| | |
|---|---|
| See whether everything is all right | [Health and history](Health-and-history) |
| Find out why something failed | [Services](Services), [Logs](Logs), or [ask Claude](Claude-on-the-Pi) |
| Keep an eye on several Pis | [All my Pis](All-my-Pis) |
| Hear about problems by email | [Alerts](Alerts) |
| Give the Pi a fixed address, or change its Wi-Fi | [Network and Wi-Fi](Network-and-Wi-Fi) |
| Make a Wi-Fi network with the Pi | [Router and access point](Router-and-access-point), [RADIUS users](RADIUS-users) |
| Reach the Pi from anywhere | [Remote access](Remote-access) |
| Keep others out | [Security](Security) |
| Run apps such as Home Assistant | [Containers](Containers) |
| Connect sensors, lights or motors | [GPIO pins](GPIO-pins) |
| Save everything, and get files back | [Backups](Backups) |
| Keep it up to date | [Updates](Updates) |
| Change the look, the fan and more | [Settings](Settings) |
| Look up a command | [All commands](Commands) |

## A mistake can't lock you out
A headless Pi that you can't reach is hard to rescue. Changes to addresses, Wi-Fi, the access point, the firewall and SSH therefore **undo themselves after 2 minutes**, unless you confirm that you can still reach the Pi.

## Needs
A 64-bit Raspberry Pi OS, Debian (12 or later) or Ubuntu. The pages about hardware are made for the Raspberry Pi, and the fan settings for the Pi 5.
