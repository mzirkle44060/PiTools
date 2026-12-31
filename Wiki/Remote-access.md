Reach the Pi from anywhere with [Tailscale](https://tailscale.com), which joins your own devices in a private, encrypted network. You don't have to open anything on your router, and nobody else can reach the Pi.

## Set it up
Open the **Remote access** page of the Pi's web app. A wizard leads you through everything:

![Choosing what to use from anywhere](images/remote-access.png)

1. **Before you start:** make an account at Tailscale, and install its app on your phone.
2. **Choose what to use:** only this Pi, your whole network at home, or also the internet connection there.
3. **Choose how the Pi joins:** you log in, or it uses a key.
4. **Wait** about a minute, while the Pi installs Tailscale.
5. **Log in** with the link, or scan the QR code with your phone.
6. **Allow it at Tailscale.** Some things only you can allow there. The page says exactly what to choose, and ticks off what is done.
7. **Try it** from outside.

You can close the page in between. It goes on where you left off.

### Several Pis
Choose **With a key** in step 3, and make a reusable one on [Tailscale's Keys page](https://login.tailscale.com/admin/settings/keys). Each Pi then joins by itself. If the key has a tag, the Pi never has to log in again.

A reusable key lets any machine into your network, so keep it in your password manager.

### Over SSH

| Command | What it does |
|---|---|
| `remote` | Show the state, and the address to use |
| `sudo remote setup` | Set it up. Shows the link and a QR code |
| `sudo remote setup home internet` | The same, and share your network and internet connection at home |

## Allow it at Tailscale
Only you can do these, on [Tailscale's list of your machines](https://login.tailscale.com/admin/machines). The page of the Pi ticks them off.

| What | How | Why |
|---|---|---|
| Stay logged in | In the **⋯** menu of the Pi, choose *Disable key expiry* | Otherwise the Pi has to log in again after some months, and can't be reached until then |
| Allow the network at home | Choose the Pi's name, then *Edit* under *Subnets*, tick the network and save | Only if you share it |
| Allow the internet connection | In the **⋯** menu, choose *Edit exit node*, and tick *Allow exit node routing* | Only if you share it |

## Use it
- **The web app:** `https://<the Pi's name at Tailscale>:5443`. The page and `remote` show the whole address, and the emails of your [alerts](Alerts) contain it.
- **SSH:** `ssh` with the same name.
- **Everything else at home** keeps its address. Only a device with Linux needs `sudo tailscale set --accept-routes` once.
- **Go online through the Pi:** choose it under *Exit Node* in the app, and *None* to stop.

## What else your devices can use
- **The rest of your network at home,** such as your router, printer or NAS, which can't have Tailscale themselves.
- **The internet connection at home,** for safer browsing on public Wi-Fi. Choose the Pi as the exit node in the app on your device.

You have to allow both once on Tailscale's own page. The Pi's page shows how.

## On the page afterwards
It shows the addresses, the switches for what is shared, and your other devices with whether they are online. **Turn off...** disconnects the Pi, and **Remove from Tailscale...** also takes it out of your network.

## Careful
If you are away from home, don't turn it off: you couldn't get back in to turn it on again.

## It doesn't work from outside
- Is the Tailscale app on, and logged in with the same account?
- `remote` on the Pi says whether it is connected.
- "Has to log in again": open the page at home, and use the link. Then turn off the key expiry as above.
- Does this Pi use Pi-hole or another DNS server of its own, and do names stop working? `sudo tailscale set --accept-dns=false` keeps Tailscale away from its DNS settings.

For everything else, there is Tailscale's own command, `tailscale`.
