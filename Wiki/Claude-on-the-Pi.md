`claude-pi` starts [Claude Code](https://claude.com/product/claude-code) on the Pi, and tells it about the tools here. Ask in your own words:

- *Why was the Pi slow last night?*
- *What is filling up the disk?*
- *The Wi-Fi drops every evening. Can you find out why?*

## Set it up
```bash
claude-pi install        # installs Claude Code
login-screen claude on   # gives it a pane in the tmux screen
```

You need a Claude account or an API key. For an API key, run `claude-pi key`.

| Command | What it does |
|---|---|
| `claude-pi` | Start Claude |
| `claude-pi -c` | Carry on with the last conversation |
| `claude-pi status` | Show the version, and how it signs in |
| `claude-pi key` | Sign in with an API key. `claude-pi key remove` goes back to your account |
| `claude-pi uninstall` | Remove Claude Code and the stored key |

## What it may do
- It can look around by itself, such as at `health`, `disk` or a log.
- It **asks before it changes anything**.
- For administrator rights, a box asks for your password. Claude never sees the password, and you see the command before you agree to it.
- It is told to leave the recovery password of your backups and your SSH keys alone.

What Claude reads, such as logs, is sent to Anthropic to answer you.
