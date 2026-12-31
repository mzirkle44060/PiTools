Every command, with everything it can do. On the Pi, `help` lists them, and `-h` after a command shows how to use it.

[All at a glance](#all-at-a-glance) · [Watch](#watch) · [Hardware](#hardware) · [Network](#network) · [Look after it](#look-after-it) · [Work with it](#work-with-it)

## All at a glance

| Command | What it does | In the web app |
|---|---|---|
| [`health`](#health) | Check the whole Pi | [Health](Health-and-history) |
| [`services`](#services) | Show services, read their logs or restart them | [Services](Services) |
| [`disk`](#disk) | Free space, drive health and the largest folders | [Health](Health-and-history) |
| [`machine-history`](#machine-history) | Lowest and highest values of the last days | [History](Health-and-history#history) |
| [`peek-logs`](#peek-logs) | Search the system log | [Logs](Logs) |
| [`pis`](#pis) | How your other Pis are doing | [All my Pis](All-my-Pis) |
| [`voltage`](#voltage) | Voltages, and recent warnings about them | [Health](Health-and-history) |
| [`usbstatus`](#usbstatus) | USB power, and slowdowns | [Health](Health-and-history) |
| [`fan`](#fan) | The Pi 5's fan | [Settings](Settings#fan) |
| [`pins`](#pins) | GPIO pins and buses | [GPIO pins](GPIO-pins) |
| [`network`](#network-1) | Addresses | [Network](Network-and-Wi-Fi) |
| [`wifi`](#wifi) | Wi-Fi networks | [Wi-Fi](Network-and-Wi-Fi#wi-fi) |
| [`router`](#router) | Be a router or an access point | [Router](Router-and-access-point) |
| [`radius-users`](#radius-users) | People who can sign in to the Pi's Wi-Fi | [RADIUS users](RADIUS-users) |
| [`security`](#security) | Failed logins, open ports, firewall and SSH | [Security](Security) |
| [`remote`](#remote) | Reach the Pi from anywhere | [Remote access](Remote-access) |
| [`containers`](#containers) | Docker apps | [Containers](Containers) |
| [`backup`](#backup) | Backups, and getting files back | [Backups](Backups) |
| [`alerts`](#alerts) | Email when something is wrong | [Alerts](Alerts) |
| [`updates`](#updates) | Find and install updates | [Updates](Updates) |
| [`webdevkit`](#webdevkit) | Turn the web app on and off | [Web app](Web-app) |
| [`login-screen`](#login-screen) | The tmux screen at login | |
| [`tmux-keys`](#tmux-keys) | The keys of tmux | |
| [`claude-pi`](#claude-pi) | Claude on the Pi | [The chat button](Claude-on-the-Pi#in-the-web-app) |
| [`cls`](#cls-and-help) | Clear the screen | |
| [`help`](#cls-and-help) | List the commands | |

**`sudo`:** where it is written in front below, the command needs it. The others ask for your password themselves if they have to.

**Version:** `-v` after a command shows it, such as `health -v`. That doesn't work with `voltage`, `usbstatus`, `login-screen`, `cls` and `help`.

---

# Watch

## health

| Command | What it does |
|---|---|
| `health` | Check temperature, power, memory, disks, restarts, services and more, and say what to do about each problem |

It ends with the code 1 if there is a problem, for use in scripts:

```bash
health || echo "Something is wrong on $(hostname)"
```

What counts as a warning or a problem is under [Health](Health-and-history#what-it-checks).

## services

| Command | What it does |
|---|---|
| `services` | Show your services, how long they have run, and the memory and processor they use |
| `services log <name>` | Show the last 50 lines of a log |
| `services restart <name>` | Restart a service, after asking |
| `services restart <name> -y` | Restart it without asking |

A part of the name is enough: `services log rabbit` finds `rabbitmq-server`. `RESTARTS` in the list shows whether a service had to be started again by itself. More under [Services](Services).

## disk

| Command | What it does |
|---|---|
| `disk` | Show the free space, and the health of the drives |
| `disk big` | Show the largest folders on the system disk |
| `disk big /var` | Show the largest folders inside one |

## machine-history

| Command | What it does |
|---|---|
| `machine-history` | Show the lowest, average and highest values of the last day |
| `machine-history 30` | The same for up to 90 days |

The web app records these values, so there are only some for the time it was running.

## peek-logs

| Command | What it does |
|---|---|
| `peek-logs '1 hour ago' 'error'` | Search the system log since a time, for a word |

Both parts need the quotes. The time can also be `'10 minutes ago'`, `'yesterday'` or `'today'`. The [Logs](Logs) page can do much more.

## pis

| Command | What it does |
|---|---|
| `sudo pis` | Show how your other Pis are doing |

Add them on the [All my Pis](All-my-Pis) page.

# Hardware

## voltage

| Command | What it does |
|---|---|
| `voltage` | Show the Pi's voltages, and what the log says about voltage in the last hour |

On a Pi 5, `EXT5V_V` is the one that the power supply delivers. It should stay above 4.8 V. The Pi reports low voltage at 4.63 V.

## usbstatus

| Command | What it does |
|---|---|
| `usbstatus` | Show USB power, and whether the Pi had to slow down |

- `usb_max_current_enable=1` means that the USB ports of a Pi 5 can give their full current. With `0`, they give less, because the power supply is too weak for more.
- `throttled=0x0` means that everything was fine since the start. `health` puts any other value into words.

## fan
For the fan of a Raspberry Pi 5.

| Command | What it does |
|---|---|
| `fan` | Show the temperature, the speed, and when it speeds up |
| `fan quiet` | Start later and turn slower. The Pi runs warmer |
| `fan default` | The Pi's own settings |
| `fan cool` | Start earlier and turn faster |
| `fan set 45:30 55:50 65:75 72:100` | Your own four steps, as temperature and speed in percent |
| `fan test` | Full speed for 5 seconds |

Temperatures apply at once, speeds after a restart. The values of the ready-made settings are under [Settings](Settings#fan).

## pins

| Command | What it does |
|---|---|
| `pins` | Show all 40 pins as they are on the board. A `*` marks those that are set again after a restart |
| `sudo pins set 17 high` | Output 3.3 V |
| `sudo pins set 17 low` | Output 0 V |
| `sudo pins set 17 in` | An input |
| `sudo pins set 17 in-up` | An input that is high while nothing is connected |
| `sudo pins set 17 in-down` | An input that is low while nothing is connected |
| `sudo pins set 17 off` | Not used |
| `sudo pins set 17 high keep` | Set it, and again after every restart. Works with every use above except `off` |
| `sudo pins i2c on` | Turn a bus on. `off` turns it off. The others are `spi`, `serial`, `1wire` and `pwm` |
| `sudo pins scan` | Look for I2C devices |

17 is the GPIO number, and not the position on the board. Read [Careful](GPIO-pins) before you set an output.

# Network

## network

| Command | What it does |
|---|---|
| `network` | Show each port with its address |
| `network auto eth0` | Let the network give out the address |
| `network fixed eth0 192.168.1.20/24 192.168.1.1 1.1.1.1` | Always use this address, gateway and DNS server. Several DNS servers are possible |
| `network dns eth0 1.1.1.1 9.9.9.9` | Choose the DNS servers |
| `network dns eth0 auto` | Use the network's own |
| `network keep` | Keep the change. Otherwise it undoes itself after 2 minutes |

`network keep` also keeps an access point that was just turned on. More under [Network and Wi-Fi](Network-and-Wi-Fi).

## wifi

| Command | What it does |
|---|---|
| `wifi -s` | Look for networks |
| `wifi -q` | Show the ones this Pi knows |
| `wifi -n "My network" "its password"` | Connect to a new one |
| `wifi -c "My network"` | Connect to one it knows |
| `wifi --keep` | Stay on the network you just switched to |
| `wifi -d "My network"` | Disconnect |
| `wifi -f "My network"` | Forget one |
| `wifi --signal` | Show how strong the signal is |
| `wifi --powersave` | Show whether power saving is on |
| `wifi --powersave off` | Turn it off. `on` turns it on |

> `wifi -d` cuts your connection if you are connected over Wi-Fi.

## router

| Command | What it does |
|---|---|
| `router` | Show whether it is on, and who is connected |
| `router setup` | Set it up. Asks for everything that you don't give it below |
| `router on` | Start, now and after every restart |
| `router off` | Stop |
| `router cert` | Show how to set up people's devices for the Wi-Fi |

What `router setup` takes:

| Option | Meaning |
|---|---|
| `--mode router` or `ap` | A network of its own, or Wi-Fi for the network you have |
| `--from eth0` | Where the internet comes from |
| `--to wlan0` | Where to share it |
| `--name "Pi network"` | The name of the Wi-Fi network |
| `--band 5` or `2.4` | 5 GHz is faster, 2.4 GHz reaches further |
| `--hidden no` or `yes` | Whether to hide the name |
| `--address 192.168.50.1/24` | The Pi's address in its own network |

Addresses and names in the Pi's own network:

| Command | What it does |
|---|---|
| `router dhcp` | Show the addresses and DNS settings that devices get |
| `router reserve <device> 192.168.50.20 printer` | Always give a device this address, and a name if you like |
| `router unreserve <device>` | Stop doing so |
| `router dns 1.1.1.1 9.9.9.9` | Choose the DNS servers. `auto` uses the Pi's own |
| `router domain lan` | Name devices, such as `printer.lan`. `none` stops that |
| `router dhcp range <first> <last>` | Choose which addresses to give out. `auto` lets the Pi choose |
| `router dhcp lease <minutes>` | Choose how long a device keeps its address |
| `router dhcp reset` | Go back to the defaults |

More under [Router and access point](Router-and-access-point).

## radius-users

| Command | What it does |
|---|---|
| `radius-users -l` | List everybody with their description, without passwords |
| `radius-users -f anna` | Find one user |
| `radius-users -a anna "a password" "Anna's phone"` | Add a user. The description is optional |
| `radius-users -p anna "a new password"` | Change a password |
| `radius-users -c anna "Anna's tablet"` | Change a description. Without a new one, it is removed |
| `radius-users -d anna` | Delete a user |
| `radius-users -g` | Show what users are told when they sign in |
| `radius-users -g "Welcome"` | Change that for everybody |
| `radius-users -b` | Back up the file with the users |
| `radius-users -r` | Restart FreeRADIUS |
| `radius-users -q` | Show the whole file, **with passwords** |

More under [RADIUS users](RADIUS-users).

## security

| Command | What it does |
|---|---|
| `sudo security` | Show failed logins, open ports, the firewall and SSH |
| `sudo security firewall off` | Turn the firewall off, if it keeps out something you need |
| `sudo security passwords on` | Allow passwords over SSH again |
| `sudo security unblock <address>` | Let an address in again that was blocked for guessing |

These only undo things, for when you can't get in any other way. Everything else is on the [Security](Security) page, where a mistake undoes itself.

## remote

| Command | What it does |
|---|---|
| `remote` | Show the state, and the address to use from anywhere |
| `sudo remote setup` | Set it up. Shows a link and a QR code to log in with |
| `sudo remote setup home` | Also share everything else in your network at home |
| `sudo remote setup internet` | Also share the internet connection at home |
| `sudo remote setup home internet` | Both |

More under [Remote access](Remote-access). For everything else, there is Tailscale's own command, `tailscale`.

# Look after it

## containers

| Command | What it does |
|---|---|
| `sudo containers` | Show all containers |
| `sudo containers update <app>` | Download the newest version and start it, in the background |

Add and change apps on the [Containers](Containers) page. For everything else, there is Docker's own command, `docker`.

## backup

| Command | What it does |
|---|---|
| `backup` | Show how the last ones went, with the number of each place |
| `sudo backup run` | Make one now, in the background |
| `sudo backup days` | List the backups |
| `sudo backup days 2` | List those at place 2 |
| `sudo backup restore 1 a1b2c3d4 /home/pi/notes.txt` | Get a file or folder back, from place 1 and the backup `a1b2c3d4` |
| `sudo backup restore 1 a1b2c3d4` | Get everything back |
| `sudo backup password` | Show the recovery password |

What you get back goes to a new folder in `/var/restored`. More under [Backups](Backups).

## alerts

| Command | What it does |
|---|---|
| `alerts` | Show whether emails are sent, and what they told you |
| `sudo alerts check` | Check now instead of within 5 minutes, and send an email if there is news |

Set them up on the [Alerts](Alerts) page.

## updates

| Command | What it does |
|---|---|
| `updates` | Show what is waiting, and whether a restart is needed |
| `sudo updates check` | Look for new ones |
| `sudo updates install` | Install all of them |
| `sudo updates install security` | Install only the security fixes |
| `sudo updates hold <package>` | Keep a package as it is |
| `sudo updates release <package>` | Update it with the others again |
| `sudo updates daily on` | Look every day. `off` stops that. Nothing is installed by itself |

An installation goes on if you lose the connection. More under [Updates](Updates).

# Work with it

## webdevkit

| Command | What it does |
|---|---|
| `webdevkit` | Show whether the web app runs, and where to open it |
| `webdevkit on` | Start it, now and after every restart |
| `webdevkit off` | Stop it |
| `webdevkit ports standard` | Also use the [usual ports of websites](Settings#address-of-this-web-app), 80 and 443, so that the address needs no number |
| `webdevkit ports default` | Only use its own port, 5443 |
| `webdevkit cert` | Show how to stop the browser's certificate warning |

Its log: `services log webdevkit`. More under [Web app](Web-app).

## login-screen

| Command | What it does |
|---|---|
| `login-screen` | Open the tmux screen now |
| `login-screen on` | Open it at every SSH login |
| `login-screen off` | Stop doing so |
| `login-screen claude on` | Give Claude a pane under htop |
| `login-screen claude off` | Don't open that pane any more |

This counts for your own user only. More under [Tmux screen](Tmux-screen).

## tmux-keys

| Command | What it does |
|---|---|
| `tmux-keys` | Show the most useful keys |
| `tmux-keys all` | Show every key, grouped by task |
| `tmux-keys copy` | Show the keys that match a word |

## claude-pi

| Command | What it does |
|---|---|
| `claude-pi` | Start Claude |
| `claude-pi -c` | Carry on with the last conversation |
| `claude-pi install` | Install Claude Code |
| `claude-pi status` | Show the version, and how it signs in |
| `claude-pi key` | Sign in with an API key instead of your account |
| `claude-pi key remove` | Go back to your account |
| `claude-pi uninstall` | Remove Claude Code and the stored key. Conversations stay |

Start it as yourself, without `sudo`. More under [Claude on the Pi](Claude-on-the-Pi).

## cls and help

| Command | What it does |
|---|---|
| `cls` | Clear the screen |
| `help` | List the commands |
| `help cd` | Show bash's own help for one of its commands |
