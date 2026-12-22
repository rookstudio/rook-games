using System.Globalization;
using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.Launching;
using Re.Eco.SS14;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.SS14;

/// <summary>Turns SS14 facts and requests into the shared product result shape. The flat fields
/// stay the plain-text truth; typed payloads carry the same facts to a machine surface.</summary>
internal sealed class SS14Operations(
    SS14Game game,
    SS14Launch launch,
    ILaunchWorkflow? launchWorkflow,
    bool machineReadable = false,
    IProgress<GameProgress>? progress = null,
    SS14LauncherJournal? journal = null,
    IGameLaunchGate? launchGate = null,
    IAccountLaunchWorkflow? accountLaunchWorkflow = null) : ISS14Operations
{
    private readonly IProgress<SS14Progress>? _progress =
        progress is null ? null : new ProgressAdapter(progress, machineReadable);

    public async Task<ProductCommandResult> ExecuteAsync(
        string operation, object input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("ss14.status", SS14StatusInput) => await StatusAsync(ct),
                ("ss14.servers", SS14ServersInput value) => await ServersAsync(value, ct),
                ("ss14.server", SS14ServerInput value) => await ServerAsync(value, ct),
                ("ss14.hub.list", SS14HubListInput) => await HubListAsync(ct),
                ("ss14.hub.add", SS14HubAddInput value) => await HubAddAsync(value, ct),
                ("ss14.hub.remove", SS14HubRemoveInput value) => await HubRemoveAsync(value, ct),
                ("ss14.favorite.add", SS14FavoriteAddInput value) => await FavoriteAddAsync(value, ct),
                ("ss14.favorite.remove", SS14FavoriteRemoveInput value) =>
                    await FavoriteRemoveAsync(value, ct),
                ("ss14.favorite.list", SS14FavoriteListInput) => await FavoriteListAsync(ct),
                ("ss14.history", SS14HistoryInput value) => await HistoryAsync(value, ct),
                ("ss14.history.clear", SS14HistoryClearInput value) =>
                    await HistoryClearAsync(value, ct),
                ("ss14.account.list", SS14AccountListInput) => await AccountListAsync(ct),
                ("ss14.account.add", SS14AccountAddInput value) =>
                    await AccountAddAsync(value, context, ct),
                ("ss14.account.use", SS14AccountUseInput value) => await AccountUseAsync(value, ct),
                ("ss14.account.refresh", SS14AccountRefreshInput value) =>
                    await AccountRefreshAsync(value, ct),
                ("ss14.account.remove", SS14AccountRemoveInput value) =>
                    await AccountRemoveAsync(value, ct),
                ("ss14.engine.list", SS14EngineListInput) => await EngineListAsync(ct),
                ("ss14.engine.install", SS14EngineInstallInput value) =>
                    await EngineInstallAsync(value, ct),
                ("ss14.engine.remove", SS14EngineRemoveInput value) =>
                    await EngineRemoveAsync(value, ct),
                ("ss14.content.list", SS14ContentListInput) => await ContentListAsync(ct),
                ("ss14.content.verify", SS14ContentVerifyInput value) =>
                    await ContentVerifyAsync(value, ct),
                ("ss14.content.clean", SS14ContentCleanInput value) =>
                    await ContentCleanAsync(value, ct),
                ("ss14.storage", SS14StorageInput) => await StorageAsync(ct),
                ("ss14.play", SS14PlayInput value) => await PlayAsync(value, ct),
                ("ss14.bundle", SS14BundleInput value) => await BundleAsync(value, ct),
                ("ss14.redial", SS14RedialInput value) => await RedialAsync(value, ct),
                ("ss14.client", SS14ClientInput) => await ClientAsync(ct),
                ("ss14.sessions", SS14SessionsInput) => await SessionsAsync(ct),
                ("ss14.stop", SS14StopInput value) => await StopAsync(value, ct),
                ("ss14.logs", SS14LogsInput value) => await LogsAsync(value, ct),
                ("ss14.repair", SS14RepairInput value) => await RepairAsync(value, ct),
                ("ss14.doctor", SS14DoctorInput) => await DoctorAsync(ct),
                ("ss14.settings", SS14SettingsInput value) => await SettingsAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"SS14 operation '{operation}' is not available in this build."),
            };
        }
        catch (SS14Exception exception)
        {
            journal?.Append(exception.Code, exception.Message, exception.Next);
            return ProductCommandResult.Failed(new ProductError(
                exception.Code, exception.Message, exception.Next));
        }
        catch (AccountProviderException exception)
        {
            journal?.Append("ss14.account." + exception.Code, exception.Message);
            return ProductCommandResult.Failed(new ProductError(
                "ss14.account." + exception.Code, exception.Message));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            journal?.Append("ss14.operation-failed", exception.Message);
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> StatusAsync(CancellationToken ct)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var engines = status.Engines.Select(SS14PayloadMap.Engine).ToArray();
        var content = status.Versions.Select(SS14PayloadMap.Content).ToArray();
        var favorites = status.State.Favorites.Select(SS14PayloadMap.Favorite).ToArray();
        var fields = new List<ResultField>
        {
            new("Engines", engines.Length.ToString(CultureInfo.InvariantCulture)),
            new("Content versions", content.Length.ToString(CultureInfo.InvariantCulture)),
            new("Favorites", favorites.Length.ToString(CultureInfo.InvariantCulture)),
            new("History", status.State.History.Count.ToString(CultureInfo.InvariantCulture)),
            new("Server", status.State.LastServerAddress ?? "none"),
            new("Account", status.Account is null ? "none" : status.Account.Username),
            new("Running", status.Running ? "yes" : "no"),
            new("Next", status.Next),
        };
        var payload = new SS14StatusView(
            engines,
            content,
            favorites,
            status.State.History.Count,
            status.State.LastServerAddress,
            status.Account?.Id,
            status.Account?.Username,
            status.AccountsAvailable,
            status.Running,
            status.Next);
        return new ProductCommandResult(true, fields, payload);
    }

    private async Task<ProductCommandResult> ServersAsync(
        SS14ServersInput input, CancellationToken ct)
    {
        var filter = new SS14ServerFilter
        {
            HubId = input.Hub,
            Search = input.Search,
            Tag = input.Tag,
            Region = input.Region,
            Language = input.Language,
            RolePlay = input.RolePlay,
            MinimumPlayers = input.MinimumPlayers,
            FavoritesOnly = input.Favorites,
            HistoryOnly = input.History,
            Sort = input.Sort,
            Limit = input.Limit,
        };
        var result = await game.ListServersAsync(
            filter, input.Refresh, input.Offline, ct).ConfigureAwait(false);
        var rows = result.Servers.Select(SS14PayloadMap.Server).ToArray();
        var fields = new List<ResultField>
        {
            new("Servers", rows.Length.ToString(CultureInfo.InvariantCulture)),
            new("Sort", filter.Sort),
        };
        foreach (var warning in result.Warnings)
            fields.Add(new ResultField("Warning", warning));
        foreach (var server in result.Servers)
        {
            fields.Add(new ResultField(
                "Server",
                $"{server.Name} — {server.PlayerText} — {server.Address}"
                + (server.Favorite ? " ★" : string.Empty)));
        }
        return new ProductCommandResult(
            true, fields, new SS14ServerList(rows, result.Warnings));
    }

    private async Task<ProductCommandResult> ServerAsync(
        SS14ServerInput input, CancellationToken ct)
    {
        var info = await game.ResolveServerAsync(input.Address, input.Hub, ct)
            .ConfigureAwait(false);
        var detail = ToDetail(info);
        var fields = new List<ResultField>
        {
            new("Server", detail.Name),
            new("Address", detail.Address),
            new("Players", detail.SoftMaxPlayers > 0
                ? $"{detail.Players}/{detail.SoftMaxPlayers}"
                : detail.Players.ToString(CultureInfo.InvariantCulture)),
            new("Auth", detail.AuthMode),
            new("Engine", detail.EngineVersion ?? "unknown"),
            new("Fork", detail.ForkId ?? "unknown"),
            new("Content", detail.GameVersion ?? "unknown"),
            new("Tags", detail.Tags.Count == 0 ? "none" : string.Join(", ", detail.Tags)),
            new("Privacy policy", detail.PrivacyPolicyIdentifier is null
                ? "none"
                : $"{detail.PrivacyPolicyIdentifier} {detail.PrivacyPolicyVersion}"),
            new("Description", detail.Description),
        };
        return new ProductCommandResult(true, fields, detail);
    }

    private async Task<ProductCommandResult> HubListAsync(CancellationToken ct)
    {
        var hubs = await game.HubListAsync(ct).ConfigureAwait(false);
        var rows = hubs.Select(ToRow).ToArray();
        return new ProductCommandResult(
            true,
            [.. rows.Select(hub => new ResultField(
                "Hub", $"{hub.Name} ({hub.Id}) — {hub.Url}" + (hub.Official ? " · official" : string.Empty)))],
            new SS14HubList(rows));
    }

    private async Task<ProductCommandResult> HubAddAsync(
        SS14HubAddInput input, CancellationToken ct)
    {
        var hub = await game.State.AddHubAsync(input.Name, input.Url, ct).ConfigureAwait(false);
        var row = ToRow(hub);
        return new ProductCommandResult(
            true,
            [new ResultField("Hub", row.Id), new ResultField("URL", row.Url)],
            row);
    }

    private async Task<ProductCommandResult> HubRemoveAsync(
        SS14HubRemoveInput input, CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                "ss14.confirm-required", "Pass --yes to remove a hub.");
        var removed = await game.State.RemoveHubAsync(input.Hub, ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [new ResultField("Hub", input.Hub), new ResultField("Removed", removed ? "yes" : "no")],
            new SS14HubRemoval(input.Hub, removed));
    }

    private async Task<ProductCommandResult> FavoriteAddAsync(
        SS14FavoriteAddInput input, CancellationToken ct)
    {
        var favorite = await game.State.AddFavoriteAsync(input.Address, input.Name, ct)
            .ConfigureAwait(false);
        var row = SS14PayloadMap.Favorite(favorite);
        return new ProductCommandResult(
            true,
            [new ResultField("Favorite", row.Address), new ResultField("Name", row.Name)],
            row);
    }

    private async Task<ProductCommandResult> FavoriteRemoveAsync(
        SS14FavoriteRemoveInput input, CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                "ss14.confirm-required", "Pass --yes to remove a favorite.");
        var removed = await game.State.RemoveFavoriteAsync(input.Address, ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [new ResultField("Favorite", input.Address),
                new ResultField("Removed", removed ? "yes" : "no")],
            new SS14FavoriteRemoval(input.Address, removed));
    }

    private async Task<ProductCommandResult> FavoriteListAsync(CancellationToken ct)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var rows = document.Favorites.Select(SS14PayloadMap.Favorite).ToArray();
        return new ProductCommandResult(
            true,
            rows.Length == 0
                ? [new ResultField("Favorites", "none")]
                : [.. rows.Select(row => new ResultField(
                    "Favorite", $"{row.Name ?? "unnamed"} — {row.Address}"))],
            new SS14FavoriteList(rows));
    }

    private async Task<ProductCommandResult> HistoryAsync(
        SS14HistoryInput input, CancellationToken ct)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var limit = input.Limit is { } value && value >= 0 ? value : document.History.Count;
        var rows = document.History.Take(limit).Select(entry => new SS14HistoryRow(
            entry.Address, entry.Name, entry.LastConnectedAt, entry.Connections)).ToArray();
        return new ProductCommandResult(
            true,
            rows.Length == 0
                ? [new ResultField("History", "empty")]
                : [.. rows.Select(row => new ResultField(
                    "History", $"{row.Name ?? "unnamed"} — {row.Address}"))],
            new SS14HistoryList(rows));
    }

    private async Task<ProductCommandResult> HistoryClearAsync(
        SS14HistoryClearInput input, CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                "ss14.confirm-required", "Pass --yes to clear history.");
        var removed = await game.State.ClearHistoryAsync(ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [new ResultField("Removed", removed.ToString(CultureInfo.InvariantCulture))],
            new SS14HistoryCleared(removed));
    }

    private async Task<ProductCommandResult> AccountListAsync(CancellationToken ct)
    {
        if (game.Accounts is null)
            return AccountsUnavailable();
        var accounts = await game.Accounts.ListAsync(ct).ConfigureAwait(false);
        var selected = (await game.Accounts.SelectedAsync(ct).ConfigureAwait(false))?.Id;
        var rows = accounts.Select(account => SS14PayloadMap.Account(
            account, string.Equals(account.Id, selected, StringComparison.Ordinal))).ToArray();
        return new ProductCommandResult(
            true,
            rows.Length == 0
                ? [new ResultField("Accounts", "none"),
                    new ResultField("Next", "rl ss14 account add --username NAME")]
                : [.. rows.Select(row => new ResultField(
                    "Account", $"{row.Username} ({row.Id})" + (row.Selected ? " (selected)" : string.Empty)))],
            new SS14AccountList(rows, selected));
    }

    private async Task<ProductCommandResult> AccountAddAsync(
        SS14AccountAddInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        if (game.Accounts is null || !game.Accounts.CanSignIn)
            return AccountsUnavailable();
        if (!context.CanPrompt)
        {
            return ProductCommandResult.Failed(new ProductError(
                "ss14.interactive-required",
                "SS14 sign-in needs an interactive password prompt.",
                "rl account login ss14"));
        }
        var password = await context.Prompt.AskSecretAsync(
            $"SS14 password for {input.Username}:", null, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(password))
        {
            return ProductCommandResult.Refusal(
                "ss14.password-required",
                "An SS14 password is required.");
        }
        Account account;
        try
        {
            account = await game.Accounts.SignInAsync(
                input.Username, password, input.Tfa, ct).ConfigureAwait(false);
        }
        catch (SS14Exception exception)
            when (exception.Code == "ss14.auth-tfa-required"
                && string.IsNullOrWhiteSpace(input.Tfa))
        {
            var code = await context.Prompt.AskSecretAsync(
                "SS14 two-factor code",
                null,
                ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(code))
            {
                return ProductCommandResult.Refusal(
                    "ss14.tfa-required",
                    "Two-factor authentication is required; a current code is needed.");
            }
            account = await game.Accounts.SignInAsync(
                input.Username, password, code, ct).ConfigureAwait(false);
        }
        var row = SS14PayloadMap.Account(account, selected: true);
        return new ProductCommandResult(
            true,
            [new ResultField("Account", row.Id), new ResultField("Username", row.Username),
                new ResultField("User id", row.UserId)],
            row);
    }

    private async Task<ProductCommandResult> AccountUseAsync(
        SS14AccountUseInput input, CancellationToken ct)
    {
        if (game.Accounts is null)
            return AccountsUnavailable();
        var account = await game.Accounts.SelectAsync(input.Account, ct).ConfigureAwait(false);
        var row = SS14PayloadMap.Account(account, selected: true);
        return new ProductCommandResult(
            true,
            [new ResultField("Selected", row.Id), new ResultField("Username", row.Username)],
            row);
    }

    private async Task<ProductCommandResult> AccountRefreshAsync(
        SS14AccountRefreshInput input, CancellationToken ct)
    {
        if (game.Accounts is null)
            return AccountsUnavailable();
        var account = await game.Accounts.RefreshAsync(input.Account, ct).ConfigureAwait(false);
        var selected = (await game.Accounts.SelectedAsync(ct).ConfigureAwait(false))?.Id;
        var row = SS14PayloadMap.Account(
            account, string.Equals(account.Id, selected, StringComparison.Ordinal));
        return new ProductCommandResult(
            true,
            [new ResultField("Account", row.Id),
                new ResultField("Expires", row.ExpiresAt?.ToString("O") ?? "unknown")],
            row);
    }

    private async Task<ProductCommandResult> AccountRemoveAsync(
        SS14AccountRemoveInput input, CancellationToken ct)
    {
        if (game.Accounts is null)
            return AccountsUnavailable();
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                "ss14.confirm-required", "Pass --yes to remove an account.");
        var account = await game.Accounts.ResolveAsync(input.Account, ct).ConfigureAwait(false);
        var removed = await game.Accounts.SignOutAsync(account.Id, ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [new ResultField("Account", account.Id), new ResultField("Removed", "yes")],
            new SS14AccountRemoval(account.Id, removed));
    }

    private Task<ProductCommandResult> EngineListAsync(CancellationToken ct)
    {
        var rows = game.Engines.ListInstalled().Select(SS14PayloadMap.Engine).ToArray();
        return Task.FromResult(new ProductCommandResult(
            true,
            rows.Length == 0
                ? [new ResultField("Engines", "none")]
                : [.. rows.Select(row => new ResultField(
                    "Engine", $"{row.Version} — {row.Bytes} bytes"
                    + (row.Present ? string.Empty : " (missing)")))],
            new SS14EngineList(rows)));
    }

    private async Task<ProductCommandResult> EngineInstallAsync(
        SS14EngineInstallInput input, CancellationToken ct)
    {
        var engine = await game.Engines.EnsureEngineAsync(
            input.Version, input.AllowDownload, _progress, ct: ct).ConfigureAwait(false);
        var modules = string.IsNullOrWhiteSpace(input.Module)
            ? []
            : input.Module.Split(
                [',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var resolved = new List<string>();
        if (modules.Length > 0)
        {
            var installed = await game.Engines.EnsureModulesAsync(
                engine.Version, modules, input.AllowDownload, _progress, ct: ct)
                .ConfigureAwait(false);
            resolved.AddRange(installed.Select(module => module.Name + " " + module.Version));
        }
        var row = SS14PayloadMap.Engine(engine);
        return new ProductCommandResult(
            true,
            [new ResultField("Engine", row.Version),
                new ResultField("Path", row.Path),
                new ResultField("SHA-256", row.Sha256),
                new ResultField("Modules", resolved.Count == 0 ? "none" : string.Join(", ", resolved))],
            row);
    }

    private async Task<ProductCommandResult> EngineRemoveAsync(
        SS14EngineRemoveInput input, CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                "ss14.confirm-required", "Pass --yes to remove an engine.");
        var referenced = await game.Content.ReferencedEnginesAsync(ct).ConfigureAwait(false);
        var removed = await game.Engines.RemoveEngineAsync(
            input.Version,
            _ => Task.FromResult(referenced.Contains(input.Version, StringComparer.Ordinal)),
            input.Force,
            ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [new ResultField("Engine", input.Version),
                new ResultField("Removed", removed ? "yes" : "no")],
            new SS14EngineRemoval(input.Version, removed));
    }

    private async Task<ProductCommandResult> ContentListAsync(CancellationToken ct)
    {
        var rows = (await game.Content.ListVersionsAsync(ct).ConfigureAwait(false))
            .Select(SS14PayloadMap.Content).ToArray();
        return new ProductCommandResult(
            true,
            rows.Length == 0
                ? [new ResultField("Content", "none")]
                : [.. rows.Select(row => new ResultField(
                    "Content", $"{row.ForkId} {row.ForkVersion} — {row.FileCount} files — "
                    + $"{row.Bytes} bytes" + (row.InUse ? " (in use)" : string.Empty)))],
            new SS14ContentList(rows));
    }

    private async Task<ProductCommandResult> ContentVerifyAsync(
        SS14ContentVerifyInput input, CancellationToken ct)
    {
        var result = await game.Content.VerifyAsync(input.Deep, ct).ConfigureAwait(false);
        var view = new SS14ContentVerifyView(
            result.Healthy,
            result.Versions,
            result.Files,
            result.MissingBlobs,
            result.CorruptBlobs,
            result.Problems);
        return new ProductCommandResult(
            result.Healthy,
            [new ResultField("Healthy", result.Healthy ? "yes" : "no"),
                new ResultField("Versions", result.Versions.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Files", result.Files.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Missing", result.MissingBlobs.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Corrupt", result.CorruptBlobs.ToString(CultureInfo.InvariantCulture)),
                .. result.Problems.Select(problem => new ResultField("Problem", problem))],
            view);
    }

    private async Task<ProductCommandResult> ContentCleanAsync(
        SS14ContentCleanInput input, CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                "ss14.confirm-required", "Pass --yes to delete cached content.");
        var result = await game.Content.CleanAsync(input.Keep, ct).ConfigureAwait(false);
        var view = new SS14ContentCleanView(
            result.VersionsRemoved,
            result.BlobsRemoved,
            result.BytesReclaimed,
            result.ProtectedVersions);
        return new ProductCommandResult(
            true,
            [new ResultField("Removed versions", result.VersionsRemoved.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Reclaimed", result.BytesReclaimed.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Protected", result.ProtectedVersions.Count.ToString(CultureInfo.InvariantCulture))],
            view);
    }

    private async Task<ProductCommandResult> StorageAsync(CancellationToken ct)
    {
        var report = await game.Content.StorageAsync(
            game.Engines.EnginesRoot,
            game.Engines.ModulesRoot,
            Path.Combine(game.Root, "cache"),
            ct).ConfigureAwait(false);
        var view = new SS14StorageView(
            report.DatabaseBytes,
            report.EngineBytes,
            report.ModuleBytes,
            report.CacheBytes,
            report.TotalBytes,
            report.EngineCount,
            report.ContentVersionCount,
            report.BlobCount);
        return new ProductCommandResult(
            true,
            [new ResultField("Database", report.DatabaseBytes.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Engines", report.EngineBytes.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Modules", report.ModuleBytes.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Cache", report.CacheBytes.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Total", report.TotalBytes.ToString(CultureInfo.InvariantCulture))],
            view);
    }

    private async Task<ProductCommandResult> PlayAsync(
        SS14PlayInput input, CancellationToken ct)
    {
        var parsed = SS14Uris.Parse(input.Address);
        var info = await game.ResolveServerAsync(parsed.Value, ct: ct).ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        if (!SS14State.HasAccepted(document, info.PrivacyPolicy))
        {
            if (!input.AcceptPolicy)
            {
                var message =
                    $"The server requires accepting its privacy policy "
                    + $"'{info.PrivacyPolicy!.Identifier}' version {info.PrivacyPolicy.Version}.";
                var next = $"rl ss14 play {parsed.Value} --accept-policy";
                journal?.Append("ss14.privacy-policy", message, next);
                var failure = new ProductError(
                    "ss14.privacy-policy",
                    message,
                    next,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["link"] = info.PrivacyPolicy.Link,
                        ["version"] = info.PrivacyPolicy.Version,
                    });
                var privacyView = new SS14PlayView(
                    parsed.Value,
                    info.Name,
                    "server",
                    Preview: true,
                    Started: false,
                    Successful: false,
                    ExitCode: null,
                    Error: message,
                    Consent: null,
                    Caveat: null,
                    Next: next,
                    EngineArguments: [],
                    Environment: new SS14PlayEnvironmentView(
                        info.Build?.EngineVersion ?? "unknown", 0, [], false, false));
                return new ProductCommandResult(
                    false,
                    [
                        new ResultField("Error code", failure.Code),
                        new ResultField("Error", failure.Message),
                        new ResultField("Next", next),
                    ],
                    privacyView)
                {
                    Error = failure,
                };
            }
            await game.State.AcceptPolicyAsync(info.PrivacyPolicy!, ct).ConfigureAwait(false);
        }

        Account? account = null;
        if (!input.Anonymous && game.Accounts is not null)
        {
            try
            {
                account = string.IsNullOrWhiteSpace(input.Account)
                    ? await game.Accounts.SelectedAsync(ct).ConfigureAwait(false)
                    : await game.Accounts.ResolveAsync(input.Account, ct).ConfigureAwait(false);
            }
            catch (SS14Exception)
            {
                account = null;
            }
        }
        if (info.RequiresAuth && account is null)
        {
            var message = $"'{parsed.Value}' requires an SS14 account.";
            journal?.Append("ss14.auth-required", message, "rl ss14 account add --username NAME");
            return ProductCommandResult.Failed(new ProductError(
                "ss14.auth-required",
                message,
                "rl ss14 account add --username NAME"));
        }

        if (!input.AllowLaunch)
        {
            SS14LaunchPlan? plan = null;
            try
            {
                launch.SetRedialReason(input.RedialReason);
                plan = await launch.PlanAsync(
                    parsed.Value,
                    input.Anonymous
                        ? LaunchIdentity.Anonymous
                        : account is null
                            ? LaunchIdentity.Default
                            : LaunchIdentity.Named(account.Id),
                    input.Args,
                    allowDownload: false,
                    progress: null,
                    ct).ConfigureAwait(false);
            }
            catch (SS14Exception)
            {
                // A preview is still useful before the engine/content is cached.
            }
            var previewView = new SS14PlayView(
                parsed.Value,
                info.Name,
                "server",
                Preview: true,
                Started: false,
                Successful: false,
                ExitCode: null,
                Error: null,
                Consent: null,
                Caveat: SS14Launch.Caveat,
                Next: plan is null
                    ? $"rl ss14 play {parsed.Value} --allow-download --allow-launch"
                    : $"rl ss14 play {parsed.Value} --allow-launch",
                EngineArguments: plan?.EngineArguments ?? [],
                Environment: plan?.EnvironmentInfo is { } environment
                    ? new SS14PlayEnvironmentView(
                        environment.EngineVersion,
                        environment.ContentVersion,
                        environment.EnginesModulesSafe(),
                        environment.ContentDownloaded,
                        environment.EngineDownloaded)
                    : new SS14PlayEnvironmentView(
                        info.Build?.EngineVersion ?? "unknown", 0, [], false, false));
            return new ProductCommandResult(
                true,
                [new ResultField("Server", info.Name ?? parsed.Value),
                    new ResultField("Address", parsed.Value),
                    new ResultField("Auth", info.Auth?.Mode.ToString() ?? "Optional"),
                    new ResultField("Engine", info.Build?.EngineVersion ?? "unknown"),
                    new ResultField("Next", previewView.Next)],
                previewView);
        }

        if (launchWorkflow is null)
            return ProductCommandResult.Failure("The launch workflow is unavailable.");
        if (account is not null && info.AcceptsAuth && accountLaunchWorkflow is null)
        {
            return ProductCommandResult.Failed(new ProductError(
                "ss14.account-launch-unavailable",
                "The host account launch workflow is not available, so SS14 cannot bind the "
                + "selected account's session material to this launch.",
                "rl account login ss14"));
        }
        var warnings = new List<string>();
        if (launchGate is not null)
        {
            var nextFallback = $"rl ss14 play {parsed.Value} --allow-launch";
            LaunchGateDecision decision;
            try
            {
                decision = await launchGate
                    .PrepareLaunchAsync(SS14GameStatus.EcosystemId, null, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return ProductCommandResult.Failed(new ProductError(
                    "ss14.launch-gate-failed", exception.Message, nextFallback));
            }
            warnings.AddRange(decision.Warnings);
            if (!decision.Allowed)
            {
                var gateNext = string.IsNullOrWhiteSpace(decision.Next)
                    ? nextFallback
                    : decision.Next;
                var reason = string.IsNullOrWhiteSpace(decision.BlockingReason)
                    ? "The platform launch gate blocked this launch."
                    : decision.BlockingReason;
                var failure = new ProductError(
                    "ss14.launch-blocked", reason, gateNext);
                journal?.Append(failure.Code, failure.Message, gateNext);
                var blocked = new SS14PlayView(
                    parsed.Value,
                    info.Name,
                    "server",
                    Preview: false,
                    Started: false,
                    Successful: false,
                    ExitCode: null,
                    Error: reason,
                    Consent: null,
                    Caveat: null,
                    Next: gateNext,
                    EngineArguments: [],
                    Environment: new SS14PlayEnvironmentView(
                        info.Build?.EngineVersion ?? "unknown", 0, [], false, false))
                {
                    Warnings = warnings.ToArray(),
                };
                return new ProductCommandResult(
                    false,
                    [
                        new ResultField("Error code", failure.Code),
                        new ResultField("Error", failure.Message),
                        .. warnings.Select(warning => new ResultField("Warning", warning)),
                        new ResultField("Next", gateNext),
                    ],
                    blocked)
                {
                    Error = failure,
                };
            }
        }
        launch.SetRedialReason(input.RedialReason);
        var planForLaunch = await launch.PlanAsync(
            parsed.Value,
            input.Anonymous
                ? LaunchIdentity.Anonymous
                : account is null
                    ? LaunchIdentity.Default
                    : LaunchIdentity.Named(account.Id),
            input.Args,
            input.AllowDownload,
            _progress,
            ct).ConfigureAwait(false);
        launch.SetRedialReason(input.RedialReason);
        var request = new ApplicationLaunchRequest(
            new LaunchTarget(parsed.Value, SS14Kinds.Server),
            Identity: input.Anonymous
                ? LaunchIdentity.Anonymous
                : account is null
                    ? LaunchIdentity.Default
                    : LaunchIdentity.Named(account.Id),
            AllowLaunch: true,
            Offline: input.Anonymous);
        ApplicationLaunchResult result;
        if (account is not null && info.AcceptsAuth)
        {
            var launched = await accountLaunchWorkflow!
                .LaunchAsync(
                    request,
                    new AccountLaunchMaterialRequest(
                        account.Id,
                        SS14Accounts.Capability,
                        Placeholders: new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            [SS14Accounts.AccessTokenMaterial] = SS14Launch.AccessTokenPlaceholder,
                        }),
                    ct)
                .ConfigureAwait(false);
            result = launched.Launch;
        }
        else
        {
            result = await launchWorkflow.LaunchAsync(request, ct).ConfigureAwait(false);
        }
        if (result.Started)
        {
            await game.State.RecordConnectionAsync(parsed.Value, info.Name, ct)
                .ConfigureAwait(false);
        }
        else
        {
            journal?.Append(
                result.Refusal?.Code ?? "ss14.launch-failed",
                result.Error ?? result.Refusal?.Message ?? "The engine did not start.");
        }
        var view = new SS14PlayView(
            parsed.Value,
            info.Name,
            "server",
            Preview: false,
            Started: result.Started,
            Successful: result.Successful,
            ExitCode: result.ExitCode,
            Error: result.Error ?? result.Refusal?.Message,
            Consent: result.Consent,
            Caveat: result.Caveat,
            Next: result.Started ? null : $"rl ss14 play {parsed.Value} --allow-launch",
            EngineArguments: planForLaunch.EngineArguments,
            Environment: new SS14PlayEnvironmentView(
                planForLaunch.EnvironmentInfo?.EngineVersion ?? "unknown",
                planForLaunch.EnvironmentInfo?.ContentVersion ?? 0,
                planForLaunch.EnvironmentInfo?.EnginesModulesSafe() ?? [],
                planForLaunch.EnvironmentInfo?.ContentDownloaded ?? false,
                planForLaunch.EnvironmentInfo?.EngineDownloaded ?? false))
        {
            Warnings = warnings.ToArray(),
        };
        var fields = new List<ResultField>
        {
            new("Server", info.Name ?? parsed.Value),
            new("Address", parsed.Value),
            new("Started", result.Started ? "yes" : "no"),
            new("Successful", result.Successful ? "yes" : "no"),
            new("Consent", result.Consent),
        };
        if (result.ExitCode is { } exit)
            fields.Add(new ResultField("Exit code", exit.ToString(CultureInfo.InvariantCulture)));
        if (result.Error is { } error)
            fields.Add(new ResultField("Error", error));
        if (result.Refusal is { } refusal)
        {
            fields.Add(new ResultField("Error code", refusal.Code));
            fields.Add(new ResultField("Refusal", refusal.Message));
        }
        foreach (var warning in warnings)
            fields.Add(new ResultField("Warning", warning));
        return new ProductCommandResult(result.Succeeded || result.Started, fields, view);
    }

    private async Task<ProductCommandResult> BundleAsync(
        SS14BundleInput input, CancellationToken ct)
    {
        var inspection = await SS14Bundles.InspectAsync(input.Path, ct).ConfigureAwait(false);
        var existing = await game.Content.FindByZipHexAsync(inspection.Sha256, ct)
            .ConfigureAwait(false);
        if (!input.AllowLaunch)
        {
            var previewBundle = new SS14BundleView(
                inspection.Path,
                inspection.Sha256,
                inspection.HasManifest,
                inspection.Metadata.EngineVersion,
                inspection.Metadata.BaseBuild?.ForkId,
                inspection.Metadata.BaseBuild?.Version,
                inspection.Metadata.ServerGc,
                existing?.Id,
                [],
                null,
                Preview: true,
                Started: false,
                Successful: false,
                ExitCode: null,
                Error: null,
                Next: "rl ss14 bundle " + inspection.Path + " --allow-download --allow-launch");
            return new ProductCommandResult(
                true,
                [new ResultField("Bundle", inspection.Path),
                    new ResultField("Engine", inspection.Metadata.EngineVersion ?? "unknown"),
                    new ResultField("Cached", existing is null ? "no" : "yes"),
                    new ResultField("Next", previewBundle.Next)],
                previewBundle);
        }
        if (launchWorkflow is null)
            return ProductCommandResult.Failure("The launch workflow is unavailable.");
        var warnings = new List<string>();
        if (launchGate is not null)
        {
            var nextFallback = "rl ss14 bundle " + inspection.Path + " --allow-launch";
            LaunchGateDecision decision;
            try
            {
                decision = await launchGate
                    .PrepareLaunchAsync(SS14GameStatus.EcosystemId, null, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return ProductCommandResult.Failed(new ProductError(
                    "ss14.launch-gate-failed", exception.Message, nextFallback));
            }
            warnings.AddRange(decision.Warnings);
            if (!decision.Allowed)
            {
                var gateNext = string.IsNullOrWhiteSpace(decision.Next)
                    ? nextFallback
                    : decision.Next;
                var reason = string.IsNullOrWhiteSpace(decision.BlockingReason)
                    ? "The platform launch gate blocked this launch."
                    : decision.BlockingReason;
                var failure = new ProductError(
                    "ss14.launch-blocked", reason, gateNext);
                journal?.Append(failure.Code, failure.Message, gateNext);
                var blocked = new SS14BundleView(
                    inspection.Path,
                    inspection.Sha256,
                    inspection.HasManifest,
                    inspection.Metadata.EngineVersion,
                    inspection.Metadata.BaseBuild?.ForkId,
                    inspection.Metadata.BaseBuild?.Version,
                    inspection.Metadata.ServerGc,
                    existing?.Id,
                    [],
                    null,
                    Preview: false,
                    Started: false,
                    Successful: false,
                    ExitCode: null,
                    Error: reason,
                    Next: gateNext)
                {
                    Warnings = warnings.ToArray(),
                };
                return new ProductCommandResult(
                    false,
                    [
                        new ResultField("Error code", failure.Code),
                        new ResultField("Error", failure.Message),
                        .. warnings.Select(warning => new ResultField("Warning", warning)),
                        new ResultField("Next", gateNext),
                    ],
                    blocked)
                {
                    Error = failure,
                };
            }
        }
        var plan = await launch.PlanAsync(
            SS14Kinds.BundlePrefix + inspection.Path,
            string.IsNullOrWhiteSpace(input.Account)
                ? LaunchIdentity.Default
                : LaunchIdentity.Named(input.Account),
            null,
            input.AllowDownload,
            _progress,
            ct).ConfigureAwait(false);
        var result = await launchWorkflow.LaunchAsync(
            new ApplicationLaunchRequest(
                new LaunchTarget(
                    SS14Kinds.BundlePrefix + inspection.Path,
                    SS14Kinds.Bundle),
                Identity: string.IsNullOrWhiteSpace(input.Account)
                    ? LaunchIdentity.Default
                    : LaunchIdentity.Named(input.Account),
                AllowLaunch: true),
            ct).ConfigureAwait(false);
        var bundle = new SS14BundleView(
            inspection.Path,
            inspection.Sha256,
            inspection.HasManifest,
            plan.EnvironmentInfo?.EngineVersion ?? inspection.Metadata.EngineVersion,
            inspection.Metadata.BaseBuild?.ForkId,
            inspection.Metadata.BaseBuild?.Version,
            inspection.Metadata.ServerGc,
            plan.EnvironmentInfo?.ContentVersion,
            plan.EnvironmentInfo?.EnginesModulesSafe() ?? [],
            plan.EnvironmentInfo?.OverlayZip,
            Preview: false,
            Started: result.Started,
            Successful: result.Successful,
            ExitCode: result.ExitCode,
            Error: result.Error ?? result.Refusal?.Message,
            Next: result.Started ? null : "rl ss14 bundle " + inspection.Path + " --allow-launch")
        {
            Warnings = warnings.ToArray(),
        };
        return new ProductCommandResult(
            result.Succeeded || result.Started,
            [new ResultField("Bundle", inspection.Path),
                new ResultField("Started", result.Started ? "yes" : "no"),
                new ResultField("Successful", result.Successful ? "yes" : "no"),
                .. warnings.Select(warning => new ResultField("Warning", warning))],
            bundle);
    }

    private async Task<ProductCommandResult> RedialAsync(
        SS14RedialInput input, CancellationToken ct)
    {
        if (!SS14Redial.TryDecode(input.Arguments, out var connect, out var reason))
        {
            return ProductCommandResult.Refusal(
                "ss14.redial-invalid", "The engine redial command queue is invalid.");
        }
        // A redial is non-interactive. The successor may only run when its server's exact policy
        // version was already accepted; otherwise the failure names the accepting command instead
        // of silently changing identity or consent.
        SS14ServerInfo info;
        try
        {
            info = await game.ResolveServerAsync(connect!.ToString(), ct: ct).ConfigureAwait(false);
        }
        catch (SS14Exception exception)
        {
            journal?.Append(exception.Code, exception.Message, exception.Next);
            return ProductCommandResult.Failed(new ProductError(
                exception.Code,
                exception.Message,
                exception.Next ?? $"rl ss14 server {connect}"));
        }
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        if (!SS14State.HasAccepted(document, info.PrivacyPolicy))
        {
            var message =
                $"The redial target requires accepting privacy policy "
                + $"'{info.PrivacyPolicy!.Identifier}' version {info.PrivacyPolicy.Version}; a "
                + "redial cannot prompt.";
            var next = $"rl ss14 play {connect} --accept-policy";
            journal?.Append("ss14.privacy-policy", message, next);
            var failure = new ProductError(
                "ss14.privacy-policy",
                message,
                next,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["link"] = info.PrivacyPolicy.Link,
                    ["version"] = info.PrivacyPolicy.Version,
                });
            return new ProductCommandResult(
                false,
                [
                    new ResultField("Error code", failure.Code),
                    new ResultField("Error", failure.Message),
                    new ResultField("Next", next),
                ],
                new SS14RedialView(connect, reason, Spawned: false) { Next = next })
            {
                Error = failure,
            };
        }
        await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        var spawned = SS14Redial.SpawnPlay(
            Environment.ProcessPath ?? "rl", connect!, reason);
        return new ProductCommandResult(
            spawned,
            [new ResultField("Connect", connect!.ToString()), new ResultField("Spawned", spawned ? "yes" : "no")],
            new SS14RedialView(connect, reason, spawned));
    }

    private async Task<ProductCommandResult> ClientAsync(CancellationToken ct)
    {
        var result = await game.ClientHost.RunFromEnvironmentAsync(ct).ConfigureAwait(false);
        if (result.Error is { Length: > 0 } error)
            journal?.Append("ss14.client-failed", error);
        var view = new SS14ClientView(result.ExitCode, result.Error);
        return new ProductCommandResult(
            result.ExitCode == 0,
            [new ResultField("Exit code", result.ExitCode.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Error", result.Error)],
            view);
    }

    private async Task<ProductCommandResult> SessionsAsync(CancellationToken ct)
    {
        var sessions = await game.Content.RunningClientsAsync(ct).ConfigureAwait(false);
        var rows = sessions.Select(SS14PayloadMap.Session).ToArray();
        return new ProductCommandResult(
            true,
            rows.Length == 0
                ? [new ResultField("Sessions", "none")]
                : [.. rows.Select(row => new ResultField(
                    "Session", $"{row.ProcessId} — {row.ForkId} {row.ForkVersion} — engine "
                    + (row.EngineVersion ?? "unknown")))],
            new SS14SessionList(rows));
    }

    private async Task<ProductCommandResult> StopAsync(
        SS14StopInput input, CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                "ss14.confirm-required", "Pass --yes to stop an SS14 process.");
        if (!input.All && input.Pid is null)
            return ProductCommandResult.Refusal(
                "ss14.stop-target", "Pass --pid or --all.");
        var sessions = await game.Content.RunningClientsAsync(ct).ConfigureAwait(false);
        var selected = input.All
            ? sessions
            : sessions.Where(session => session.ProcessId == input.Pid).ToArray();
        var stopped = new List<int>();
        var kept = new List<int>();
        foreach (var session in selected)
        {
            if (SS14ProcessControl.Stop(session))
                stopped.Add(session.ProcessId);
            else
                kept.Add(session.ProcessId);
        }
        return new ProductCommandResult(
            stopped.Count > 0,
            [new ResultField("Stopped", stopped.Count.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Kept", kept.Count.ToString(CultureInfo.InvariantCulture))],
            new SS14StopView(stopped, kept));
    }

    private async Task<ProductCommandResult> LogsAsync(
        SS14LogsInput input, CancellationToken ct)
    {
        var log = await game.ReadLogAsync(input.Name, input.Tail, ct).ConfigureAwait(false);
        if (log is null)
        {
            return ProductCommandResult.Failed(new ProductError(
                "ss14.logs.missing",
                "No SS14 client log exists yet.",
                "rl ss14 play ADDRESS --allow-launch"));
        }
        var (path, text) = log.Value;
        var lines = text.Length == 0 ? 0 : text.Count(character => character == '\n') + 1;
        return new ProductCommandResult(
            true,
            [new ResultField("Log", path), new ResultField("Lines", lines.ToString(CultureInfo.InvariantCulture))],
            new SS14LogView(path, text, lines));
    }

    private async Task<ProductCommandResult> RepairAsync(
        SS14RepairInput input, CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                "ss14.confirm-required", "Pass --yes to repair SS14 state.");
        var engines = await game.Engines.RepairAsync(!input.Shallow, ct).ConfigureAwait(false);
        var content = await game.Content.RepairAsync(!input.Shallow, ct).ConfigureAwait(false);
        var problems = new List<string>(content.Problems);
        if (engines > 0)
            problems.Add($"{engines} engine archive(s) removed for re-download.");
        var view = new SS14RepairView(
            engines,
            content.VersionsRemoved,
            content.BlobsRemoved,
            content.Healthy,
            problems);
        return new ProductCommandResult(
            content.Healthy,
            [new ResultField("Engines removed", engines.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Versions removed",
                    content.VersionsRemoved.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Blobs removed", content.BlobsRemoved.ToString(CultureInfo.InvariantCulture)),
                .. problems.Select(problem => new ResultField("Problem", problem))],
            view);
    }

    private async Task<ProductCommandResult> DoctorAsync(CancellationToken ct)
    {
        var report = await SS14Doctor.InspectAsync(game, ct).ConfigureAwait(false);
        return new ProductCommandResult(
            report.Healthy,
            report.Findings.Count == 0
                ? [new ResultField("Findings", "none")]
                : [.. report.Findings.Select(finding => new ResultField("Finding", finding))],
            report);
    }

    private async Task<ProductCommandResult> SettingsAsync(
        SS14SettingsInput input, CancellationToken ct)
    {
        if (input.Clear || input.ExtraArgs is not null)
        {
            await game.State.SetExtraArgumentsAsync(input.Clear ? null : input.ExtraArgs, ct)
                .ConfigureAwait(false);
        }
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [new ResultField("Extra arguments", document.ExtraArguments ?? "none")],
            new SS14SettingsView(document.ExtraArguments));
    }

    private static ProductCommandResult AccountsUnavailable() =>
        ProductCommandResult.Failed(new ProductError(
            "ss14.accounts-unavailable",
            "The launcher account module is not installed. Install the 'accounts' module first.",
            "rl module registry install accounts"));

    private static SS14HubRow ToRow(SS14Hub hub) => new(
        hub.Id, hub.Name, hub.Url, hub.FallbackUrl, hub.Official, hub.Enabled);

    private static SS14ServerDetail ToDetail(SS14ServerInfo info) => new(
        info.Address,
        info.Name ?? info.Address,
        info.Description,
        info.Players ?? 0,
        info.SoftMaxPlayers ?? 0,
        info.Tags,
        (info.Auth?.Mode ?? SS14AuthMode.Optional).ToString(),
        info.Auth?.PublicKey,
        info.Build?.EngineVersion,
        info.Build?.ForkId,
        info.Build?.Version,
        info.Build?.DownloadUrl,
        info.Build?.ManifestUrl,
        info.Build?.ManifestDownloadUrl,
        info.Build?.ManifestHash,
        info.Build?.Acz ?? false,
        info.PrivacyPolicy?.Identifier,
        info.PrivacyPolicy?.Version,
        info.PrivacyPolicy?.Link,
        info.Map,
        info.RunLevel,
        info.Source,
        info.Links ?? []);

    /// <summary>Maps the coarse engine progress to the platform's typed progress snapshot.</summary>
    private sealed class ProgressAdapter(
        IProgress<GameProgress> sink, bool machineReadable) : IProgress<SS14Progress>
    {
        public void Report(SS14Progress value) => sink.Report(new GameProgress(
            value.Stage,
            value.Stage,
            value.Fraction ?? 0,
            CompletedBytes: value.Completed,
            TotalBytes: value.Total ?? 0,
            CurrentItem: value.Detail,
            Summary: machineReadable ? value.Detail : null));
    }
}

/// <summary>Small extension used by payload mapping without leaking a nullable list into JSON.</summary>
internal static class SS14EnvironmentPayloadExtensions
{
    public static IReadOnlyList<string> EnginesModulesSafe(this SS14ResolvedEnvironment environment) =>
        environment.EngineModules;
}
