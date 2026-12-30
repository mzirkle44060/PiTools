namespace DotnetLinuxWeb.Machine;

/// <summary>
/// Shares each reading between everyone who is looking, so that many open pages cost the machine no more than one.
/// Reads nothing while nobody is looking.
/// </summary>
public sealed class MachineMonitor(IMachineReader reader, TimeProvider time) : IDisposable
{
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _reading = new(1);
    private MachineSnapshot? _last;
    private long _lastRead;

    public async Task<MachineSnapshot> GetAsync()
    {
        await _reading.WaitAsync();
        try
        {
            if (_last is null || time.GetElapsedTime(_lastRead) >= Fresh)
            {
                _last = await reader.ReadAsync();
                _lastRead = time.GetTimestamp();
            }
            return _last;
        }
        finally
        {
            _reading.Release();
        }
    }

    /// <summary>Makes the next reading a new one, after something was changed.</summary>
    public void Forget() => _last = null;

    public void Dispose() => _reading.Dispose();
}
