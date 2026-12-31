using DotnetBash;

namespace DotnetLinuxWeb.Accounts;

/// <summary>Checks a name and password.</summary>
public interface IAccountChecker
{
    Task<LoginResult> CheckAsync(LoginRequest request, CancellationToken cancellationToken);
}

/// <summary>Uses the accounts of the machine that the app runs on.</summary>
public sealed class SystemAccountChecker : IAccountChecker
{
    public Task<LoginResult> CheckAsync(LoginRequest request, CancellationToken cancellationToken) =>
        SystemLogin.CheckAsync(request, cancellationToken);
}

/// <summary>
/// Accepts only "dev" with the password "dev". For developing on Windows, which has no Linux accounts to check.
/// Program.cs never uses it on Linux or outside development.
/// </summary>
public sealed class DevelopmentAccountChecker : IAccountChecker
{
    public Task<LoginResult> CheckAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        bool accepted = request is { User: "dev", Password: "dev" };
        return Task.FromResult(new LoginResult(accepted, accepted ? "sample" : null, accepted ? "sample" : null));
    }
}
