Changes here could cut off the connection you are using. They therefore undo themselves after **2 minutes**, unless you choose **Keep the change** on the page, or run the command to keep them.

## Addresses
![The Network page](images/network.png)

The **Network** page shows each port. Choose **Change** to switch between an address from the network and a fixed one, or to choose the DNS servers. It tells you which address to open afterwards.

| Command | What it does |
|---|---|
| `network` | Show each port with its address |
| `network fixed eth0 192.168.1.20/24 192.168.1.1 1.1.1.1` | Always use this address, router and DNS server |
| `network auto eth0` | Let the network give out the address |
| `network dns eth0 1.1.1.1 9.9.9.9` | Choose the DNS servers. `auto` goes back to the network's own |
| `network keep` | Keep the change |

After you change the address, connect again at the new one and run `network keep` there. If you can't connect, wait: the old address comes back.

On Wi-Fi, a fixed address only counts for the network that the Pi is connected to now.

**A fixed address** has to be free, and in the same range as your router. Better still, let your router always give the Pi the same address, if it can.

A port that the [router](Router-and-access-point) uses can't be changed here. Turn the router off first.

## Wi-Fi
![The Wi-Fi page](images/wifi.png)

| Button | What it does |
|---|---|
| **Join...** | Connects to a new network, with its password |
| **Switch...** | Changes to one that the Pi knows |
| **New password...** | Enters a new password for one that it knows |
| **Forget...** | Deletes it with its password |
| **Look again** | Searches again |

If you switch while you are connected over Wi-Fi, the page stops responding. Connect your own device to the new network, open the page again, and choose **Keep the change** within 2 minutes. Otherwise the old network comes back.

Networks where people sign in with a user name (802.1X) can't be joined from here.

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
| `wifi --powersave off` | Turn power saving off. Without `off`, it shows whether it is on |

**Is the Pi slow to answer over Wi-Fi, or does it drop out?** Turn power saving off. That is best for every Pi that is always plugged in.
