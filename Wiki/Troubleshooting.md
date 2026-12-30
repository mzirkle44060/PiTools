## Start with `health`
It names the problem in most cases, and says what to do next.

## The Pi restarted by itself
On the [Logs](Logs) page, turn on **Keep the log after a restart**. The next time it happens, choose **Before the last restart** there, and look at the last messages.

## I can't reach the Pi after a change
Wait 2 minutes. Changes to the network, Wi-Fi, firewall and SSH undo themselves if you don't confirm them.

## The web app doesn't open
```bash
webdevkit
services log webdevkit
```
The first shows whether it runs, and its address. Use `https://` and port `5443`. If the firewall is on, port 5443 has to be let through on the [Security](Security) page. `sudo security firewall off` turns the firewall off.

## The browser says that the connection isn't private
The Pi made its certificate itself. `webdevkit cert` shows how to trust it. See [the web app](Web-app#the-certificate-warning).

## I only see Health and History
The other pages are for users that may use `sudo` on the Pi. Log in as one of them.

## Undervoltage, crashes or drives that disappear
Check with `voltage`. Use the power supply that was made for your Pi and its own cable, and connect drives that need much power to a USB hub with its own supply.

## Wi-Fi is slow or drops out
`wifi --signal` shows how strong it is. `wifi --powersave off` often helps.

## `apt update` complains about the signature
Get the key again with the first line under [Install](Install).

## Something else
[Open an issue](https://github.com/mzirkle44060/PiTools/issues), with the output of `health -v` and what you did. Remove addresses, names and passwords first.
