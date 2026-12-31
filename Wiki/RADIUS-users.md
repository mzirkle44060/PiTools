On the Pi's own Wi-Fi, everybody signs in with a name and password of their own instead of one shared password. FreeRADIUS checks them, and this page manages them. If somebody loses a phone, you delete that user, and nobody else has to change anything.

You need this for the Wi-Fi of the [router or access point](Router-and-access-point). Other devices that ask a RADIUS server can use the same users, but you have to set that up in FreeRADIUS yourself.

## Before you start
```bash
sudo apt install freeradius
```

## In the web app
![The RADIUS users page](images/radius-users.png)

| To | Do this |
|---|---|
| Add somebody | **Add a user**. The description is optional, such as whose device it is |
| Change the description | **Description...** |
| Give a new password | **New password...** |
| Remove somebody | **Delete...** They can't sign in any more |
| Change the greeting | Enter it at the bottom, and choose **Save greeting**. Not every device shows it |

> **Use passwords that aren't used anywhere else.** FreeRADIUS stores them readable on the Pi. The page never shows them again.

## Over SSH

| Command | What it does |
|---|---|
| `radius-users -l` | List everybody, without passwords |
| `radius-users -a anna "a password" "Anna's phone"` | Add a user |
| `radius-users -p anna "a new password"` | Change a password |
| `radius-users -c anna "Anna's tablet"` | Change a description |
| `radius-users -d anna` | Delete a user |

[All options](Commands#radius-users)

## Set up a device
1. Add its user here.
2. On the **Router** page, choose **the certificate**, and install that file on the device as a trusted Wi-Fi certificate.
3. Choose the Wi-Fi network, and enter the name and password. If the device asks for a domain, enter the name of the Pi.

`router cert` shows the steps too.

## Somebody can't sign in
- Is it the right name? Capital letters matter.
- Does `services log freeradius` show the attempt? If not, the device doesn't get that far: check the name of the network and the certificate.
- If the certificate was made again, because the Pi was set up anew, the device needs the new one.
