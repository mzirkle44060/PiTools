Services are the programs that run in the background, such as a database or a web server. PiTools shows the ones that matter to you, reads their logs, and restarts them.

## Which ones are shown
Choose them on the [Settings](Settings#services) page. They then show up on the **Health** page, in `services`, in `health` and in your [alerts](Alerts). Ones that aren't installed are left out.

If another service on the Pi fails, `health` still warns you, under **Other services**.

## In the web app
The **Health** page lists them with their state, how long they have run, and their memory and processor use. The processor is the share of the whole Pi.

Users that may use `sudo` can choose a name to open its own page:

![The page of a service](images/service.png)

| Button | What it does |
|---|---|
| **Restart...** | Restarts it, after asking. Anything that uses it is interrupted |
| **Refresh the log** | Reads the last 200 lines again |
| **Search the log** | Opens [Logs](Logs) with everything about this service |

If a service crashed and was started again by itself, the list says how often. That deserves a look at its log, even if it runs now.

## Over SSH

| Command | What it does |
|---|---|
| `services` | Show them |
| `services log <name>` | Show the last 50 lines of a log |
| `services restart <name>` | Restart one, after asking. `-y` doesn't ask |

A part of the name is enough.

## A service failed
1. Read the end of its log. The reason is usually in the last lines.
2. Restart it. If it then runs, watch whether it happens again.
3. If it doesn't start, look at `disk` and `health`: a full disk stops many programs.
4. Still stuck? [Ask Claude](Claude-on-the-Pi), which can read the log and the settings itself.

## Settings in a file
The list is also in `/opt/dotnet-linux-utils/configuration.json`, under `Services`. The Settings page changes the same file.
