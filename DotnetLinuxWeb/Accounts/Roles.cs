namespace DotnetLinuxWeb.Accounts;

public static class Roles
{
    /// <summary>Accounts that may use sudo. Put [Authorize(Roles = Roles.Admin)] on anything that changes the machine.</summary>
    public const string Admin = "Admin";

    /// <summary>The claim that holds an admin's ticket for the service helper. Stored in the encrypted cookie.</summary>
    public const string TicketClaim = "webdevkit:ticket";

    /// <summary>The claim that holds everybody's ticket, which only proves who they are. For using Claude as themselves.</summary>
    public const string UserTicketClaim = "webdevkit:user-ticket";

    // About this login and the one before it, for the menu with the user's name. Times are in seconds since 1970.
    public const string StartClaim = "webdevkit:start";
    public const string AddressClaim = "webdevkit:address";
    public const string LastTimeClaim = "webdevkit:last-time";
    public const string LastAddressClaim = "webdevkit:last-address";
    public const string WrongPasswordsClaim = "webdevkit:wrong-passwords";

    /// <summary>How long a login lasts. The same time as an admin's ticket, so that the two end together.</summary>
    public static TimeSpan Lifetime => OperatingSystem.IsLinux() ? DotnetBash.SystemLogin.Lifetime : TimeSpan.FromHours(8);
}
