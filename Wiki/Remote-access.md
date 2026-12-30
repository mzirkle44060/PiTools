Reach the Pi from anywhere with [Tailscale](https://tailscale.com), which joins your own devices in a private, encrypted network. You don't have to open anything on your router, and nobody else can reach the Pi.

## Set it up
1. Make an account at Tailscale, and install its app on your phone or PC.
2. Open the **Remote access** page of the Pi's web app, and install Tailscale there.
3. Open the link that the page shows, and log in with the same account.

The page then shows the Pi's name and address in that network. Use them for the web app and for SSH.

## What else your devices can use
- **The rest of your network at home,** such as your router, printer or NAS, which can't have Tailscale themselves.
- **The internet connection at home,** for safer browsing on public Wi-Fi. Choose the Pi as the exit node in the app on your device.

You have to allow both once on Tailscale's own page, and the Pi's page links to it.

## Careful
If you are away from home, don't turn it off: you couldn't get back in to turn it on again.

`remote` shows the state over SSH. For everything else, there is Tailscale's own command, `tailscale`.
