using System;
using System.Threading;

public static class CursorTest
{
    public static void RunCursorTests()
    {
        Console.Clear();
        
        // Test basic cursor positioning
        ConsoleBuffer.WriteBufferAt("Hello, World!", 10, 2);
        ConsoleBuffer.WriteBufferAt("This is at position (5, 4)", 5, 4);
        
        // Test colored output
        ConsoleBuffer.WriteBufferAt("This is RED text", 0, 6);
        ConsoleBuffer.WriteBufferColored("This is GREEN text", ConsoleColor.Green);
        Console.WriteLine();
        ConsoleBuffer.WriteBufferColored("This is BLUE on YELLOW", ConsoleColor.Blue, ConsoleColor.Yellow);
        Console.WriteLine();
        
        // Test progress bar
        Console.WriteLine("\nProgress Bar Demo:");
        for (int i = 0; i <= 100; i += 10)
        {
            ConsoleBuffer.SetCursorPosition(0, Console.CursorTop);
            ConsoleBuffer.WriteProgressBar(i, 100, 30);
            Thread.Sleep(200);
        }
        
        Console.WriteLine("\n\nBuffer Test:");
        
        // Test buffering
        ConsoleBuffer.EnableBuffering = true;
        ConsoleBuffer.WriteBuffer("Buffered line 1\n");
        ConsoleBuffer.WriteBuffer("Buffered line 2\n");
        ConsoleBuffer.WriteBuffer("Buffered line 3\n");
        
        Console.WriteLine("Lines above are buffered (not shown yet)");
        Console.WriteLine("Press any key to flush buffer...");
        Console.ReadKey();
        
        ConsoleBuffer.FlushBuffer();
        ConsoleBuffer.EnableBuffering = false;
        
        // Test line operations
        Console.WriteLine("\nLine Operations Test:");
        ConsoleBuffer.WriteBufferLine("This line will be cleared in 2 seconds...");
        Thread.Sleep(2000);
        
        ConsoleBuffer.MoveCursor(0, -1); // Move up one line
        ConsoleBuffer.ClearCurrentLine();
        ConsoleBuffer.WriteBuffer("Line cleared and replaced!");
        
        Console.WriteLine("\n\nTest completed!");
    }
}
