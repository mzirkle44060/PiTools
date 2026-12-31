SD cards fail. Backups are encrypted, only store what changed, and run every night by themselves.

![What is backed up, and when](images/backups.png)

## Set them up
1. Open the **Backups** page, and choose **Add a place**.
2. Choose what to back up, and when. The suggestion fits most Pis.
3. **Save the recovery password** in your password manager or on paper. Without it, the backups are lost if this Pi breaks.

## Where they can go

| Place | What you need |
|---|---|
| Another drive on the Pi | A USB drive or SSD that is mounted, with a line in `/etc/fstab` so that it is there after a restart too |
| Another Pi or Linux machine | Its address and a user there. The page shows one command to run on it, which lets this Pi store files there and nothing else |
| A shared folder on a Windows PC or a NAS | Its address, the name of the share, and a user that may change it. A separate user just for this is best |
| OneDrive or Google Drive | A PC, once, to sign in. The page leads you through it |
| Backblaze B2 | A bucket, and an application key for it |
| Amazon S3, Cloudflare R2, Wasabi, MinIO and similar | The endpoint, a bucket, and an access key |

**Test and add** tries the place before it saves it. Every Pi needs a folder of its own there. Several places at once are possible, and one outside your home also helps after a fire or theft.

## What is backed up
- The Pi's settings, and the list of installed packages
- Home folders
- The databases that are running, exported in a form that can be restored
- Other folders that you add. Don't add the files of a running database: a copy of them can be useless

The page says which databases it found, and what is missing if one can't be exported yet.

By default, it runs at 03:00 and keeps one backup for each of the last 7 days, 4 weeks and 6 months. If the Pi is off at that time, it catches up at the next start.

## Get files back
![Choosing what to get back](images/restore.png)

On the page, choose a place and a day, and then **Get back** next to a file or folder, or everything. It goes to a new folder in `/var/restored`, so nothing is overwritten.

Over SSH:

```bash
backup                    # shows the number of each place
sudo backup days 1        # lists the backups at place 1
sudo backup restore 1 a1b2c3d4 /home/pi/notes.txt
```

**After a broken SD card:** install PiTools on the new one, enter the old recovery password on the **Backups** page, and add the place where the backups are. Then get back what you need.

| Command | What it does |
|---|---|
| `backup` | Show how the last ones went |
| `sudo backup run` | Make one now |
| `sudo backup password` | Show the recovery password |

## A backup failed
- `health` and the page say why. `services log pi-backup` shows everything.
- **A drive:** is it plugged in and mounted? `disk` lists it.
- **Another machine:** is it on? Did its address change?
- **The cloud:** signing in can expire. Remove the place and add it again with the same folder. The backups there stay.

> **Try it once,** before you need it: get one file back, and open it.
