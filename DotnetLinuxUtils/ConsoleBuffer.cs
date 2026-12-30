/// <summary>Writes what the commands say.</summary>
public static class ConsoleBuffer
{
    /// <summary>How many lines <see cref="DisplayPagedString"/> can show at once in this terminal.</summary>
    public static int LinesPerPage => Console.IsOutputRedirected ? int.MaxValue : Math.Max(10, Console.WindowHeight - 4);

    public static void WriteBuffer(string message) => Console.Write(message);

    public static void WriteBufferLine(string message = "") => Console.WriteLine(message);

    public static void WriteBufferColored(string message, ConsoleColor foreground)
    {
        var before = Console.ForegroundColor;
        Console.ForegroundColor = foreground;
        Console.Write(message);
        Console.ForegroundColor = before;
    }

    /// <summary>Writes text a page at a time, without empty lines. Doesn't pause when input or output is redirected.</summary>
    public static void DisplayPagedString(string message, char[] delimiters, int pageSize)
    {
        string[] lines = message.Split(delimiters, StringSplitOptions.RemoveEmptyEntries);
        bool interactive = !Console.IsInputRedirected && !Console.IsOutputRedirected;
        for (int i = 0; i < lines.Length; i++)
        {
            if (interactive && i > 0 && i % pageSize == 0)
            {
                Console.WriteLine("\nPress Enter to continue or Esc to exit...");
                ConsoleKey key;
                do
                {
                    key = Console.ReadKey(true).Key;
                    if (key == ConsoleKey.Escape)
                        return;
                } while (key != ConsoleKey.Enter);
            }
            Console.WriteLine(lines[i]);
        }
    }
}
