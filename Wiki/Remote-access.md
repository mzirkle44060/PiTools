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

## What else your devices can use
- **The rest of your network at home,** such as your router, printer or NAS, which can't have Tailscale themselves.
- **The internet connection at home,** for safer browsing on public Wi-Fi. Choose the Pi as the exit node in the app on your device.

You have to allow both once on Tailscale's own page. The Pi's page shows how.

## Careful
If you are away from home, don't turn it off: you couldn't get back in to turn it on again.

For everything else, there is Tailscale's own command, `tailscale`.
