
using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Extensions.Configuration;

public static class ConsoleBuffer
{
    public static IConfiguration? Configuration { get; set; }
    
    private static int _cursorLeft = 0;
    private static int _cursorTop = 0;
    private static readonly List<string> _buffer = new List<string>();
    private static bool _enableBuffering = false;
    private static readonly object _lockObject = new object();

    /// <summary>
    /// Enable or disable buffering mode
    /// </summary>
    public static bool EnableBuffering 
    { 
        get => _enableBuffering; 
        set => _enableBuffering = value; 
    }

    /// <summary>
    /// Get the current cursor position
    /// </summary>
    public static (int Left, int Top) CursorPosition => (_cursorLeft, _cursorTop);

    /// <summary>
    /// Set the cursor position
    /// </summary>
    public static void SetCursorPosition(int left, int top)
    {
        lock (_lockObject)
        {
            _cursorLeft = Math.Max(0, left);
            _cursorTop = Math.Max(0, top);
            
            try
            {
                Console.SetCursorPosition(_cursorLeft, _cursorTop);
            }
            catch (ArgumentOutOfRangeException)
            {
                // Handle case where position is outside console bounds
                _cursorLeft = 0;
                _cursorTop = Console.CursorTop;
                Console.SetCursorPosition(_cursorLeft, _cursorTop);
            }
        }
    }

    /// <summary>
    /// Move cursor relative to current position
    /// </summary>
    public static void MoveCursor(int deltaLeft, int deltaTop)
    {
        SetCursorPosition(_cursorLeft + deltaLeft, _cursorTop + deltaTop);
    }


    /// <summary>
    /// How many lines to show before pausing, for DisplayPagedString
    /// </summary>
    public static int LinesPerPage => Console.IsOutputRedirected ? int.MaxValue : Math.Max(10, Console.WindowHeight - 4);

    /// <summary>
    /// Write text a page at a time. Doesn't pause when input or output is redirected.
    /// </summary>
    public static void DisplayPagedString(string message, char[] delimiters, int pagesize)
    {
        var lines = message.Split(delimiters, StringSplitOptions.RemoveEmptyEntries);
        bool interactive = !Console.IsInputRedirected && !Console.IsOutputRedirected;
        for (int i = 0; i < lines.Length; i++)
        {
            if (interactive && i > 0 && i % pagesize == 0)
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
            WriteBufferLine(lines[i]);
        }
    }

    /// <summary>
    /// Write message to console buffer with cursor positioning
    /// </summary>
    public static void WriteBuffer(string message)
    {
        if (string.IsNullOrEmpty(message))
            return;

        lock (_lockObject)
        {
            if (_enableBuffering)
            {
                _buffer.Add(message);
            }
            else
            {
                WriteToConsole(message);
            }
        }
    }

    /// <summary>
    /// Write message at specific cursor position
    /// </summary>
    public static void WriteBufferAt(string message, int left, int top)
    {
        lock (_lockObject)
        {
            var originalLeft = _cursorLeft;
            var originalTop = _cursorTop;
            
            SetCursorPosition(left, top);
            WriteBuffer(message);
            
            // Restore original position if not in buffering mode
            if (!_enableBuffering)
            {
                SetCursorPosition(originalLeft, originalTop);
            }
        }
    }

    /// <summary>
    /// Write message with specified color
    /// </summary>
    public static void WriteBufferColored(string message, ConsoleColor foreground, ConsoleColor? background = null)
    {
        lock (_lockObject)
        {
            var originalForeground = Console.ForegroundColor;
            var originalBackground = Console.BackgroundColor;
            
            Console.ForegroundColor = foreground;
            if (background.HasValue)
                Console.BackgroundColor = background.Value;
            
            WriteBuffer(message);
            
            Console.ForegroundColor = originalForeground;
            Console.BackgroundColor = originalBackground;
        }
    }

    /// <summary>
    /// Clear the entire console
    /// </summary>
    public static void Clear()
    {
        lock (_lockObject)
        {
            Console.Clear();
            _cursorLeft = 0;
            _cursorTop = 0;
        }
    }

    /// <summary>
    /// Clear a specific line
    /// </summary>
    public static void ClearLine(int lineNumber)
    {
        lock (_lockObject)
        {
            var originalLeft = _cursorLeft;
            var originalTop = _cursorTop;
            
            SetCursorPosition(0, lineNumber);
            Console.Write(new string(' ', Console.WindowWidth - 1));
            
            SetCursorPosition(originalLeft, originalTop);
        }
    }

    /// <summary>
    /// Clear current line
    /// </summary>
    public static void ClearCurrentLine()
    {
        ClearLine(_cursorTop);
    }

    /// <summary>
    /// Flush all buffered content to console
    /// </summary>
    public static void FlushBuffer()
    {
        lock (_lockObject)
        {
            if (_buffer.Count > 0)
            {
                foreach (var message in _buffer)
                {
                    WriteToConsole(message);
                }
                _buffer.Clear();
            }
        }
    }

    /// <summary>
    /// Get all buffered messages
    /// </summary>
    public static string[] GetBufferedMessages()
    {
        lock (_lockObject)
        {
            return _buffer.ToArray();
        }
    }

    /// <summary>
    /// Clear the buffer without writing to console
    /// </summary>
    public static void ClearBuffer()
    {
        lock (_lockObject)
        {
            _buffer.Clear();
        }
    }

    /// <summary>
    /// Write a line and advance cursor to next line
    /// </summary>
    public static void WriteBufferLine(string message = "")
    {
        WriteBuffer(message + Environment.NewLine);
        _cursorTop++;
        _cursorLeft = 0;
    }

    /// <summary>
    /// Display a progress bar at current cursor position
    /// </summary>
    public static void WriteProgressBar(int progress, int total, int width = 50, char fillChar = '█', char emptyChar = '░')
    {
        if (total <= 0) return;
        
        progress = Math.Max(0, Math.Min(progress, total));
        int filledWidth = (int)((double)progress / total * width);
        
        var bar = new StringBuilder();
        bar.Append('[');
        bar.Append(new string(fillChar, filledWidth));
        bar.Append(new string(emptyChar, width - filledWidth));
        bar.Append(']');
        bar.Append($" {progress}/{total} ({(double)progress / total * 100:F1}%)");
        
        WriteBuffer(bar.ToString());
    }

    private static void WriteToConsole(string message)
    {
        Console.Write(message);
        
        // Update cursor position tracking
        var lines = message.Split('\n');
        if (lines.Length > 1)
        {
            _cursorTop += lines.Length - 1;
            _cursorLeft = lines[^1].Length;
        }
        else
        {
            _cursorLeft += message.Length;
        }
        
        // Handle carriage returns
        if (message.Contains('\r'))
        {
            _cursorLeft = 0;
        }
    }
}