using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DotnetBash;

/// <summary>Everything about "claude-pi" except starting it, which Packaging/claude-pi does.</summary>
public static class ClaudeModule
{
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        var claude = new ClaudeManager(new BashExecutor(), Home);
        switch (args)
        {
            // Before every start.
            case ["prepare"]:
                return await PrepareAsync(claude);
            case ["settings"]:
                Console.WriteLine(claude.GetSettings());
                return 0;

            // For the web app. See ClaudeHelper, which runs these as the person who logged in.
            case ["web-status"]:
                var found = await claude.GetStatusAsync();
                Console.WriteLine(JsonSerializer.Serialize(new ClaudeWebStatus(found.Version is not null, found.SignedIn, found.Version)));
                return 0;
            case ["web-conversations"]:
                Console.WriteLine(JsonSerializer.Serialize(new ClaudeConversations(Home).List()));
                return 0;
            case ["web-history", var id]:
                Console.WriteLine(JsonSerializer.Serialize(new ClaudeConversations(Home).GetHistory(id)));
                return 0;
            case ["web-folder"]:
                claude.PrepareFolder();
                return 0;
            case ["web-password"]:
                return await AskWebForPasswordAsync();

            case ["install"]:
                return await InstallAsync(claude);
            case ["uninstall"]:
                await claude.UninstallAsync();
                ConsoleBuffer.WriteBufferLine("Claude Code was removed. Your conversations are still in ~/.claude and ~/claude.");
                ConsoleBuffer.WriteBufferLine("If you added its pane to the login screen, remove that with: login-screen claude off");
                return 0;

            case ["key"]:
                return AskForKey(claude);
            case ["key", "remove"]:
                ConsoleBuffer.WriteBufferLine(claude.RemoveKey()
                    ? "The API key was removed from this machine. To stop it from working anywhere, delete it in the Claude Console too."
                    : "No API key was stored.");
                return 0;

            case ["status"]:
                return await ShowStatusAsync(claude);

            default:
                DisplayClaudeHelp();
                return args is ["--help"] ? 0 : 1;
        }
    }

    /// <summary>Started by sudo. The helper checks that, asks in the web app, and answers with the password or nothing.</summary>
    private static async Task<int> AskWebForPasswordAsync()
    {
        if (Environment.GetEnvironmentVariable("WEBDEVKIT_ASK") is not { Length: > 0 } path)
            return 1;
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path));
        await using var answer = new NetworkStream(socket);
        using var password = new MemoryStream();
        await answer.CopyToAsync(password);
        if (password.Length == 0)
            return 1;
        await using var output = Console.OpenStandardOutput();
        await output.WriteAsync(password.ToArray());
        return 0;
    }

    private static async Task<int> PrepareAsync(ClaudeManager claude)
    {
        if (Environment.IsPrivilegedProcess)
        {
            ConsoleBuffer.WriteBufferLine("Start this as yourself, without sudo. Claude asks for your password when it needs it.");
            return 1;
        }
        bool installed = await claude.IsInstalledAsync();
        if (!installed || !claude.KeepsSudoApart)
        {
            if (!Confirm(installed ? "Claude Code isn't set up for this machine yet. Do that now?" : "Claude Code isn't installed yet. Install it now?"))
                return 1;
            if (await InstallAsync(claude) is not 0 and var failed)
                return failed;
        }

        if (claude.PrepareFolder())
            ConsoleBuffer.WriteBufferLine("Claude will ask if you trust the folder claude in your home folder. It's new and empty, so choose Yes.");
        if (!(await claude.GetStatusAsync()).SignedIn)
        {
            ConsoleBuffer.WriteBufferLine();
            ConsoleBuffer.WriteBufferLine("How do you want to sign in?");
            ConsoleBuffer.WriteBufferLine("  1  With your Claude account. You open a link on your PC and paste a code back here");
            ConsoleBuffer.WriteBufferLine("  2  With an API key from the Claude Console, which is billed by use");
            Console.Write("1 or 2 [1]: ");
            if (Console.ReadLine()?.Trim() == "2" && AskForKey(claude) is not 0 and var failed)
                return failed;
        }
        if (Environment.GetEnvironmentVariable("TMUX") is null or "")
            ConsoleBuffer.WriteBufferLine("Outside tmux, Claude can't ask for your password, so it can't do anything that needs sudo.");
        return 0;
    }

    private static async Task<int> InstallAsync(ClaudeManager claude)
    {
        if (await claude.IsInstalledAsync())
        {
            ConsoleBuffer.WriteBufferLine("Claude Code is already installed. If it came from here, update it with: sudo apt update && sudo apt upgrade claude-code");
        }
        else
        {
            ConsoleBuffer.WriteBufferLine("Installing Claude Code from Anthropic's package repository. This can take a few minutes...");
            await claude.InstallAsync();
        }
        if (!claude.KeepsSudoApart)
        {
            await claude.KeepSudoApartAsync();
            ConsoleBuffer.WriteBufferLine("From now on, a password for sudo only counts for the pane that you type it in.");
        }
        ConsoleBuffer.WriteBufferLine("Ready. Start it with: claude-pi");
        ConsoleBuffer.WriteBufferLine("Give it a pane of its own under htop with: login-screen claude on");
        return 0;
    }

    private static int AskForKey(ClaudeManager claude)
    {
        ConsoleBuffer.WriteBufferLine("Create a key at https://platform.claude.com under API keys, and set a spending limit there.");
        Console.Write("Paste the key and press Enter. It isn't shown: ");
        string key = ReadHidden();
        if (key.Length == 0)
        {
            ConsoleBuffer.WriteBufferLine("Nothing was changed.");
            return 1;
        }
        claude.SaveKey(key);
        ConsoleBuffer.WriteBufferLine($"Saved the key ending in {key[^4..]}, readable only by you. Claude uses it from its next start.");
        ConsoleBuffer.WriteBufferLine("Go back to your Claude account with: claude-pi key remove");
        return 0;
    }

    private static string ReadHidden()
    {
        if (Console.IsInputRedirected)
            return Console.ReadLine()?.Trim() ?? "";
        var text = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
                break;
            if (key.Key == ConsoleKey.Backspace && text.Length > 0)
                text.Length--;
            else if (!char.IsControl(key.KeyChar))
                text.Append(key.KeyChar);
        }
        Console.WriteLine();
        return text.ToString().Trim();
    }

    private static async Task<int> ShowStatusAsync(ClaudeManager claude)
    {
        var status = await claude.GetStatusAsync();
        if (status.Version is null)
        {
            ConsoleBuffer.WriteBufferLine("Claude Code isn't installed. Install it with: claude-pi install");
            return 1;
        }
        ConsoleBuffer.WriteBufferLine($"Claude Code:  {status.Version}");
        ConsoleBuffer.WriteBufferLine("Signs in with: " + (status.KeyEnding is not null ? $"the API key ending in {status.KeyEnding}"
            : status.SignedIn ? "your Claude account" : "nothing yet. Start it with: claude-pi"));
        return 0;
    }

    private static bool Confirm(string question)
    {
        Console.Write($"{question} [Y/n]: ");
        return Console.ReadLine()?.Trim().ToLowerInvariant() is "" or "y" or "yes";
    }

    private static void DisplayClaudeHelp()
    {
        ConsoleBuffer.WriteBufferLine("Claude Usage:");
        ConsoleBuffer.WriteBufferLine("claude-pi: Start Claude, to look after this machine with you");
        ConsoleBuffer.WriteBufferLine("claude-pi -c: Carry on with the last conversation");
        ConsoleBuffer.WriteBufferLine("claude-pi install: Install Claude Code");
        ConsoleBuffer.WriteBufferLine("claude-pi key: Sign in with an API key instead of your Claude account");
        ConsoleBuffer.WriteBufferLine("claude-pi key remove: Go back to your Claude account");
        ConsoleBuffer.WriteBufferLine("claude-pi status: Show the version and how it signs in");
        ConsoleBuffer.WriteBufferLine("claude-pi uninstall: Remove Claude Code and the stored key");
        ConsoleBuffer.WriteBufferLine("login-screen claude on|off: Give Claude a pane under htop");
        ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
        ConsoleBuffer.WriteBufferLine("In the web app, the round button at the bottom of every page opens a chat with the same Claude.");
        ConsoleBuffer.WriteBufferLine("Claude looks around freely, but asks you before it changes anything. For sudo, a box asks for");
        ConsoleBuffer.WriteBufferLine("your password. What it reads, such as logs, is sent to Anthropic to answer you.");
    }
}
