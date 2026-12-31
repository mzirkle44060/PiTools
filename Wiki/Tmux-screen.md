Log in over SSH, and everything you need is on one screen:

![The tmux screen: htop, the live system log, Claude and a shell](images/tmux-screen.png)

Choose the picture to see it in full size. This is what is where:

```
+----------+-------------------------+
|  htop    |  live system log        |
|          |                         |
+----------+-------------------------+
|  Claude  |  your shell             |
|          |  $ health               |
+----------+-------------------------+
```

This is [tmux](https://github.com/tmux/tmux/wiki), a program that keeps running on the Pi when your connection drops. The next login brings you back to where you were, with everything still running.

## Turn it on

| Command | What it does |
|---|---|
| `login-screen on` | Opens the screen at every SSH login |
| `login-screen off` | Stops doing so |
| `login-screen` | Opens it now |
| `login-screen claude on` | Adds a pane for [Claude](Claude-on-the-Pi) under htop |
| `login-screen claude off` | Doesn't open that pane any more |

It counts for your own user only. `scp` and commands such as `ssh pi@raspberrypi health` work as before.

## The keys that matter
Press **Ctrl+B**, let go, and then press the key.

| Key | What it does |
|---|---|
| Arrow keys | Move to another pane |
| Ctrl+Arrow keys | Resize the pane |
| `z` | Make the pane fill the screen, and back |
| `d` | Leave. Everything keeps running |
| `[` | Scroll back. `q` returns |
| `0` | An empty window with only a shell |
| `1` | Back to the screen above |
| `c` | Open another window |
| `x` | Close the pane |

`tmux-keys` shows these on the Pi, `tmux-keys all` shows every key, and `tmux-keys copy` searches for one.

## Good to know
- **To end the SSH session,** use Ctrl+B and then `d`. Typing `exit` only closes the pane you are in.
- **On a phone,** the panes get small. Ctrl+B and then `z` makes one fill the screen.
- **A long job,** such as a big copy, carries on if you close the window or lose the connection.
