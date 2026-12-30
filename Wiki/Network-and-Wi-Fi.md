Changes here could cut off the connection you are using. They therefore undo themselves after **2 minutes**, unless you choose **Keep the change** on the page, or run the command to keep them.

## Addresses

| Command | What it does |
|---|---|
| `network` | Show each port with its address |
| `network fixed eth0 192.168.1.20/24 192.168.1.1 1.1.1.1` | Always use this address, router and DNS server |
| `network auto eth0` | Let the network give out the address |
| `network dns eth0 1.1.1.1 9.9.9.9` | Choose the DNS servers |
| `network keep` | Keep the change |

After you change the address, connect again at the new one and run `network keep` there. If you can't connect, wait: the old address comes back.

On Wi-Fi, a fixed address only counts for the network that the Pi is connected to now.

## Wi-Fi

| Command | What it does |
|---|---|
| `wifi -s` | Look for networks |
| `wifi -q` | Show the ones this Pi knows |
| `wifi -n "My network" "its password"` | Connect to a new one |
| `wifi -c "My network"` | Connect to one it knows |
| `wifi --keep` | Stay on the network you just switched to |
| `wifi -f "My network"` | Forget one |
| `wifi --signal` | Show how strong the signal is |
| `wifi --powersave off` | Turn power saving off |

**Is the Pi slow to answer over Wi-Fi, or does it drop out?** Turn power saving off. That is best for every Pi that is always plugged in.
