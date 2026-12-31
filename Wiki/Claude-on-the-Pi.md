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

## Ideas
- *Is this Pi healthy? What would you improve?*
- *Explain this error, and fix it if it is safe.*
- *Set up a service that starts my script after every restart.*
- *What changed on this Pi in the last days?*
- *Write down how this Pi is set up, so that I can set it up again.*

## In the web app
Once Claude Code is installed, every page of the [web app](Web-app) has a round button at the bottom right. It opens a chat with the same Claude, also on your phone.

![The chat window over the Health page](images/claude-chat.png)

- **Allow or refuse.** When Claude wants to change something, a card shows exactly what. Nothing happens until you answer.
- **Passwords.** If a command needs `sudo`, the chat asks for your password. It goes to `sudo`, not to Claude.
- **Carry on later.** Close the window, or lock your phone: Claude goes on, and a dot on the button shows that there is something new. An exclamation mark means that it waits for your answer.
- **Your language.** Claude answers in the language of the page, which you choose next to your name. If you want another one, ask for it.
- **Earlier conversations.** The clock at the top lists them, also those from the tmux screen.
- **From the log.** On the Logs page, open a message and choose **Ask Claude about it**.

Everybody who can log in uses Claude as themselves: with their own sign-in, their own conversations and their own rights. So each person runs `claude-pi` over SSH once, to sign in. The web app can't do that part.

After 15 quiet minutes, Claude Code stops, to free memory. The next message starts it again where you left off.

## What it may do
- It can look around by itself, such as at `health`, `disk` or a log.
- It **asks before it changes anything**.
- For administrator rights, a box asks for your password. Claude never sees the password, and you see the command before you agree to it.
- It is told to leave the recovery password of your backups and your SSH keys alone.

What Claude reads, such as logs, is sent to Anthropic to answer you.
