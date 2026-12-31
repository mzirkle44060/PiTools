The gear next to the title of the [web app](Web-app) opens the settings. Only users that may use `sudo` see it.

![The Settings page](images/settings.png)

## Look
Choose a theme and an icon. They count for everybody who opens this Pi's app, so give each Pi its own look, and you see at once which one you are on.

- **Themes:** Classic, Midnight, Berry, Forest, Arctic, Terminal and High contrast. **Like my device** is light or dark, like your phone or PC.
- **Icon:** it is in the browser's tab, and on your phone's home screen if you add the app there. A phone keeps the icon it was added with.

## Services
The [services](Services) that show up under Health. Type a name, or choose one from the list, and choose **Add**. **Remove** only takes a service off this list. It goes on running.

## Fan
For the fan of a Pi 5. Four steps say from which temperature it turns how fast. **Quiet**, **Default** and **Cool** fill in ready-made steps, which you can change before you save them:

| | Step 1 | Step 2 | Step 3 | Step 4 |
|---|---|---|---|---|
| Quiet | 60 °C, 29% | 67 °C, 40% | 73 °C, 65% | 78 °C, 100% |
| Default | 50 °C, 29% | 60 °C, 49% | 67.5 °C, 69% | 75 °C, 98% |
| Cool | 40 °C, 35% | 50 °C, 55% | 58 °C, 80% | 65 °C, 100% |

New temperatures apply at once, new speeds after a restart. **Test the fan** runs it at full speed for 5 seconds.

If the page says that there is no fan, plug it in while the Pi is off. The Pi only looks for it when it starts.

Over SSH, [`fan`](Commands#fan) does the same.

## Address of this web app
The app answers on its own port, 5443. Choose **Use the usual ports**, and it also takes those of websites, 80 and 443. Its address then needs no number: `https://raspberrypi.local`. If you leave out `https://`, it adds that itself.

- **Leave this off** if another website or app on the Pi needs these ports, such as Pi-hole or a web server in a container. If one of them has port 443 already, the page says so and changes nothing.
- Port 5443 always works too. Your other Pis and old bookmarks go on using it.
- The [firewall](Security#firewall) lets the same people through as on port 5443.

Over SSH: `webdevkit ports standard`, and `webdevkit ports default` to go back.

## Wi-Fi power saving
It can make a Pi slow to answer over Wi-Fi, or drop out. Turn it off on every Pi that is always plugged in. This part is only there if the Pi has Wi-Fi.

Over SSH: `wifi --powersave off`

## Other settings

| Setting | Where |
|---|---|
| Language | Next to your name, for each browser |
| Keep the log after a restart | At the bottom of [Logs](Logs) |
| Emails | [Alerts](Alerts) |
| Look for updates every day | [Updates](Updates) |
| Firewall and SSH | [Security](Security) |
