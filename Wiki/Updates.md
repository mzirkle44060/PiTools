The **Updates** page shows what is waiting, marks security fixes, and installs what you choose. That includes new versions of PiTools, if you [installed](Install) it from its package source.

- Installing goes on if you close the page or lose the connection.
- Services that are updated restart, such as a database. Settings that you changed stay.
- The page says when the Pi needs a restart, and offers it.
- **Nothing is installed by itself.** You can let the Pi look every day. Security fixes then show up at the top of every page, and by email if [alerts](Alerts) are on.

| Command | What it does |
|---|---|
| `updates` | Show what is waiting |
| `sudo updates check` | Look for new ones |
| `sudo updates install` | Install all of them |
| `sudo updates install security` | Install only the security fixes |
| `sudo updates hold <package>` | Keep a package as it is. `release` undoes that |
| `sudo updates daily on` | Look every day |
