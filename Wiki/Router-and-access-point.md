A Pi can give other devices a network, in two ways:

| | Router | Access point |
|---|---|---|
| What it does | Makes its own network, and shares the internet connection | Adds Wi-Fi to the network you already have |
| Who gives out addresses | The Pi | Your own router |
| Can devices reach the rest of your network? | They are in a network of their own | Yes, they are part of it |
| Needs | Two network ports, such as Ethernet and Wi-Fi | An Ethernet and a Wi-Fi port |

## Set it up
The **Router** page of the web app takes you through it step by step. Saving doesn't turn anything on yet.

| Step | What you choose |
|---|---|
| 1 | Router or access point |
| 2 | Where the internet comes from, and where to share it |
| 3 | The name of the Wi-Fi, and its band: 5 GHz is faster, 2.4 GHz reaches further |
| 4 | The Pi's address in its own network. The suggestion is fine |
| 5 | Check it, and save |

Then choose **Turn on...** The page now shows who is connected, and lets you reserve addresses:

![The Router page while it is on](images/router.png)

Over SSH:

```bash
router setup --mode router --from eth0 --to wlan0 --name "Pi network" --band 5 --hidden no
router on
```

`router setup` asks for everything that you leave out. `router` shows whether it is on and who is connected, and `router off` stops it.

An access point interrupts the Pi's own connection for up to a minute. Choose **Keep the change** within 2 minutes afterwards, or run `network keep`. Otherwise it turns itself off again.

> A hidden name doesn't make the network safer. People only have to type it to join.

## People sign in with their own name
The Pi's Wi-Fi has no shared password. Everybody signs in with a name and password of their own, which FreeRADIUS checks. Install it first:

```bash
sudo apt install freeradius
```

1. Add each person on the [RADIUS users](RADIUS-users) page, or with `radius-users -a anna "a password" "Anna's phone"`.
2. Install the Pi's certificate on their device, as a trusted Wi-Fi certificate. It is on the **Router** page. `router cert` explains the steps.
3. Connect with the name and password. If the device asks for a domain, enter the name of the Pi.

The certificate makes sure that a device never gives its password to somebody else's network with the same name.

FreeRADIUS stores the passwords readable, so use ones that aren't used anywhere else. If somebody loses a device, delete that user, and nobody else has to change anything.

## Addresses and names on the Pi's network
In router mode, on the page under **Reserved addresses** and **DHCP and DNS**, or over SSH:

| Command | What it does |
|---|---|
| `router dhcp` | Show the addresses and DNS settings that devices get |
| `router reserve <device> 192.168.50.20 printer` | Always give a device the same address |
| `router unreserve <device>` | Stop doing so |
| `router domain lan` | Name devices, such as `printer.lan`. `none` stops that |
| `router dns 1.1.1.1 9.9.9.9` | Choose the DNS servers |
| `router dhcp range <first> <last>` | Choose which addresses to give out |
| `router dhcp lease <minutes>` | Choose how long a device keeps its address |
| `router dhcp reset` | Go back to the defaults |

Saving these interrupts everybody for a few seconds.

[All options of `router setup`](Commands#router)

## It doesn't work
- `router` says what is wrong. `services log router-wifi` shows more about the Wi-Fi.
- **The Wi-Fi doesn't show up:** try the 2.4 GHz band. Not every device sees every 5 GHz channel.
- **Devices connect, but have no internet:** does the Pi itself have it? Look at `network`, and at the port that the internet comes from.
- **Somebody can't sign in:** see [RADIUS users](RADIUS-users#somebody-cant-sign-in).
