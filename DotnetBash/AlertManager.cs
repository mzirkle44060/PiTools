using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <param name="On">Whether alerts are sent.</param>
/// <param name="Server">The mail server that sends them.</param>
/// <param name="User">Who to log in as there. Usually the address too.</param>
/// <param name="From">The address that they come from.</param>
/// <param name="To">Who gets them.</param>
/// <param name="Warnings">Whether to send warnings, and not only problems.</param>
/// <param name="Muted">The names of checks that nobody wants to hear about.</param>
/// <param name="Language">The code of the language that the emails are in, or null for English.</param>
public sealed partial record AlertSettings(
    bool On, string Server, int Port, string User, string From, IReadOnlyList<string> To, bool Warnings, IReadOnlyList<string> Muted,
    string? Language = null)
{
    public static readonly AlertSettings Default = new(false, "", 587, "", "", [], true, []);

    /// <summary>Returns the settings in their tidiest form, or throws <see cref="ArgumentException"/>.</summary>
    public AlertSettings Check()
    {
        string server = Server.Trim(), user = User.Trim(), from = From.Trim() == "" ? User.Trim() : From.Trim();
        var to = To.Select(t => t.Trim()).Where(t => t != "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!HostName().IsMatch(server))
            throw new ArgumentException("Enter the mail server, such as smtp.gmail.com.");
        if (Port == 465)
            throw new ArgumentException("Port 465 isn't supported. Nearly every server that has it also has port 587.");
        if (Port is < 1 or > 65535)
            throw new ArgumentException("Enter a port, usually 587.");
        if (user.Length is 0 or > 200 || user.Any(char.IsControl))
            throw new ArgumentException("Enter who to log in as. That is usually the full address.");
        if (!Address().IsMatch(from))
            throw new ArgumentException("Enter the address that the alerts come from.");
        if (to.Count is 0 or > 10 || to.FirstOrDefault(t => !Address().IsMatch(t)) is not null)
            throw new ArgumentException("Enter who gets the alerts: up to 10 email addresses, separated by commas.");
        return this with { Server = server, User = user, From = from, To = to };
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,252}\z")]
    private static partial Regex HostName();

    [GeneratedRegex(@"^[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9][A-Za-z0-9.-]{0,250}\z")]
    private static partial Regex Address();
}

/// <summary>Something wrong that was found.</summary>
/// <param name="Told">When the last email about it was sent, or null.</param>
public sealed record KnownTrouble(string Name, HealthLevel Level, string Value, DateTimeOffset Since, DateTimeOffset? Told);

/// <summary>What alerts were sent. Everybody on this machine can read it, so it has no addresses or passwords.</summary>
/// <param name="On">Whether alerts are sent.</param>
/// <param name="LastCrash">The newest restart without a normal shutdown that was looked at.</param>
/// <param name="LastSent">When the last email went out, or null.</param>
/// <param name="Problem">Why the last one couldn't be sent, or null.</param>
/// <param name="Checked">When this machine was last checked, or null.</param>
public sealed record AlertReport(
    bool On, IReadOnlyList<KnownTrouble> Troubles, DateTimeOffset LastCrash, DateTimeOffset? LastSent, string? Problem, DateTimeOffset? Checked)
{
    private const string FilePath = "/var/lib/dotnet-linux-utils-alerts/report.json";

    /// <summary>What <see cref="HealthReader"/> calls a failure of the alerts themselves.</summary>
    internal const string CheckName = "Email alerts";

    public static readonly AlertReport Empty = new(false, [], DateTimeOffset.MinValue, null, null, null);

    public static AlertReport Read()
    {
        try
        {
            return File.Exists(FilePath) && JsonSerializer.Deserialize<AlertReport>(File.ReadAllText(FilePath)) is { Troubles: not null } report
                ? report : Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    internal void Write() => RootFile.Write(FilePath, JsonSerializer.Serialize(this), everybodyReads: true);

    /// <summary>For <see cref="HealthReader"/>. Returns null if alerts are off.</summary>
    public HealthCheck? Check(DateTimeOffset now) => !On ? null
        : Problem is not null ? new HealthCheck(HealthLevel.Warning, CheckName, $"The last one couldn't be sent. {Problem}", "It is tried again every 5 minutes. See the Alerts page.")
        : Checked is { } last && now - last > TimeSpan.FromMinutes(30) && Environment.TickCount64 > 30 * 60_000
            ? new HealthCheck(HealthLevel.Warning, CheckName, $"This machine wasn't checked for {HealthReader.FormatDuration(now - last)}", "See why with: services log pi-alerts")
        : new HealthCheck(HealthLevel.Ok, CheckName, LastSent is { } sent ? $"On. The last one was {HealthReader.FormatDuration(now - sent)} ago" : "On. None was needed yet");
}

/// <param name="HasPassword">Whether a password is stored. It is never shown.</param>
/// <param name="Current">What is wrong now, muted or not.</param>
public sealed record AlertOverview(AlertSettings Settings, bool HasPassword, AlertReport Report, IReadOnlyList<HealthCheck> Current);

/// <summary>Sends an email when something goes wrong on this machine, and when it is over. Needs to run as root.</summary>
public sealed class AlertManager(ICommandRunner runner, IReadOnlyList<string> serviceNames)
{
    private const string Folder = "/etc/dotnet-linux-utils/alerts";
    private const string SettingsPath = $"{Folder}/settings.json";
    private const string PasswordPath = $"{Folder}/password";
    // Since when other Pis don't answer.
    private const string SilentPath = "/var/lib/dotnet-linux-utils-alerts/silent.json";
    private const string TimerName = "pi-alerts.timer";

    // Told from the record of starts instead, because this check stays for a day and changes with the clock.
    private const string RestartCheck = "Restarts";

    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan SilentLimit = TimeSpan.FromMinutes(4);

    // Problems that nobody solved are told again after this time.
    private static readonly TimeSpan RemindAfter = TimeSpan.FromDays(1);

    public async Task<AlertOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        var settings = ReadSettings();
        return new AlertOverview(settings, File.Exists(PasswordPath), AlertReport.Read(),
            (await CheckAsync(cancellationToken)).Where(c => c.Level != HealthLevel.Ok).ToList());
    }

    /// <summary>Saves the settings after sending a test, so that alerts that can't arrive aren't turned on.</summary>
    /// <param name="password">Empty to keep the one that is stored.</param>
    public async Task SetAsync(AlertSettings settings, string password, CancellationToken cancellationToken = default)
    {
        var before = ReadSettings();
        if (!settings.On)
        {
            await SaveAsync(before with { On = false }, cancellationToken);
            return;
        }

        settings = settings.Check() with { Muted = before.Muted };
        // Google shows its app passwords in groups, with spaces that aren't part of them.
        password = settings.Server.EndsWith("gmail.com", StringComparison.OrdinalIgnoreCase) ? password.Replace(" ", "") : password;
        if (password.Length > 500 || password.Any(char.IsControl))
            throw new ArgumentException("The password can't contain line breaks.");
        if (password == "")
        {
            // Otherwise, anybody at this page could have the stored password sent to a server of their own.
            if (!File.Exists(PasswordPath) || settings.Server != before.Server || settings.User != before.User || settings.Port != before.Port)
                throw new ArgumentException("Enter the password.");
            password = ReadPassword();
        }

        var texts = new Texts(settings.Language ?? "en");
        await SendAsync(settings, password, texts.F($"Alerts work on {Environment.MachineName}"),
            (settings.Warnings ? texts.F($"This is a test. From now on, {Environment.MachineName} sends an email here when something goes wrong, and when it is over.")
                : texts.F($"This is a test. From now on, {Environment.MachineName} sends an email here when something goes badly wrong, and when it is over."))
            + $"\n\n{texts["If the whole machine is off or has no internet, it can't send anything."]}\n\n"
            + Footer(DateTimeOffset.Now, texts, await new RemoteManager(runner).FindNameAsync(cancellationToken)), cancellationToken);
        RootFile.MakeFolder(Path.GetDirectoryName(Folder)!, everybodyReads: true);
        RootFile.Write(PasswordPath, password);
        (AlertReport.Read() with { LastSent = DateTimeOffset.Now, Problem = null }).Write();
        await SaveAsync(settings, cancellationToken);
    }

    /// <summary>Stops or starts telling about one check.</summary>
    public async Task MuteAsync(string name, bool mute, CancellationToken cancellationToken = default)
    {
        if (name.Length is 0 or > 200 || name.Any(char.IsControl))
            throw new ArgumentException("There is no such check.");
        var settings = ReadSettings();
        var muted = settings.Muted.Where(m => m != name).ToList();
        if (mute)
            muted.Add(name);
        if (muted.Count > 50)
            throw new ArgumentException("At most 50 can be muted.");
        await SaveAsync(settings with { Muted = muted }, cancellationToken);
    }

    /// <summary>Checks this machine, and sends an email if there is news. systemd runs it every 5 minutes.</summary>
    /// <param name="recheck">How long to wait before believing it. Much of it is over by itself after a moment.</param>
    /// <returns>Whether there was nothing to send, or sending it worked.</returns>
    public async Task<bool> RunAsync(TimeSpan recheck, Action<string> log, CancellationToken cancellationToken = default)
    {
        var settings = ReadSettings();
        if (!settings.On)
            return true;

        var now = DateTimeOffset.Now;
        var report = AlertReport.Read();
        var current = Wanted(await CheckAsync(cancellationToken), settings);
        if (Compare(report.Troubles, current, now) is { HasNews: true })
        {
            await Task.Delay(recheck, cancellationToken);
            var again = Wanted(await CheckAsync(cancellationToken), settings);
            // New ones have to be there both times, and old ones have to be gone both times.
            current = again.Where(c => current.Any(b => Key(b) == Key(c)) || report.Troubles.Any(t => t.Name == Key(c)))
                .Concat(current.Where(b => report.Troubles.Any(t => t.Name == Key(b)) && again.All(c => Key(c) != Key(b)))).ToList();
            now = DateTimeOffset.Now;
        }

        var news = Compare(report.Troubles, current, now);
        var crash = settings.Muted.Contains(RestartCheck) ? null : LastCrash() is { } last && last.Time != report.LastCrash ? last : null;
        if (!news.HasNews && crash is null)
        {
            (report with { On = true, Troubles = news.Known, Problem = null, Checked = now }).Write();
            return true;
        }

        var (subject, text) = Compose(news, crash, now, new Texts(settings.Language ?? "en"), await new RemoteManager(runner).FindNameAsync(cancellationToken));
        try
        {
            await SendAsync(settings, ReadPassword(), subject, text, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            // Nothing is marked as told, so it is all tried again the next time.
            log($"\"{subject}\" couldn't be sent: {ex.Message}");
            (report with { On = true, Problem = ex.Message, Checked = now }).Write();
            return false;
        }
        log($"Sent: {subject}");
        new AlertReport(true, news.Known, crash?.Time ?? report.LastCrash, now, null, now).Write();
        return true;
    }

    /// <summary>What changed since the last time.</summary>
    /// <param name="Known">What to remember, with the new ones marked as told.</param>
    internal sealed record News(
        IReadOnlyList<HealthCheck> New, IReadOnlyList<(HealthCheck Check, DateTimeOffset Since)> Reminders,
        IReadOnlyList<KnownTrouble> Over, IReadOnlyList<KnownTrouble> Known)
    {
        public bool HasNews => New.Count + Reminders.Count + Over.Count > 0;
    }

    internal static News Compare(IReadOnlyList<KnownTrouble> known, IReadOnlyList<HealthCheck> current, DateTimeOffset now)
    {
        var fresh = new List<HealthCheck>();
        var reminders = new List<(HealthCheck, DateTimeOffset)>();
        var next = new List<KnownTrouble>();
        foreach (var check in current)
        {
            var before = known.FirstOrDefault(k => k.Name == Key(check));
            // Getting worse is news too. Getting a little better isn't.
            bool isNew = before is null || check.Level > before.Level;
            bool remind = !isNew && check.Level == HealthLevel.Problem && now - before!.Told > RemindAfter;
            if (isNew)
                fresh.Add(check);
            else if (remind)
                reminders.Add((check, before!.Since));
            next.Add(new KnownTrouble(Key(check), before is null || check.Level > before.Level ? check.Level : before.Level,
                check.Value, before?.Since ?? now, isNew || remind ? now : before!.Told));
        }
        return new News(fresh, reminders, known.Where(k => current.All(c => Key(c) != k.Name)).ToList(), next);
    }

    /// <summary>Where the email comes from, and where to open the web app.</summary>
    /// <param name="remoteName">This machine's name at Tailscale, or null.</param>
    internal static string Footer(DateTimeOffset now, Texts texts, string? remoteName)
    {
        string machine = Environment.MachineName, home = WebAddress.For($"{machine.ToLowerInvariant()}.local");
        string addresses = remoteName is null ? home : $"{texts["At home"]}: {home}\n{texts["From anywhere, with Tailscale on"]}: {WebAddress.For(remoteName)}";
        return $"--\n{machine}, {now:yyyy-MM-dd HH:mm}\n{addresses}\n{texts["Change what you hear about on the Alerts page."]}\n";
    }

    /// <param name="remoteName">See <see cref="Footer"/>.</param>
    internal static (string Subject, string Text) Compose(News news, Boot? crash, DateTimeOffset now, Texts texts, string? remoteName = null)
    {
        string machine = Environment.MachineName;
        var text = new StringBuilder();
        if (crash is not null)
            text.Append($"{texts["RESTARTED WITHOUT A NORMAL SHUTDOWN"]}\n  {texts.Date(crash.Time, "ddd MMM d, HH:mm")}\n  {texts[BootRecord.CrashAdvice]}\n\n");
        foreach (var check in news.New.OrderByDescending(c => c.Level))
            Add(texts[check.Level == HealthLevel.Problem ? "PROBLEM" : "WARNING"], check, null);
        foreach (var (check, since) in news.Reminders)
            Add(texts["STILL A PROBLEM"], check, since);
        foreach (var over in news.Over)
            text.Append($"{texts["OVER"]}: {texts[over.Name]}\n  {texts.F($"It was: {texts[over.Value]}")}\n  {texts.F($"It lasted {HealthReader.FormatDuration(now - over.Since)}.")}\n\n");
        text.Append(Footer(now, texts, remoteName));

        // The most important thing first, because phones show only the start.
        string[] parts =
        [
            .. crash is null ? [] : new[] { texts["restarted without a normal shutdown"] },
            .. news.New.OrderByDescending(c => c.Level).Select(c => $"{texts[c.Level == HealthLevel.Problem ? "problem" : "warning"]}: {texts[c.Name]}"),
            .. news.Reminders.Select(r => texts.F($"still a problem: {texts[r.Check.Name]}")),
            .. news.New.Count + news.Reminders.Count == 0 && crash is null ? news.Over.Select(o => texts.F($"over: {texts[o.Name]}")) : []
        ];
        string subject = $"{machine}, {(parts.Length > 1 ? texts.F($"{parts[0]} and {parts.Length - 1} more") : parts[0])}";
        return (string.Concat(subject.Select(c => char.IsControl(c) ? ' ' : c)), text.ToString());

        void Add(string label, HealthCheck check, DateTimeOffset? since)
        {
            text.Append($"{label}: {texts[check.Name]}\n  {texts[check.Value]}\n");
            if (since is not null)
                text.Append($"  {texts.F($"For {HealthReader.FormatDuration(now - since.Value)}.")}\n");
            if (check.Advice is not null)
                text.Append($"  {texts[check.Advice]}\n");
            text.Append('\n');
        }
    }

    private async Task<IReadOnlyList<HealthCheck>> CheckAsync(CancellationToken cancellationToken) =>
        [.. await new HealthReader(runner).CheckAsync(serviceNames, cancellationToken), .. await CheckOthersAsync(cancellationToken)];

    /// <summary>Checks the other Pis on the All my Pis page, because one that is off can't send anything itself.</summary>
    private async Task<IReadOnlyList<HealthCheck>> CheckOthersAsync(CancellationToken cancellationToken)
    {
        var silentSince = File.Exists(SilentPath) ? JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(SilentPath)) ?? [] : [];
        var now = DateTimeOffset.Now;
        var checks = new List<HealthCheck>();
        var silentNow = new Dictionary<string, DateTimeOffset>();
        foreach (var (pi, report, problem) in await new PiNetwork(runner).GetOthersAsync(cancellationToken))
        {
            string name = $"Pi {pi.Name}";
            if (report is null)
            {
                silentNow[pi.Id] = silentSince.TryGetValue(pi.Id, out var since) ? since : now;
                // Nobody knows whether what was wrong there is over.
                checks.AddRange(AlertReport.Read().Troubles.Where(t => t.Name.StartsWith($"{name}, ")).Select(t => new HealthCheck(t.Level, t.Name, t.Value)));
                // A normal restart takes a minute or two.
                if (now - silentNow[pi.Id] > SilentLimit)
                    checks.Add(new HealthCheck(HealthLevel.Problem, name, problem!, $"It was last at {pi.Address}. Check its power and network."));
            }
            else if (!report.AlertsOn)
            {
                // It doesn't tell anybody itself.
                checks.AddRange(report.Checks.Where(c => c.Level != HealthLevel.Ok).Select(c => c with { Name = $"{name}, {c.Name}" }));
            }
        }
        if (silentNow.Count > 0 || silentSince.Count > 0)
            RootFile.Write(SilentPath, JsonSerializer.Serialize(silentNow), everybodyReads: true);
        return checks;
    }

    private static IReadOnlyList<HealthCheck> Wanted(IReadOnlyList<HealthCheck> checks, AlertSettings settings) =>
        checks.Where(c => c.Level >= (settings.Warnings ? HealthLevel.Warning : HealthLevel.Problem)
            && c.Name is not (RestartCheck or AlertReport.CheckName) && !settings.Muted.Contains(c.Name)).ToList();

    // Another service that fails is news, although they share one line.
    private static string Key(HealthCheck check) => check.Name == HealthReader.OtherServices ? $"{check.Name}: {check.Value}" : check.Name;

    private static async Task SendAsync(AlertSettings settings, string password, string subject, string text, CancellationToken cancellationToken)
    {
        using var message = new MailMessage
        {
            From = new MailAddress(settings.From, Environment.MachineName), Subject = subject, Body = text,
            SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8
        };
        foreach (string to in settings.To)
            message.To.Add(to);
        // Turns encryption on before the password is sent, and fails if the server can't do that.
        using var client = new SmtpClient(settings.Server, settings.Port)
        {
            EnableSsl = true, UseDefaultCredentials = false, Credentials = new NetworkCredential(settings.User, password)
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(SendTimeout);
        try
        {
            await client.SendMailAsync(message, stop.Token);
        }
        catch (Exception ex) when (ex is SmtpException or IOException or AuthenticationException or FormatException
            or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException(Explain(ex, settings));
        }
    }

    private static string Explain(Exception ex, AlertSettings settings)
    {
        for (var inner = ex; inner is not null; inner = inner.InnerException)
        {
            if (inner is SocketException socket)
                return socket.SocketErrorCode is SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData
                    ? $"{settings.Server} wasn't found. Check its name, and that this machine has internet."
                    : $"{settings.Server} doesn't answer on port {settings.Port}.";
            if (inner is AuthenticationException)
                return $"{settings.Server} has no valid certificate, so the password wasn't sent.";
        }
        if (ex is OperationCanceledException)
            return $"{settings.Server} took too long to answer.";
        if (ex.Message.Contains("secure connection", StringComparison.OrdinalIgnoreCase) && ex.Message.Contains("not support", StringComparison.OrdinalIgnoreCase))
            return $"{settings.Server} doesn't offer encryption on port {settings.Port}, so the password wasn't sent.";
        // .NET goes on after a refused password, and then only reports that it isn't logged in.
        if (ex.Message.Contains("5.7.") || ex.Message.Contains("535") || ex.Message.Contains("uthentica"))
            return settings.Server.EndsWith("outlook.com", StringComparison.OrdinalIgnoreCase) || settings.Server.EndsWith("office365.com", StringComparison.OrdinalIgnoreCase)
                ? "Microsoft didn't accept the password. For most accounts, it doesn't accept passwords from programs any more. Send the alerts from another account, such as Gmail. They can still go to this address."
                : "The server didn't accept the user or password. Most need an app password instead of your usual one.";
        // What it says itself is often only "Failure sending mail".
        var cause = ex.GetBaseException();
        return cause == ex ? ex.Message : $"{ex.Message.TrimEnd('.')}: {cause.Message}";
    }

    /// <summary>Stores the settings, and turns the timer on or off.</summary>
    private async Task SaveAsync(AlertSettings settings, CancellationToken cancellationToken)
    {
        RootFile.MakeFolder(Path.GetDirectoryName(Folder)!, everybodyReads: true);
        RootFile.Write(SettingsPath, JsonSerializer.Serialize(settings));
        var report = AlertReport.Read();
        if (settings.On && !report.On)
            // Starts afresh, without what happened while it was off.
            report = report with { Troubles = [], LastCrash = LastCrash()?.Time ?? DateTimeOffset.MinValue, Checked = DateTimeOffset.Now };
        (report with { On = settings.On, Problem = settings.On ? report.Problem : null }).Write();
        (await runner.RunAsync("systemctl", [settings.On ? "enable" : "disable", "--now", TimerName], cancellationToken: cancellationToken))
            .EnsureSuccess("Turning the alerts on or off");
    }

    // Compared by its own time and not with the clock, which can be behind after a power cut.
    private static Boot? LastCrash() => BootRecord.Read().LastOrDefault(b => b.Clean == false);

    private static AlertSettings ReadSettings() =>
        File.Exists(SettingsPath) ? JsonSerializer.Deserialize<AlertSettings>(File.ReadAllText(SettingsPath)) ?? AlertSettings.Default : AlertSettings.Default;

    private static string ReadPassword() =>
        File.Exists(PasswordPath) ? File.ReadAllText(PasswordPath) : throw new InvalidOperationException("The password is missing. Enter it on the Alerts page.");
}
