using DotnetBash;
using Microsoft.Extensions.Configuration;

public static class RadiusUsers
{
    public static async Task<int> ProcessModuleCommandAsync(IConfiguration config, string[] args)
    {
        if (args.Length == 0 || args[0] == "--help")
        {
            DisplayRadiusUsersHelp();
            return 0;
        }

        string? filePath = config["RadiusUsersFilePath"];
        if (string.IsNullOrWhiteSpace(filePath))
        {
            ConsoleBuffer.WriteBufferLine("RadiusUsersFilePath is not set in configuration.json.");
            return 1;
        }

        var store = new RadiusUserStore(filePath, new BashExecutor());
        ConsoleBuffer.WriteBufferLine($"Using Radius users file: {filePath}");

        switch (args[0].ToLowerInvariant())
        {
            case "-b":
                ConsoleBuffer.WriteBufferLine($"Backup created at: {await store.BackupAsync()}");
                return 0;

            case "-r":
                await RestartAsync(store);
                return 0;

            case "-f":
                if (args.Length != 2)
                    return Usage("-f <username>");
                string? entry = await store.FindAsync(args[1]);
                ConsoleBuffer.WriteBufferLine(entry ?? $"User {args[1]} not found.");
                return entry is null ? 1 : 0;

            case "-q":
                ConsoleBuffer.DisplayPagedString(await store.ReadAllAsync(), ['\n'], 10);
                return 0;

            case "-a":
                if (args.Length is not (3 or 4))
                    return Usage("-a <username> <password> [description] (quote a value that contains spaces)");
                await store.AddAsync(args[1], args[2], args.ElementAtOrDefault(3) ?? "");
                ConsoleBuffer.WriteBufferLine($"Radius user {args[1]} added.");
                await RestartAsync(store);
                return 0;

            case "-l":
                var users = await store.GetUsersAsync();
                int width = users.Select(u => u.Name.Length).DefaultIfEmpty().Max();
                foreach (var user in users)
                    ConsoleBuffer.WriteBufferLine($"{user.Name.PadRight(width)}  {user.Description}".TrimEnd());
                if (users.Count == 0)
                    ConsoleBuffer.WriteBufferLine("There are no users yet.");
                return 0;

            case "-c":
                if (args.Length is not (2 or 3))
                    return Usage("-c <username> [description] (quote a value that contains spaces)");
                await store.SetDescriptionAsync(args[1], args.ElementAtOrDefault(2) ?? "");
                ConsoleBuffer.WriteBufferLine($"Description of Radius user {args[1]} changed.");
                return 0;

            case "-g":
                if (args.Length > 2)
                    return Usage("-g [greeting] (quote a value that contains spaces)");
                if (args.Length == 2)
                {
                    await store.SetGreetingAsync(args[1]);
                    await RestartAsync(store);
                }
                Console.WriteLine($"Greeting: {await store.GetGreetingAsync()}");
                return 0;

            case "-p":
                if (args.Length != 3)
                    return Usage("-p <username> <password> (quote a value that contains spaces)");
                await store.ChangePasswordAsync(args[1], args[2]);
                ConsoleBuffer.WriteBufferLine($"Password of Radius user {args[1]} changed.");
                await RestartAsync(store);
                return 0;

            case "-d":
                if (args.Length != 2)
                    return Usage("-d <username>");
                if (!await store.DeleteAsync(args[1]))
                {
                    ConsoleBuffer.WriteBufferLine($"User {args[1]} not found. Nothing was changed.");
                    return 1;
                }
                ConsoleBuffer.WriteBufferLine($"Radius user {args[1]} deleted. Previous file: {store.DeleteBackupPath}");
                await RestartAsync(store);
                return 0;

            default:
                ConsoleBuffer.WriteBufferLine($"Unknown command: {args[0]}");
                DisplayRadiusUsersHelp();
                return 1;
        }
    }

    private static async Task RestartAsync(RadiusUserStore store)
    {
        ConsoleBuffer.WriteBufferLine("Restarting Radius service...");
        await store.RestartServiceAsync();
        ConsoleBuffer.WriteBufferLine("Radius service restarted successfully.");
    }

    private static int Usage(string usage)
    {
        ConsoleBuffer.WriteBufferLine($"Usage: radius-users {usage}");
        return 1;
    }

    private static void DisplayRadiusUsersHelp()
    {
        ConsoleBuffer.WriteBufferLine("Radius Users Module Help:");
        ConsoleBuffer.WriteBufferLine("-f <username>: Find a Radius user");
        ConsoleBuffer.WriteBufferLine("-l: List the Radius users with their descriptions, without passwords");
        ConsoleBuffer.WriteBufferLine("-q: Show the whole Radius users file, with passwords");
        ConsoleBuffer.WriteBufferLine("-a <username> <password> [description]: Add a new Radius user");
        ConsoleBuffer.WriteBufferLine("-c <username> [description]: Change a Radius user's description, or remove it");
        ConsoleBuffer.WriteBufferLine("-p <username> <password>: Change a Radius user's password");
        ConsoleBuffer.WriteBufferLine("-g [greeting]: Show what users are told when they sign in, or change it for everybody");
        ConsoleBuffer.WriteBufferLine("-d <username>: Delete a Radius user (the previous file is backed up)");
        ConsoleBuffer.WriteBufferLine("-r: Restart the FreeRadius Service");
        ConsoleBuffer.WriteBufferLine("-b: Backup Radius Users File");
        ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
    }
}
