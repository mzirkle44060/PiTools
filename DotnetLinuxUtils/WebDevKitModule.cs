using DotnetBash;

public static class WebDevKitModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        var webDevKit = new WebDevKitManager(new BashExecutor());
        switch (args)
        {
            case []:
                return await ShowStatusAsync(webDevKit);

            case ["on"]:
                ConsoleBuffer.WriteBufferLine("Starting WebDevKit...");
                await webDevKit.TurnOnAsync();
                return await ShowStatusAsync(webDevKit);

            case ["off"]:
                await webDevKit.TurnOffAsync();
                ConsoleBuffer.WriteBufferLine("WebDevKit is off, and stays off after a restart.");
                return 0;

            case ["ports", ("standard" or "default") and var which]:
                string? note = await webDevKit.SetStandardPortsAsync(which == "standard", soon: false);
                if (note is not null)
                    ConsoleBuffer.WriteBufferLine(note);
                return await ShowStatusAsync(webDevKit);

            case ["cert"]:
                string address = WebCertificate.LocalAddresses().FirstOrDefault()?.ToString() ?? Environment.MachineName;
                ConsoleBuffer.WriteBufferLine("Your browser can't know this machine's certificate until you tell it to trust it.");
                ConsoleBuffer.WriteBufferLine("On a Windows PC, run this once in PowerShell, then restart the browser:");
                ConsoleBuffer.WriteBufferLine($"  scp {Environment.UserName}@{address}:{WebDevKitManager.CertificatePath} webdevkit.crt");
                ConsoleBuffer.WriteBufferLine(@"  Import-Certificate -FilePath webdevkit.crt -CertStoreLocation Cert:\CurrentUser\Root");
                return File.Exists(WebDevKitManager.CertificatePath) ? 0 : 1;

            default:
                ConsoleBuffer.WriteBufferLine("WebDevKit Usage:");
                ConsoleBuffer.WriteBufferLine("webdevkit: Show whether the web app is running, and where to open it");
                ConsoleBuffer.WriteBufferLine("webdevkit on: Start it, now and after every restart");
                ConsoleBuffer.WriteBufferLine("webdevkit off: Stop it");
                ConsoleBuffer.WriteBufferLine("webdevkit ports standard: Also use the usual ports of websites, so that its address needs no number");
                ConsoleBuffer.WriteBufferLine("webdevkit ports default: Only use its own port, 5443");
                ConsoleBuffer.WriteBufferLine("webdevkit cert: Show how to stop the browser's certificate warning");
                ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
                ConsoleBuffer.WriteBufferLine("Its log: services log webdevkit");
                return args is ["--help"] ? 0 : 1;
        }
    }

    private static async Task<int> ShowStatusAsync(WebDevKitManager webDevKit)
    {
        var status = await webDevKit.GetStatusAsync();
        Console.Write("WebDevKit: ");
        if (!status.On)
        {
            ConsoleBuffer.WriteBufferColored($"off{Environment.NewLine}", ConsoleColor.DarkGray);
            return 0;
        }
        if (!status.Answering)
        {
            ConsoleBuffer.WriteBufferColored($"on, but not answering{Environment.NewLine}", ConsoleColor.Red);
            ConsoleBuffer.WriteBufferLine("See why with: services log webdevkit");
            return 1;
        }

        ConsoleBuffer.WriteBufferColored($"on{Environment.NewLine}", ConsoleColor.Green);
        ConsoleBuffer.WriteBufferLine("Open it at:");
        foreach (string address in status.Addresses)
            ConsoleBuffer.WriteBufferLine($"  {address}");
        if (status.FromAnywhere is not null)
            ConsoleBuffer.WriteBufferLine($"From anywhere, with Tailscale on:{Environment.NewLine}  {status.FromAnywhere}");
        if (WebAddress.StandardWanted && !WebAddress.StandardWorks)
            ConsoleBuffer.WriteBufferLine("It should use the usual web ports too, but another program has port 443. See which with: sudo security");
        ConsoleBuffer.WriteBufferLine("Log in with your name and password on this machine.");
        ConsoleBuffer.WriteBufferLine("If your browser warns about the certificate, see: webdevkit cert");
        return 0;
    }
}
