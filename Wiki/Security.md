Everything here is on the **Security** page of the web app. Changes to the firewall and SSH undo themselves after 2 minutes, unless you keep them.

## Firewall
![The firewall settings](images/firewall.png)

The page lists the programs that wait for connections. Choose for each one who can reach it: nobody, only your local network, or anywhere. Then turn the firewall on, check that you can still reach the Pi, and keep the change.

- What the Pi does itself, such as downloading updates, keeps working.
- "Local network" includes private networks such as [Tailscale](Remote-access).
- The ports of [Docker containers](Containers) aren't covered, because Docker opens them past the firewall.

**Another port** adds one that isn't in the list, such as for a program that you install later. If another firewall is already in use, such as `ufw`, this one can't be turned on.

## Log in with a key instead of a password
With a key, nobody can guess their way in.

![Keys and other ways to log in](images/ssh.png)

1. Paste the public key of each device under **SSH**. The page shows where to find it on Windows, a Mac, Linux, a phone and in PuTTY.
2. Log in with the key once, to see that it works.
3. Turn off passwords for SSH. They still work in the web app and for `sudo`.

On Windows, this makes a key if you have none, and copies its public part:

```powershell
ssh-keygen -t ed25519
type $env:USERPROFILE\.ssh\id_ed25519.pub | clip
```

**Remove...** next to a key locks out that device, such as a phone that you lost. **root can log in with a key** is rarely needed: log in as yourself, and use `sudo`.

## Who logged in
![Failed and successful logins](images/logins.png)

The page shows the failed logins over SSH in the last 7 days, with where they came from and the names they tried, and who got in. A few failed ones from your own network are usually typos. Many from unknown addresses mean that your SSH can be reached from the internet.

## Block addresses that guess passwords
After 5 wrong tries in 10 minutes, an address is blocked for an hour, then a day, then a week. Your own network is never blocked, so typos can't lock you out. You only need this if SSH can be reached from the internet, and [remote access](Remote-access) avoids that.

**Unblock** next to an address lets it in again.

The web app protects itself: after 5 wrong passwords from the same address, it makes that address wait, twice as long each time, up to an hour.

## Over SSH

| Command | What it does |
|---|---|
| `sudo security` | Show failed logins, open ports, the firewall and SSH |
| `sudo security firewall off` | Turn the firewall off, if it keeps out something you need |
| `sudo security passwords on` | Allow passwords over SSH again |
| `sudo security unblock <address>` | Let an address in again |
