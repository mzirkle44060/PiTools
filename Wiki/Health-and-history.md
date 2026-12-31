## Is everything all right?

```bash
health
```

It checks the temperature, power, memory, processor, disks, drives, restarts and your services, and says what to do about each problem. The **Health** page of the web app shows the same, and refreshes every 10 seconds.

| Command | What it shows |
|---|---|
| `health` | Everything at a glance. Ends with an error code if there is a problem, for use in scripts |
| `voltage` | The Pi's voltages, and recent warnings about low voltage |
| `usbstatus` | USB power, and whether the Pi had to slow down |
| `disk` | Free space, and the health of the drives |
| `disk big` | The largest folders. `disk big /var` looks inside one |
| `fan` | The Pi 5's fan, and when it speeds up |

> **Low voltage explains many odd problems,** such as crashes and drives that disappear. Use the power supply that was made for your Pi: 27 W (5 V, 5 A) for the Pi 5.

## What it checks

| What | Warning | Problem |
|---|---|---|
| Temperature | 70 °C | 80 °C. The Pi slows down |
| Power | Low voltage or a slowdown since the start | Right now |
| Input voltage (Pi 5) | 4.8 V or less | 4.65 V or less |
| Memory | 85% used | 95% used |
| Processor | 150% average load over 15 minutes | |
| Each disk | 85% full | 95% full |
| Drives | Lost data | The drive reports that it is failing |
| Fan | | It doesn't turn, although it should |
| Your [services](Services) | Restarted by itself | Failed or stopped |
| Other services | One failed | |
| Restarts | The last one came without a normal shutdown | |
| [Router](Router-and-access-point), [backups](Backups), [updates](Updates), [remote access](Remote-access), [alerts](Alerts) | They need your attention | They failed |

Anything that isn't all right is also at the top of every page of the web app, with what to do about it.

## Services
`services` shows the programs that matter to you, with how long they have run and the memory they use.

| Command | What it does |
|---|---|
| `services` | Show them |
| `services log <name>` | Show the end of a log. Part of the name is enough |
| `services restart <name>` | Restart one, after asking |
| `peek-logs '1 hour ago' 'error'` | Search the whole system log. The [Logs](Logs) page is easier |

Choose which ones are shown on the [Settings](Settings#services) page of the web app. More under [Services](Services).

## The fan of a Pi 5
The [Settings](Settings#fan) page does the same, with the values of each ready-made setting.

| Command | What it does |
|---|---|
| `fan quiet` | Starts later and turns slower. The Pi runs warmer |
| `fan cool` | Starts earlier and turns faster |
| `fan default` | The Pi's own settings |
| `fan set 45:30 55:50 65:75 72:100` | Your own four steps, as temperature and speed in percent |
| `fan test` | Full speed for 5 seconds |

## History
While the web app runs, it records temperature, processor, memory, voltage, disk, fan and network traffic once a minute, and keeps 90 days.

![Graphs on the History page](images/history.png)

The **History** page shows graphs of the last 3 hours, 1, 7, 30 or 90 days.

- The lines are averages. The bands around them reach from the lowest to the highest value.
- Move over a graph to read a value.
- The dashed lines are limits, such as the voltage that is too low.
- Gaps are times without a recording, such as when the Pi or the web app was off.
- **Download all values as a table** saves them for a spreadsheet.

Over SSH, `machine-history 7` shows the lowest, average and highest values of the last 7 days.
