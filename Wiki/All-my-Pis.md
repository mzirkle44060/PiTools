See all your Pis on one page, each with its state, warnings, temperature, memory, processor and disk.

![The All my Pis page](images/all-my-pis.png)

**Open** goes to the web app of that Pi, where you log in as usual.

## Add a Pi
Both need the web app, turned on with `webdevkit on`.

1. On the **other** Pi, open **All my Pis**, and show its code under **Let others see this Pi**.
2. On **this** Pi, open **All my Pis**, and enter the other one's address and code under **Add a Pi**.

Whoever has the code can see how that Pi is doing, but can't change anything on it. **Make a new code** locks out everybody with the old one, and **Stop sharing** locks out everybody.

The other Pi needs PiTools too, in version 1.17.0 or later.

## Hear about a Pi that is gone
A Pi without power can't send an email about it. Turn on [alerts](Alerts) on one Pi and add the others there: it then tells you when one of them stops answering.

Over SSH, `sudo pis` shows the same list.

## A Pi doesn't answer
- Does it have power and network? Open its web app directly, at `https://<its address>:5443`.
- Did its address change? Give it a [fixed one](Network-and-Wi-Fi#addresses), or add it by its name, such as `garage-pi.local`.
- Is its [firewall](Security#firewall) on? It has to let port 5443 through for your local network.
- Was its code changed? Remove it here, and add it with the new one.
