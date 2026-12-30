Containers are apps that bring everything they need with them, such as Home Assistant, Pi-hole or a media server. The **Containers** page adds, updates and removes them, and shows their logs. It uses Docker, which you can install there. That takes about 500 MB.

## Add an app
1. Find its `compose.yaml` or `docker-compose.yml`. Most projects show one in their instructions.
2. Paste it on the page, and change what it says you should, such as passwords.
3. Give it a name, in small letters, digits and dashes.

Only use images that you trust: an app can ask for full access to the Pi. It also has to support ARM, which most popular ones do.

## Good to know
- Apps are in `/srv/containers`, each in its own folder.
- **Backups:** add `/srv/containers` and `/var/lib/docker/volumes` on the [Backups](Backups) page.
- **Firewall:** the ports of containers can be reached even if the [firewall](Security) is on.

| Command | What it does |
|---|---|
| `sudo containers` | Show all containers |
| `sudo containers update <app>` | Download the newest version, and start it |

For everything else, there is Docker's own command, `docker`.
