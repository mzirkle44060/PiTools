namespace DotnetLinuxWeb.Accounts;

public static class Roles
{
    /// <summary>Accounts that may use sudo. Put [Authorize(Roles = Roles.Admin)] on anything that changes the machine.</summary>
    public const string Admin = "Admin";

    /// <summary>The claim that holds an admin's ticket for the service helper. Stored in the encrypted cookie.</summary>
    public const string TicketClaim = "webdevkit:ticket";
}
