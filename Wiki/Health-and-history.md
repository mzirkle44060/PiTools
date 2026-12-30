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

## Services
`services` shows the programs that matter to you, with how long they have run and the memory they use.

| Command | What it does |
|---|---|
| `services` | Show them |
| `services log <name>` | Show the end of a log. Part of the name is enough |
| `services restart <name>` | Restart one, after asking |
| `peek-logs '1 hour ago' 'error'` | Search the whole system log. The [Logs](Logs) page is easier |

Choose which ones are shown on the **Settings** page of the web app.

## The fan of a Pi 5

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

The **History** page shows graphs of the last 3 hours to 90 days, and gives you all values as a table. `machine-history 7` shows the lowest, average and highest values of the last 7 days over SSH.
