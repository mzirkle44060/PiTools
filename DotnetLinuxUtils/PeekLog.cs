using DotnetBash;

public static class PeekLog
{
    private static void DisplayPeekLogHelp()
    {
        ConsoleBuffer.WriteBufferLine("Peek Log Help:");
        ConsoleBuffer.WriteBufferLine("'<interval>' '<grep phrase>' Interval to peek the log e.g '1 hour ago', '2 minute ago', 'yesterday', or 'today', phrase to grep for (note the single quotes for both parameters)");
        ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
    }

    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        if (args.Length == 0 || args[0] == "--help")
        {
            DisplayPeekLogHelp();
            return 0;
        }
        if (args.Length < 2)
        {
            ConsoleBuffer.WriteBufferLine("Usage: <interval> <grep phrase>");
            return 1;
        }

        string output = await new JournalReader(new BashExecutor()).SearchAsync(args[0], args[1]);
        if (output.Length == 0)
            ConsoleBuffer.WriteBufferLine("No matching log entries.");
        else
            ConsoleBuffer.DisplayPagedString(output, ['\n'], 10);
        return 0;
    }
}
