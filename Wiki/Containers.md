Containers are apps that bring everything they need with them, such as Home Assistant, Pi-hole or a media server. The **Containers** page adds, updates and removes them, and shows their logs. It uses Docker, which you can install there. That takes about 500 MB.

![The Containers page](images/containers.png)

## Add an app
1. Find its `compose.yaml` or `docker-compose.yml`. Most projects show one in their instructions.
2. Paste it on the page, and change what it says you should, such as passwords.
3. Give it a name, in small letters, digits and dashes.

Only use images that you trust: an app can ask for full access to the Pi. It also has to support ARM, which most popular ones do.

For example, a small web server on port 8080:

```yaml
services:
  web:
    image: nginx:latest
    ports:
      - "8080:80"
    restart: unless-stopped
```

## What the page can do

| Button | What it does |
|---|---|
| **Update** | Downloads the newest version of the app, and starts it |
| **Change...** | Opens its file again. Saving restarts the app |
| **Remove...** | Stops it and takes it away. What it stored stays on the Pi |
| **Log** | Shows what a container wrote. The first place to look if it doesn't work |
| **Restart**, **Stop**, **Start** | For one container |

The number after **Port** opens the app in your browser. Containers that you started with `docker` yourself are under **Started by themselves**.

You can leave the page while it works. It goes on.

## Good to know
- Apps are in `/srv/containers`, each in its own folder.
- **Backups:** add `/srv/containers` and `/var/lib/docker/volumes` on the [Backups](Backups) page.
- **Firewall:** the ports of containers can be reached even if the [firewall](Security) is on. To open a port only for the Pi itself, write `127.0.0.1:` in front of it, such as `"127.0.0.1:8080:80"`.

| Command | What it does |
|---|---|
| `sudo containers` | Show all containers |
| `sudo containers update <app>` | Download the newest version, and start it |

For everything else, there is Docker's own command, `docker`.
