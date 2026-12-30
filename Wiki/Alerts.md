An email when something goes wrong on the Pi, and another when it is over.

## Set it up
Open the **Alerts** page, enter who gets the emails and which account sends them, and send a test.

| Provider | What you need |
|---|---|
| Gmail | An [app password](https://myaccount.google.com/apppasswords), which needs 2-Step Verification |
| iCloud | An app-specific password from [your Apple account](https://account.apple.com) |
| Yahoo | An app password from [your account's security page](https://login.yahoo.com/account/security) |
| Another one | Its mail server, your user name and password |

Outlook.com and Hotmail can receive the emails, but not send them, because Microsoft doesn't accept passwords from programs any more.

## What it tells you about
- Services that stop
- High temperature and low voltage
- Full disks and worn drives
- Failed or missing backups
- Restarts without a normal shutdown, such as after a power cut
- Other Pis that stop answering, if you added them to [All my Pis](All-my-Pis)

The Pi checks every 5 minutes, and repeats a problem that stays once a day. You choose whether you also want warnings, such as a disk that is getting full.

If the whole Pi is off or has no internet, it can't send anything. You hear about it once it is back, or from another Pi.

`alerts` shows the state over SSH, and `sudo alerts check` checks right now.
