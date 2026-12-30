## Install
Run this once on each Pi:

```bash
curl -fsSL https://github.com/mzirkle44060/PiTools/releases/latest/download/pitools.asc | sudo tee /etc/apt/keyrings/pitools.asc >/dev/null
echo "deb [signed-by=/etc/apt/keyrings/pitools.asc] https://github.com/mzirkle44060/PiTools/releases/latest/download /" | sudo tee /etc/apt/sources.list.d/pitools.list
sudo apt update && sudo apt install pitools
```

The first line adds the key that releases are signed with, the second adds this project as a package source. You don't need .NET, because it is included.

Installing turns nothing on. Choose what you want:

```bash
login-screen on          # the tmux screen, at every SSH login
webdevkit on             # the web app, now and after every restart
claude-pi install        # Claude Code. Needs a Claude account or an API key
login-screen claude on   # a pane for Claude in the tmux screen
```

`help` lists all [commands](Commands).

## Update
New versions come with the Pi's other updates: on the [Updates](Updates) page, or with

```bash
sudo apt update && sudo apt install pitools
```

Your settings stay. The web app restarts for a moment if it is on.

## Were you using `dotnet-linux-utils`?
That is the old name of this package. When it is removed, it turns off the router, the web app and the firewall. Prevent that before you install `pitools`:

```bash
printf '#!/bin/sh\n' | sudo tee /var/lib/dpkg/info/dotnet-linux-utils.prerm >/dev/null
```

Your settings carry over. `sudo dpkg --purge dotnet-linux-utils` clears the old name from the list of packages afterwards.

## Remove
```bash
login-screen off
sudo apt remove pitools
```

This also turns off the web app, the router and the firewall, and stops the backups and alerts. Settings and existing backups stay.
