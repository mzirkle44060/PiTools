An email when something goes wrong on the Pi, and another when it is over.

## Set it up
Open the **Alerts** page, enter who gets the emails and which account sends them, and send a test. Alerts turn on once that test was sent.

![The Alerts page](images/alerts.png)

| Provider | What you need |
|---|---|
| Gmail | An [app password](https://myaccount.google.com/apppasswords), which needs 2-Step Verification |
| iCloud | An app-specific password from [your Apple account](https://account.apple.com) |
| Yahoo | An app password from [your account's security page](https://login.yahoo.com/account/security) |
| Another one | Its mail server and port (usually 587), your user name and password |

Several people can get the emails: separate their addresses with commas.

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

Each email ends with the address of the web app at home. If the Pi has [remote access](Remote-access), the address that works from anywhere is there too. Turn on Tailscale on your phone to open it.

## Stop hearing about something
Under **Wrong now** on the page, choose **Mute** next to what you know already. You don't get emails about it any more, until you choose **Unmute**. It still shows up in the app.

## Over SSH

| Command | What it does |
|---|---|
| `alerts` | Show whether emails are sent, and what they told you |
| `sudo alerts check` | Check now, and send an email if there is news |

## No email comes
1. Look in the spam folder.
2. Send a test again. The page shows what the mail server says.
3. For Gmail, iCloud and Yahoo, use an app password and not your normal one.
4. `services log pi-alerts` shows what the last check did.
