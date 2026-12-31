The **Updates** page shows what is waiting, marks security fixes, and installs what you choose. That includes new versions of PiTools, if you [installed](Install) it from its package source.

![The Updates page](images/updates.png)

- Installing goes on if you close the page or lose the connection.
- Services that are updated restart, such as a database. Settings that you changed stay.
- The page says when the Pi needs a restart, and offers it.
- **Nothing is installed by itself.** You can let the Pi look every day. Security fixes then show up at the top of every page, and by email if [alerts](Alerts) are on.

| Button | What it does |
|---|---|
| **Look for updates** | Looks now |
| **Install all...** | Installs everything, after asking |
| **Only the security fixes...** | Leaves the others for later |
| **Hold** | Keeps a package as it is. **Release** undoes that |
| **Restart...** | Is there if the Pi needs a restart, such as for a new kernel |

## Over SSH

| Command | What it does |
|---|---|
| `updates` | Show what is waiting |
| `sudo updates check` | Look for new ones |
| `sudo updates install` | Install all of them |
| `sudo updates install security` | Install only the security fixes |
| `sudo updates hold <package>` | Keep a package as it is. `release` undoes that |
| `sudo updates daily on` | Look every day. `off` stops that |

## Something goes wrong
- **The installation was cut off,** such as by a power cut: start it again, and it finishes.
- **It failed:** the page shows what it said. Often, the internet connection or a package source had a problem, so try again later.
- **"These need other packages to be removed":** look at them yourself, with `sudo apt full-upgrade`. It asks before it does anything.
