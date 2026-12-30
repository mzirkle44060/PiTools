SD cards fail. Backups are encrypted, only store what changed, and run every night by themselves.

![What is backed up, and when](images/backups.png)

## Set them up
1. Open the **Backups** page, and choose **Add a place**.
2. Choose what to back up, and when. The suggestion fits most Pis.
3. **Save the recovery password** in your password manager or on paper. Without it, the backups are lost if this Pi breaks.

## Where they can go
- Another drive on the Pi (USB or SSD)
- Another Pi or Linux machine, over SSH
- A shared folder on a Windows PC or a NAS
- OneDrive or Google Drive
- Backblaze B2, Amazon S3 or similar

The page shows what each one needs. Several places at once are possible, and one outside your home also helps after a fire or theft.

## What is backed up
- The Pi's settings, and the list of installed packages
- Home folders
- The databases that are running, exported in a form that can be restored
- Other folders that you add. Don't add the files of a running database: a copy of them can be useless

By default, it runs at 03:00 and keeps one backup for each of the last 7 days, 4 weeks and 6 months. If the Pi is off at that time, it catches up at the next start.

## Get files back
On the page, choose a place and a day, and then a file, a folder or everything. It goes to a new folder in `/var/restored`, so nothing is overwritten.

Over SSH:

```bash
sudo backup days 1
sudo backup restore 1 a1b2c3d4 /home/pi/notes.txt
```

**After a broken SD card:** install PiTools on the new one, enter the old recovery password on the **Backups** page, and add the place where the backups are. Then get back what you need.

| Command | What it does |
|---|---|
| `backup` | Show how the last ones went |
| `sudo backup run` | Make one now |
| `sudo backup password` | Show the recovery password |

> **Try it once,** before you need it: get one file back, and open it.
