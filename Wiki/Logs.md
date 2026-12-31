The **Logs** page searches everything that the Pi and its programs wrote down. It is for users that may use `sudo`.

![The Logs page](images/logs.png)

## Find something

| To | Do this |
|---|---|
| Search the messages | Type a part of one. Capital letters don't matter |
| Search for one of several things | Write a regular expression between slashes, such as `/error\|fail/` |
| Only see problems | Choose **Error**, **Warning** or both. The numbers show how many there are |
| See one program | Choose it in the list |
| Look at another time | Choose it in the list, or choose a bar in the graph to see only that time |
| Sort | Choose the title of a column |

The address of the page contains everything you chose, so you can bookmark a search.

## Look closer
Choose a message to see all of it, and what you can do with it:

- **Only** this program, or **hide** it
- **All about** the service it belongs to
- **What else happened then** shows everything from a minute before to a minute after. This often leads to the cause
- **Ask Claude about it** puts the message in the [chat with Claude](Claude-on-the-Pi), for you to look over and send. You see this if Claude Code is installed

## What happens all the time?
Choose **Group similar ones**. Messages that only differ in their numbers then become one line with a count, with the most frequent at the top.

## Watch live
**Watch live** shows new messages as they come, with the same filters. Use it to see what happens while you plug something in or restart a service.

A new message is highlighted for a moment, and the color then fades away. Open one to read it in peace: new ones wait until you close it.

## Keep the log after a restart
Raspberry Pi OS keeps its log only in memory, to spare the SD card. After a crash or a power cut, everything from before it is gone.

Turn on **Keep the log after a restart** at the bottom of the page if you want to find out why a Pi restarts. You can then choose **Before the last restart** as the time. It takes up to 200 MB. If the Pi has an SSD, there is no reason not to.

## Download
**Download** saves what you see as a text file, with up to 5,000 messages. Look through it before you share it: logs can contain names and addresses.

## Over SSH
`services log <name>` shows the log of one service, and `peek-logs '1 hour ago' 'error'` searches all of it.
