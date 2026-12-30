using DotnetBash;

namespace DotnetLinuxWeb.Machine;

/// <summary>Reads the logs of services and restarts them, for admins.</summary>
public interface IServiceControl
{
    Task<ServiceReply> AskAsync(ServiceRequest request, CancellationToken cancellationToken);
}

public sealed class SystemServiceControl : IServiceControl
{
    public Task<ServiceReply> AskAsync(ServiceRequest request, CancellationToken cancellationToken) =>
        ServiceHelper.AskAsync(request, cancellationToken);
}

/// <summary>Made-up answers, for developing on Windows. Program.cs never uses it on Linux or outside development.</summary>
public sealed class SampleServiceControl : IServiceControl
{
    public async Task<ServiceReply> AskAsync(ServiceRequest request, CancellationToken cancellationToken)
    {
        if (request.Action == ServiceAction.Restart)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            return new ServiceReply(true, "");
        }
        return new ServiceReply(true, string.Join('\n',
            Enumerable.Range(1, 60).Select(i => $"Dec 29 16:{i % 60:00}:00 sample {request.Service}[123]: Sample log line {i}")));
    }
}
