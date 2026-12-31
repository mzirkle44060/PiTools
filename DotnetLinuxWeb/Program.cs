using System.Globalization;
using DotnetBash;
using DotnetLinuxWeb.Accounts;
using DotnetLinuxWeb.Components;
using DotnetLinuxWeb.Machine;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;

var builder = WebApplication.CreateBuilder(args);

// systemd sets this when the app runs as the WebDevKit service. See Packaging/webdevkit.service.
string? stateFolder = Environment.GetEnvironmentVariable("STATE_DIRECTORY");
if (stateFolder is not null && OperatingSystem.IsLinux())
{
    var certificate = WebCertificate.LoadOrCreate(stateFolder);
    // Not if another program, such as a container, was faster. The app then still works on its own port.
    bool standard = WebAddress.StandardWanted && IsFree(WebAddress.StandardHttpsPort);
    WebAddress.Report(stateFolder, standard);
    builder.WebHost.ConfigureKestrel(options =>
    {
        if (standard)
            options.ListenAnyIP(WebAddress.StandardHttpsPort, listen => listen.UseHttps(certificate));
        if (standard && IsFree(WebAddress.StandardHttpPort))
            options.ListenAnyIP(WebAddress.StandardHttpPort);
        options.ListenAnyIP(WebDevKitManager.HttpPort);
        options.ListenAnyIP(WebDevKitManager.HttpsPort, listen => listen.UseHttps(certificate));
    });
    builder.Services.AddHttpsRedirection(options => options.HttpsPort = standard ? WebAddress.StandardHttpsPort : WebDevKitManager.HttpsPort);
}

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "webdevkit";
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.LoginPath = "/login";
        options.AccessDeniedPath = "/login";
        // Not extended by use.
        options.ExpireTimeSpan = Roles.Lifetime;
        options.SlidingExpiration = false;
    });
// Every page needs a login unless it says [AllowAnonymous].
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LoginGuard>();
builder.Services.AddSingleton(services => new SignInLog(stateFolder, TimeProvider.System, services.GetRequiredService<ILogger<SignInLog>>()));
builder.Services.AddSingleton<Texts>();

// The settings that the command line utilities use too, one folder up in the package.
builder.Configuration.AddJsonFile(
    Path.Combine(AppContext.BaseDirectory, "..", "configuration.json"), optional: true, reloadOnChange: true);

builder.Services.AddSingleton<ClaudeChats>();
builder.Services.AddHostedService(services => services.GetRequiredService<ClaudeChats>());
builder.Services.AddScoped<ClaudeDesk>();
builder.Services.AddSingleton<MachineMonitor>();
builder.Services.AddSingleton(services => new Appearance(stateFolder, services.GetRequiredService<ILogger<Appearance>>()));
if (builder.Environment.IsDevelopment() && !OperatingSystem.IsLinux())
{
    builder.Services.AddSingleton<IAccountChecker, DevelopmentAccountChecker>();
    builder.Services.AddSingleton<IMachineReader, SampleMachineReader>();
    builder.Services.AddSingleton<IServiceControl, SampleServiceControl>();
    builder.Services.AddSingleton<ILogControl, SampleLogControl>();
    builder.Services.AddSingleton<INetworkControl, SampleNetworkControl>();
    builder.Services.AddSingleton<IBackupControl, SampleBackupControl>();
    builder.Services.AddSingleton<IClaudeControl, SampleClaudeControl>();
    builder.Services.AddSingleton(SampleHistory.Make());
}
else
{
    builder.Services.AddSingleton<IAccountChecker, SystemAccountChecker>();
    builder.Services.AddSingleton<ICommandRunner, BashExecutor>();
    builder.Services.AddSingleton<IMachineReader, SystemMachineReader>();
    builder.Services.AddSingleton<IServiceControl, SystemServiceControl>();
    builder.Services.AddSingleton<ILogControl, SystemLogControl>();
    builder.Services.AddSingleton<INetworkControl, SystemNetworkControl>();
    builder.Services.AddSingleton<IBackupControl, SystemBackupControl>();
    builder.Services.AddSingleton<IClaudeControl, SystemClaudeControl>();
    builder.Services.AddSingleton(new HistoryStore(stateFolder is null
        ? Path.Combine(Path.GetTempPath(), "webdevkit-history") : Path.Combine(stateFolder, "history")));
    builder.Services.AddHostedService<HistoryRecorder>();
}

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

// Pages that stay connected keep the language that they were opened with.
app.Use(async (context, next) =>
{
    var language = Texts.Find(context.Request.Cookies[WebTexts.Cookie]) ?? Texts.Choose(context.Request.Headers.AcceptLanguage);
    CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language.Code);
    await next(context);
});

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets().AllowAnonymous();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// What people install on their devices so that they only trust the router's own Wi-Fi network. Holds no secrets.
app.MapGet("/router/certificate", IResult () => File.Exists(RouterManager.CertificatePath)
    ? TypedResults.PhysicalFile(RouterManager.CertificatePath, "application/x-x509-ca-cert", "router-ca.crt")
    : TypedResults.NotFound());

// Answers other Pis that have this one's code. See PiNetwork.
app.MapGet(PiNetwork.Path, async Task<IResult> (HttpContext context, MachineMonitor monitor) =>
{
    var answer = await PiNetwork.AnswerAsync(context.Request.Headers[PiNetwork.NonceHeader], context.Request.Headers[PiNetwork.ProofHeader], async () =>
    {
        var snapshot = await monitor.GetAsync();
        return new PiReport(Environment.MachineName, typeof(PiNetwork).Assembly.GetName().Version?.ToString(3) ?? "", snapshot.Uptime,
            AlertReport.Read().On, [.. snapshot.Checks, .. snapshot.Services.Select(HealthReader.CheckService)]);
    });
    if (answer is not var (body, proof))
        return TypedResults.StatusCode(StatusCodes.Status403Forbidden);
    context.Response.Headers[PiNetwork.ProofHeader] = proof;
    return TypedResults.Text(body, "application/json");
}).AllowAnonymous().DisableHttpMetrics();

app.MapGet("/language", (HttpContext context, string? to, string? back) =>
{
    if (Texts.Find(to) is { } language)
        context.Response.Cookies.Append(WebTexts.Cookie, language.Code, new()
        {
            MaxAge = TimeSpan.FromDays(400), HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, IsEssential = true
        });
    return TypedResults.LocalRedirect(WebTexts.IsLocal(back) ? back! : "/");
}).AllowAnonymous();

// All values behind the graphs, for a spreadsheet.
app.MapGet("/history.csv", IResult (HistoryStore history, int? days) =>
{
    var minutes = history.Read(DateTimeOffset.Now.AddDays(-Math.Clamp(days ?? 1, 1, (int)HistoryStore.Kept.TotalDays)));
    var lines = minutes.Select(m => $"{m.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss}{HistoryStore.Format(m)[HistoryStore.Format(m).IndexOf(',')..]}");
    return TypedResults.Text(string.Join("\r\n",
        lines.Prepend("Time,Temperature (C),Processor (%),Memory (%),Input voltage (V),Disk (%),Fan (rpm),Received (B/s),Sent (B/s)")), "text/csv");
});

// What the Logs page shows, as a text file.
app.MapGet("/logs.txt", async Task<IResult> (HttpContext context, ILogControl logs) =>
{
    var query = LogFilter.Parse($"{context.Request.QueryString}").ToQuery(LogQuery.MaxLimit);
    string ticket = context.User.FindFirst(Roles.TicketClaim)?.Value ?? "";
    LogReply reply;
    try
    {
        reply = await logs.AskAsync(new LogRequest(ticket, LogAction.Read, query), context.RequestAborted);
    }
    catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
    {
        return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
    if (reply.Result is not { } result)
        return TypedResults.Text(reply.Problem, statusCode: StatusCodes.Status400BadRequest);
    string Line(LogEntry e) => $"{e.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff} {e.Kind.ToString().ToUpperInvariant(),-7} {e.Program}{(e.Process is { } id ? $"[{id}]" : "")}: {e.Message.Replace("\n", "\n    ")}";
    return TypedResults.Text(string.Concat(query.Grouped
        ? result.Groups.Select(g => $"{g.Count,7} x {Line(g.Last)}\n") : result.Entries.Select(e => Line(e) + "\n")), "text/plain", System.Text.Encoding.UTF8);
}).RequireAuthorization(policy => policy.RequireRole(Roles.Admin));

// The token proves that the request comes from this app's own button, so that other sites can't log people out.
app.MapPost("/logout", async Task<IResult> (HttpContext context, IAntiforgery antiforgery) =>
    await antiforgery.IsRequestValidAsync(context)
        ? TypedResults.SignOut(new() { RedirectUri = "/login" }, [CookieAuthenticationDefaults.AuthenticationScheme])
        : TypedResults.BadRequest());

app.Run();

static bool IsFree(int port)
{
    using var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
    try
    {
        socket.Bind(new System.Net.IPEndPoint(
            // IPv6 can be turned off on a machine.
            socket.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? System.Net.IPAddress.IPv6Any : System.Net.IPAddress.Any, port));
        socket.Listen();
        return true;
    }
    catch (System.Net.Sockets.SocketException)
    {
        return false;
    }
}
