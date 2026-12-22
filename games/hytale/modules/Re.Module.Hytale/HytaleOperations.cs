using System.Globalization;
using Re.Accounts;
using Re.GameKit;
using Re.Abi;
using Re.Application;
using Re.Application.Launching;
using Re.Application.Product;
using Re.Eco.Hytale;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Hytale;

/// <summary>Turns local Hytale facts and requests into the shared product result shape. No terminal
/// code lives here: the flat fields stay the plain-text truth and the typed payloads are what a
/// machine surface reads.</summary>
internal sealed class HytaleOperations(
    HytaleGame game,
    HytaleInstaller installer,
    HytaleMirrors mirrors,
    ILaunchWorkflow? launchWorkflow,
    bool machineReadable = false,
    IProgress<OperationProgress>? progress = null,
    IPlayStats? stats = null,
    HytaleAccounts? accounts = null,
    IGameLaunchGate? launchGate = null,
    IAccountLaunchWorkflow? accountLaunchWorkflow = null,
    ISelectedFileAccess? selectedFiles = null,
    string? stagingRoot = null) : IHytaleOperations
{
    private readonly HytaleMods _mods = new(game);
    private readonly HytaleWorlds _worlds = new(game);

    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("hytale.status", HytaleStatusInput) => await StatusAsync(ct),
                ("hytale.setup", HytaleSetupInput value) => await SetupAsync(value, ct),
                ("hytale.install", HytaleInstallInput value) =>
                    await InstallAsync(value, context, ct),
                ("hytale.mirror.add", HytaleMirrorAddInput value) =>
                    await AddMirrorAsync(value, ct),
                ("hytale.mirror.list", HytaleMirrorListInput) => await MirrorsAsync(ct),
                ("hytale.mirror.check", HytaleMirrorCheckInput value) =>
                    await CheckMirrorsAsync(value, ct),
                ("hytale.mirror.remove", HytaleMirrorRemoveInput value) =>
                    await RemoveMirrorAsync(value, ct),
                ("hytale.play", HytalePlayInput value) => await PlayAsync(value, ct),
                ("hytale.instance.discover", HytaleInstanceDiscoverInput) =>
                    await DiscoverAsync(ct),
                ("hytale.instance.list", HytaleInstanceListInput) => await InstancesAsync(ct),
                ("hytale.instance.add", HytaleInstanceAddInput value) =>
                    await AddInstanceAsync(value, ct),
                ("hytale.instance.show", HytaleInstanceShowInput value) =>
                    await ShowInstanceAsync(value.Instance, ct),
                ("hytale.instance.use", HytaleInstanceUseInput value) =>
                    await UseInstanceAsync(value.Instance, ct),
                ("hytale.instance.remove", HytaleInstanceRemoveInput value) =>
                    await RemoveInstanceAsync(value, ct),
                ("hytale.instance.java", HytaleInstanceJavaInput value) =>
                    await JavaAsync(value, ct),
                ("hytale.profile.list", HytaleProfileListInput) => await ProfilesAsync(ct),
                ("hytale.profile.create", HytaleProfileCreateInput value) =>
                    await CreateProfileAsync(value, ct),
                ("hytale.profile.use", HytaleProfileUseInput value) =>
                    await UseProfileAsync(value.Profile, ct),
                ("hytale.profile.delete", HytaleProfileDeleteInput value) =>
                    await DeleteProfileAsync(value, ct),
                ("hytale.mods.list", HytaleModsListInput value) =>
                    await ModsAsync(value, ct),
                ("hytale.mods.add", HytaleModsAddInput value) =>
                    await AddModAsync(value, ct),
                ("hytale.worlds.list", HytaleWorldsListInput value) =>
                    await WorldsAsync(value.Instance, ct),
                ("hytale.import-hyprism", HytaleImportHyprismInput) =>
                    await ImportHyprismAsync(ct),
                ("hytale.doctor", HytaleDoctorInput) => await DoctorAsync(ct),
                _ => ProductCommandResult.Failure(
                    $"Hytale operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failed(HytaleProductError.Map(exception));
        }
    }

    private async Task<ProductCommandResult> StatusAsync(CancellationToken ct)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var play = await ReadPlayAsync(ct).ConfigureAwait(false);
        var instances = InstanceViews(
            status.Instances, document, status.RunningSessions, play, ct);
        var profiles = status.Profiles
            .Select(profile => HytaleProfileView.From(profile, document))
            .ToArray();
        var selected = status.SelectedInstance;
        var selectedProfile = status.SelectedProfile;
        var discovery = DiscoveryView(status.Discovery);
        var fields = new List<ResultField>
        {
            new("Installed", status.ClientInstalled ? "yes" : "no"),
            new("Install", selected?.GameDirectory ?? status.Discovery.Preferred?.GameDirectory
                ?? "not found"),
            new("Source", selected?.Source ?? status.Discovery.Preferred?.Kind ?? "—"),
            new("Patchline", selected?.Branch ?? status.Discovery.Preferred?.Branch ?? "—"),
            new("Build", selected?.Build ?? status.Discovery.Preferred?.Build ?? "—"),
            new("User data", selected is null ? "—" : DisplayText.Home(selected.UserDataDirectory)),
            new("Java", status.JavaFound ? DisplayText.Home(status.JavaExecutable) : "not found"),
            new("Instances", instances.Length.ToString(CultureInfo.InvariantCulture)),
            new("Profile", selectedProfile is null
                ? "none"
                : $"{selectedProfile.Name} ({selectedProfile.Uuid})"),
            new("Running", status.Running ? "yes" : "no"),
            new("Next", status.Next),
        };
        var sections = new List<FetchSection>
        {
            new(
                "Hytale",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Installed,
                        "Client",
                        status.ClientInstalled ? "installed" : "not found",
                        status.ClientInstalled ? Emphasis.Positive : Emphasis.Negative),
                    ProductPresentation.Fact(
                        FetchIcon.Package,
                        "Install",
                        DisplayText.Home(selected?.GameDirectory
                            ?? status.Discovery.Preferred?.GameDirectory)),
                    ProductPresentation.Fact(
                        FetchIcon.Version,
                        "Patchline",
                        selected?.Branch ?? status.Discovery.Preferred?.Branch),
                    ProductPresentation.Fact(
                        FetchIcon.Build,
                        "Build",
                        selected?.Build ?? status.Discovery.Preferred?.Build ?? "latest"),
                    ProductPresentation.Fact(
                        FetchIcon.Path,
                        "User data",
                        DisplayText.Home(selected?.UserDataDirectory)),
                    ProductPresentation.Fact(
                        FetchIcon.Java,
                        "Java 25",
                        status.JavaFound
                            ? DisplayText.Home(status.JavaExecutable)
                            : "not found",
                        status.JavaFound ? Emphasis.Positive : Emphasis.Negative),
                ]),
            new(
                "Offline",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Instances,
                        "Instances",
                        instances.Length.ToString(CultureInfo.InvariantCulture)),
                    ProductPresentation.Fact(
                        FetchIcon.Account,
                        "Profile",
                        selectedProfile is null
                            ? "none"
                            : $"{selectedProfile.Name} ({selectedProfile.Uuid})",
                        selectedProfile is null ? Emphasis.Warning : Emphasis.Positive),
                    ProductPresentation.Fact(
                        FetchIcon.State,
                        "Running",
                        status.Running ? "yes" : "no",
                        status.Running ? Emphasis.Warning : Emphasis.Muted),
                ]),
        };
        var view = ProductPresentation.Fetch(
            "Hytale",
            new FetchEmblem("Hytale", "hytale"),
            sections,
            status.Next,
            machineReadable ? null : HytaleLogo.Art);
        return new FetchProductResult(
            true,
            fields,
            view,
            new HytaleStatusView(
                discovery,
                instances,
                profiles,
                status.SelectedInstanceId,
                status.SelectedProfileId,
                status.ClientExecutable,
                status.ClientInstalled,
                status.JavaExecutable,
                status.JavaFound,
                status.Running,
                status.Next));
    }

    private async Task<ProductCommandResult> SetupAsync(
        HytaleSetupInput input,
        CancellationToken ct)
    {
        var instance = await game.SetupAsync(
            input.Name,
            input.Source,
            input.GameDirectory,
            input.UserData,
            input.Java,
            input.Force,
            input.Isolated,
            ct).ConfigureAwait(false);
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var profile = status.SelectedProfile
            ?? document.Profiles.FirstOrDefault()
            ?? throw new HytaleException("The setup did not select an offline profile.");
        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
            new("Game", instance.GameDirectory),
            new("User data", DisplayText.Home(instance.UserDataDirectory)),
            new("Java", instance.JavaExecutable is null
                ? "not found; install Java 25"
                : DisplayText.Home(instance.JavaExecutable)),
            new("Profile", $"{profile.Name} ({profile.Uuid})"),
            new("Next", status.Next),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale offline setup", fields),
            new HytaleSetupView(
                instance.Id,
                profile.Id,
                instance.GameDirectory,
                instance.UserDataDirectory,
                instance.JavaExecutable,
                status.Next));
    }

    private async Task<ProductCommandResult> InstallAsync(
        HytaleInstallInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        if (string.Equals(input.Mirror?.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
            return await InstallAutoMirrorAsync(input, ct);
        if (!string.IsNullOrWhiteSpace(input.Mirror))
            return await InstallMirrorAsync(input, ct);
        if (!string.IsNullOrWhiteSpace(input.Version))
            return await InstallAutoMirrorAsync(input, ct);

        var archive = string.IsNullOrWhiteSpace(input.Archive)
            ? null
            : Path.GetFullPath(input.Archive.Trim());
        if (archive is null && !input.AllowDownload)
        {
            return ProductCommandResult.Refusal(
                "hytale.download-consent",
                "Downloading the Hytale client needs --allow-download. Pass --archive instead to "
                + "import a package you already have.");
        }

        if (archive is not null
            && !input.AllowDownload
            && archive.EndsWith(".pwr", StringComparison.OrdinalIgnoreCase))
        {
            return ProductCommandResult.Refusal(
                "hytale.butler-consent",
                "Applying a .pwr package may download the Butler tool. Pass --allow-download, or "
                + "use a ZIP package that needs no external tool.");
        }

        if (archive is null && !context.CanPrompt)
        {
            return ProductCommandResult.Refusal(
                "hytale.sign-in-required",
                "The official Hytale download needs an interactive device-code sign-in. Run this "
                + "command in a terminal, or use --archive for an offline package.");
        }

        try
        {
            using var stagedArchive = archive is null
                ? null
                : await HytaleSelectedFiles
                    .StageAsync(selectedFiles, archive, stagingRoot, ct)
                    .ConfigureAwait(false);
            var result = await installer.InstallAsync(
                new HytaleInstallRequest(
                    input.Patchline,
                    stagedArchive?.Path ?? archive,
                    input.Force),
                archive is null
                    ? async signIn =>
                    {
                        await context.Prompt.ShowAsync(
                            "Hytale sign-in",
                            [
                                "Open this URL in a browser:",
                                signIn.VerificationUriComplete,
                                $"Authorization code: {signIn.UserCode}",
                                $"This code expires in {signIn.ExpiresInSeconds} seconds.",
                                "The download starts automatically after approval.",
                            ],
                            ct).ConfigureAwait(false);
                    }
                    : null,
                progress: InstallProgress(),
                ct: ct).ConfigureAwait(false);
            if (archive is not null)
                result = result with { ArchivePath = archive };
            var fields = new List<ResultField>
            {
                new("Version", result.Version),
                new("Patchline", result.Patchline),
                new("Game", result.GameDirectory),
                new("Client", result.ClientExecutable),
                new("Assets", result.HasAssets ? "present" : "missing"),
                new("Archive", DisplayText.Home(result.ArchivePath)),
                new("Size", $"{result.ArchiveBytes} bytes"),
                new("Next", "rl hytale setup --name <name>"),
            };
            return new RichProductResult(
                true,
                fields,
                ProductPresentation.Panel("Hytale client installed", fields),
                new HytaleInstallResultView(
                    result.Version,
                    result.Patchline,
                    result.GameDirectory,
                    result.ClientExecutable,
                    result.HasAssets,
                    result.ArchivePath,
                    result.ArchiveBytes)
                {
                    Next = "rl hytale setup --name <name>",
                });
        }
        catch (HytaleInstallException exception)
        {
            return ProductCommandResult.Failed(HytaleProductError.Map(exception));
        }
    }

    private async Task<ProductCommandResult> InstallMirrorAsync(
        HytaleInstallInput input,
        CancellationToken ct)
    {
        if (!input.AllowDownload)
        {
            return ProductCommandResult.Refusal(
                "hytale.download-consent",
                "Installing from a mirror needs --allow-download.");
        }

        try
        {
            var mirror = await mirrors.ResolveAsync(input.Mirror!, ct).ConfigureAwait(false);
            var result = await installer.InstallFromMirrorAsync(
                mirror,
                input.Patchline,
                input.Version,
                input.Force,
                InstallProgress(),
                ct).ConfigureAwait(false);
            return MirrorInstalled(mirror, result, []);
        }
        catch (HytaleInstallException exception)
        {
            return ProductCommandResult.Failed(HytaleProductError.Map(exception));
        }
    }

    private async Task<ProductCommandResult> InstallAutoMirrorAsync(
        HytaleInstallInput input,
        CancellationToken ct)
    {
        if (!input.AllowDownload)
        {
            return ProductCommandResult.Refusal(
                "hytale.download-consent",
                "Installing from a mirror needs --allow-download.");
        }

        try
        {
            var stored = await mirrors.ListAsync(ct).ConfigureAwait(false);
            if (stored.Count == 0)
            {
                var error = new ProductError(
                    "hytale.mirror-none", "No Hytale mirror is configured.", "rl hytale mirror add");
                return new ProductCommandResult(
                    false,
                    [
                        new ResultField("Error code", error.Code),
                        new ResultField("Error", error.Message),
                        new ResultField("Next", error.Next!),
                    ],
                    new HytaleInstallResultView(
                        string.Empty, input.Patchline, string.Empty, string.Empty,
                        false, string.Empty, 0)
                    {
                        Next = error.Next,
                    })
                {
                    Error = error,
                };
            }

            var choice = await installer.InstallFromMirrorsAsync(
                stored,
                input.Patchline,
                input.Version,
                input.Force,
                InstallProgress(),
                ct).ConfigureAwait(false);
            return MirrorInstalled(choice.Mirror, choice.Result, choice.Skipped);
        }
        catch (HytaleInstallException exception)
        {
            return ProductCommandResult.Failed(HytaleProductError.Map(exception));
        }
    }

    private static RichProductResult MirrorInstalled(
        HytaleMirror mirror,
        HytaleInstallResult result,
        IReadOnlyList<string> skipped)
    {
        var fields = new List<ResultField>
        {
            new("Mirror", $"{mirror.Name} ({mirror.Id})"),
            new("Version", result.Version),
            new("Patchline", result.Patchline),
            new("Game", result.GameDirectory),
            new("Client", result.ClientExecutable),
            new("Assets", result.HasAssets ? "present" : "missing"),
            new("Archive", DisplayText.Home(result.ArchivePath)),
        };
        if (skipped.Count > 0)
            fields.Add(new ResultField("Skipped", string.Join("; ", skipped)));
        fields.Add(new ResultField("Next", "rl hytale setup --name <name>"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale client installed from mirror", fields),
            new HytaleInstallResultView(
                result.Version,
                result.Patchline,
                result.GameDirectory,
                result.ClientExecutable,
                result.HasAssets,
                result.ArchivePath,
                result.ArchiveBytes,
                $"{mirror.Name} ({mirror.Id})",
                skipped.Count == 0 ? null : skipped)
            {
                Next = "rl hytale setup --name <name>",
            });
    }

    private async Task<ProductCommandResult> AddMirrorAsync(
        HytaleMirrorAddInput input,
        CancellationToken ct)
    {
        var trimmedSource = input.Source.Trim();
        var remote = Uri.TryCreate(trimmedSource, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        if (remote && !input.AllowDownload)
        {
            return ProductCommandResult.Refusal(
                "hytale.mirror-download-consent",
                "Loading a mirror descriptor from a URL needs --allow-download.");
        }

        try
        {
            var inline = trimmedSource.StartsWith('{');
            using var staged = remote || inline
                ? null
                : await HytaleSelectedFiles
                    .StageAsync(selectedFiles, trimmedSource, stagingRoot, ct)
                    .ConfigureAwait(false);
            var descriptor = await installer.LoadMirrorDescriptorAsync(
                staged?.Path ?? trimmedSource,
                input.AllowDownload,
                ct).ConfigureAwait(false);
            var saved = await mirrors.AddAsync(input.Name, input.Source, descriptor, ct)
                .ConfigureAwait(false);
            var view = HytaleMirrorView.From(saved);
            return new RichProductResult(
                true,
                [
                    new ResultField("Mirror", $"{saved.Name} ({saved.Id})"),
                    new ResultField("Source", saved.Source),
                    new ResultField("Next", $"rl hytale install --mirror {saved.Id} --allow-download"),
                ],
                ProductPresentation.Panel("Hytale mirror added", [
                    new ResultField("Mirror", $"{saved.Name} ({saved.Id})"),
                    new ResultField("Source", saved.Source),
                ]),
                view);
        }
        catch (HytaleInstallException exception)
        {
            return ProductCommandResult.Failed(HytaleProductError.Map(exception));
        }
    }

    private async Task<ProductCommandResult> MirrorsAsync(CancellationToken ct)
    {
        var source = await mirrors.ListAsync(ct).ConfigureAwait(false);
        var views = source.Select(HytaleMirrorView.From).ToArray();
        var fields = new List<ResultField>
        {
            new("Mirrors", views.Length.ToString(CultureInfo.InvariantCulture)),
        };
        fields.AddRange(views.Select(view =>
            new ResultField(view.Name, $"{view.Id}; {view.Source}")));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale mirrors", fields),
            new HytaleMirrorList(views));
    }

    private async Task<ProductCommandResult> CheckMirrorsAsync(
        HytaleMirrorCheckInput input,
        CancellationToken ct)
    {
        if (!input.AllowNetwork)
        {
            return ProductCommandResult.Refusal(
                "hytale.mirror-check-consent",
                "Measuring a mirror needs --allow-network.");
        }

        IReadOnlyList<HytaleMirror> source;
        if (string.IsNullOrWhiteSpace(input.Mirror))
        {
            source = await mirrors.ListAsync(ct).ConfigureAwait(false);
        }
        else
        {
            source = [await mirrors.ResolveAsync(input.Mirror.Trim(), ct).ConfigureAwait(false)];
        }
        if (source.Count == 0)
        {
            var error = new ProductError(
                "hytale.mirror-none", "No Hytale mirror is configured.", "rl hytale mirror add");
            return new ProductCommandResult(
                false,
                [
                    new ResultField("Error code", error.Code),
                    new ResultField("Error", error.Message),
                    new ResultField("Next", error.Next!),
                ],
                new HytaleMirrorSpeedList([])
                {
                    Next = error.Next,
                })
            {
                Error = error,
            };
        }

        var results = await installer.SpeedTestMirrorsAsync(
            source, input.Patchline, input.Refresh, ct).ConfigureAwait(false);
        var fields = results.Select(result => new ResultField(
            result.Mirror.Name,
            result.Result.Available
                ? $"{result.Result.PingMilliseconds} ms"
                    + (result.Result.MegabytesPerSecond is { } speed
                        ? $"; {speed.ToString("0.0", CultureInfo.InvariantCulture)} MB/s"
                        : "; ping only")
                : result.Result.Error ?? "unavailable")).ToList();
        var table = ProductPresentation.Table(
            "Hytale mirror speed",
            ["Mirror", "Ping", "Speed", "State"],
            results.Select(result => new[]
            {
                ProductPresentation.Cell(result.Mirror.Name, Emphasis.Accent),
                ProductPresentation.Cell(
                    $"{result.Result.PingMilliseconds} ms", Emphasis.Muted),
                ProductPresentation.Cell(
                    result.Result.MegabytesPerSecond is { } speed
                        ? $"{speed.ToString("0.0", CultureInfo.InvariantCulture)} MB/s"
                        : "not sampled",
                    Emphasis.Muted),
                ProductPresentation.Cell(
                    result.Result.Available
                        ? "available"
                        : result.Result.Error ?? "unavailable",
                    result.Result.Available ? Emphasis.Positive : Emphasis.Warning),
            }));
        return new RichProductResult(
            true,
            fields,
            table,
            new HytaleMirrorSpeedList(
                results.Select(result => new HytaleMirrorSpeedView(
                    result.Mirror.Id,
                    result.Mirror.Name,
                    result.Result.Available,
                    result.Result.PingMilliseconds,
                    result.Result.MegabytesPerSecond,
                    result.Result.Error,
                    result.Result.TestedAt)).ToArray()));
    }

    private async Task<ProductCommandResult> RemoveMirrorAsync(
        HytaleMirrorRemoveInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                "hytale.mirror-remove-consent",
                "Removing a mirror needs --yes.");
        try
        {
            var removed = await mirrors.RemoveAsync(input.Mirror, ct).ConfigureAwait(false);
            return new RichProductResult(
                true,
                [new ResultField("Mirror", $"{removed.Name} ({removed.Id})")],
                ProductPresentation.Panel("Hytale mirror removed", [
                    new ResultField("Mirror", $"{removed.Name} ({removed.Id})"),
                ]),
                new HytaleMirrorRemoveView(removed.Id, true));
        }
        catch (HytaleException exception)
        {
            return ProductCommandResult.Failed(HytaleProductError.Map(exception));
        }
    }

    private IProgress<HytaleInstallProgress>? InstallProgress() =>
        progress is null
            ? null
            : new Progress<HytaleInstallProgress>(value => progress.Report(
                new OperationProgress(
                    "hytale.install",
                    OperationStatus.Running,
                    value.Stage,
                    value.Stage,
                    value.TotalBytes > 0
                        ? Math.Clamp((double)value.CompletedBytes / value.TotalBytes, 0, 1)
                        : 0,
                    0,
                    0,
                    value.CompletedBytes,
                    value.TotalBytes,
                    value.Stage)));

    private async Task<ProductCommandResult> PlayAsync(
        HytalePlayInput input,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var online = input.Online || !string.IsNullOrWhiteSpace(input.Account);
        if (online && !string.IsNullOrWhiteSpace(input.Profile))
        {
            var errorInfo = new ProductError(
                "hytale.identity-conflict",
                "Choose either an offline profile or an official account, not both.");
            return RefusedPlay(instance, profileId: input.Profile, online, errorInfo);
        }

        Re.Accounts.Account? account = null;
        HytaleProfile? profile = null;
        if (online)
        {
            if (accounts is null || !accounts.Available)
            {
                var errorInfo = new ProductError(
                    "hytale.accounts-unavailable",
                    "Online play needs the launcher account module; install the 'accounts' module "
                    + "and sign in.");
                return RefusedPlay(instance, profileId: null, online, errorInfo);
            }

            account = string.IsNullOrWhiteSpace(input.Account)
                ? await accounts.SelectedAsync(ct).ConfigureAwait(false)
                : await accounts.ResolveAsync(input.Account, ct).ConfigureAwait(false);
            if (account is null)
            {
                var errorInfo = new ProductError(
                    "hytale.account-missing",
                    "No Hytale account is selected.",
                    "rl account login hytale");
                return RefusedPlay(instance, profileId: null, online, errorInfo, accountId: null);
            }
        }
        else
        {
            profile = await game.ResolveProfileAsync(input.Profile, ct).ConfigureAwait(false);
        }

        var javaOverride = string.IsNullOrWhiteSpace(input.Java)
            ? null
            : Path.GetFullPath(input.Java.Trim());
        if (javaOverride is not null && !File.Exists(javaOverride))
        {
            var errorInfo = new ProductError(
                "hytale.java-missing",
                $"Java executable '{javaOverride}' does not exist.",
                "rl hytale java install --allow-download");
            return RefusedPlay(
                instance,
                profile?.Id,
                online,
                errorInfo,
                accountId: account?.Id);
        }

        var java = javaOverride ?? await game.JavaForAsync(instance, ct).ConfigureAwait(false);
        if (input.AllowLaunch)
        {
            var info = await game.Java.InspectAsync(java, ct).ConfigureAwait(false);
            if (!info.Compatible)
            {
                var errorInfo = new ProductError(
                    "hytale.java.incompatible",
                    $"Hytale needs Java 25 or newer; {info.Detail ?? "no usable Java was found"}.",
                    "rl hytale java install --allow-download");
                return RefusedPlay(
                    instance,
                    profile?.Id,
                    online,
                    errorInfo,
                    accountId: account?.Id);
            }
        }

        if (launchWorkflow is null)
        {
            var errorInfo = new ProductError(
                "hytale.launch-unavailable",
                "The platform launch workflow is not available in this build, so Hytale cannot "
                + "start through the supervised process path.");
            return RefusedPlay(
                instance,
                profile?.Id,
                online,
                errorInfo,
                accountId: account?.Id);
        }
        if (online && input.AllowLaunch && accountLaunchWorkflow is null)
        {
            var errorInfo = new ProductError(
                "hytale.account-launch-unavailable",
                "The host account launch workflow is not available, so Hytale cannot bind the "
                + "selected account's game-session material to this launch.",
                "rl account login hytale");
            return RefusedPlay(
                instance,
                profile?.Id,
                online,
                errorInfo,
                accountId: account?.Id);
        }

        var warnings = new List<string>();
        if (launchGate is not null && input.AllowLaunch)
        {
            LaunchGateDecision decision;
            try
            {
                decision = await launchGate
                    .PrepareLaunchAsync(HytaleGameStatus.EcosystemId, instance.Id, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var errorInfo = new ProductError(
                    "hytale.launch-gate-failed",
                    exception.Message,
                    Next: "rl hytale status");
                return RefusedPlay(
                    instance,
                    profile?.Id,
                    online,
                    errorInfo,
                    warnings,
                    account?.Id);
            }
            warnings.AddRange(decision.Warnings);
            if (!decision.Allowed)
            {
                var gateNext = string.IsNullOrWhiteSpace(decision.Next)
                    ? "rl hytale status"
                    : decision.Next;
                var reason = string.IsNullOrWhiteSpace(decision.BlockingReason)
                    ? "The platform launch gate blocked this launch."
                    : decision.BlockingReason;
                var failure = new ProductError(
                    "hytale.launch-blocked", reason, gateNext);
                List<ResultField> blockedFields =
                [
                    new("Error code", failure.Code),
                    new("Error", failure.Message),
                    .. warnings.Select(warning => new ResultField("Warning", warning)),
                    new("Next", gateNext),
                ];
                return new RichProductResult(
                    false,
                    blockedFields,
                    ProductPresentation.Panel("Hytale launch refused", blockedFields),
                    new HytalePlayView(
                        instance.Id,
                        profile?.Id ?? account!.Id,
                        Preview: false,
                        Started: false,
                        ExitCode: null,
                        Launch: "refused",
                        Online: online,
                        AccountId: account?.Id)
                    {
                        Warnings = warnings.ToArray(),
                        Next = gateNext,
                        Error = failure.Message,
                    })
                {
                    Error = failure,
                };
            }
        }

        var identity = account is null
            ? LaunchIdentity.Named(profile!.Id)
            : LaunchIdentity.Named(account.Id);
        var launchRequest = new ApplicationLaunchRequest(
            new LaunchTarget(instance.Id, HytalePlugin.Kind),
            Identity: identity,
            Executable: javaOverride,
            AllowLaunch: input.AllowLaunch,
            Offline: !online,
            Detach: input.Detach,
            Arguments: HytaleArguments.Split(input.Args));
        ApplicationLaunchResult result;
        if (online && input.AllowLaunch)
        {
            // The host derives the official session values, projects them to the placeholders
            // below and owns/disposes the lease; only placeholder names cross this boundary.
            var launched = await accountLaunchWorkflow!
                .LaunchAsync(
                    launchRequest,
                    new AccountLaunchMaterialRequest(
                        account!.Id,
                        HytaleAccounts.Capability,
                        Placeholders: new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["identity-token"] = HytaleLaunch.IdentityTokenPlaceholder,
                            ["session-token"] = HytaleLaunch.SessionTokenPlaceholder,
                        }),
                    ct)
                .ConfigureAwait(false);
            result = launched.Launch;
        }
        else
        {
            result = await launchWorkflow.LaunchAsync(launchRequest, ct).ConfigureAwait(false);
        }

        var description = result.Preview?.Description;
        var command = description is null ? "not described" : Command(description);
        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
            new("Session", online ? "online" : "offline"),
        };
        if (account is not null)
            fields.Add(new ResultField("Account", $"{account.Username} ({account.Id})"));
        else
            fields.Add(new ResultField("Profile", $"{profile!.Name} ({profile.Uuid})"));
        fields.Add(new ResultField("Launch", result.Approved ? "approved" : "preview"));
        fields.Add(new ResultField("Command", command));
        if (result.Started)
            fields.Add(new ResultField("Started", "yes"));
        if (result.SessionId is { } sessionId)
        {
            fields.Add(new ResultField("Session id", sessionId));
            fields.Add(new ResultField("Detached", result.Detached ? "yes" : "no"));
        }
        if (result.ExitCode is { } exit)
            fields.Add(new ResultField("Exit code", exit.ToString(CultureInfo.InvariantCulture)));
        if (result.Refusal is { } refusal)
        {
            fields.Add(new ResultField("Error code", refusal.Code));
            fields.Add(new ResultField("Refusal", refusal.Message));
        }
        if (result.Error is { } error)
            fields.Add(new ResultField("Error", error));
        if (result.Diagnostics is { } diagnostics)
            fields.Add(new ResultField("Diagnostics", diagnostics));
        fields.Add(new ResultField(
            "Caveat",
            result.Caveat
                ?? (online ? HytaleLaunch.OnlineCaveat : HytaleLaunch.OfflineCaveat)));
        if (!result.Approved)
            fields.Add(new ResultField("Consent", result.Consent));
        if (result.Recovered.Count > 0)
            fields.Add(new ResultField("Recovered", string.Join("; ", result.Recovered)));
        foreach (var warning in warnings)
            fields.Add(new ResultField("Warning", warning));
        var next = result.Refusal?.Next
            ?? (result.SessionId is { } launchedSession
                ? $"rl session logs {launchedSession}"
                : result.Approved
                    ? "rl hytale status"
                    : "rl hytale play --allow-launch");
        fields.Add(new ResultField("Next", next));

        var succeed = result.Succeeded;
        var title = online ? "Hytale online launch" : "Hytale offline launch";
        var view = succeed
            ? ProductPresentation.Panel(title, fields)
            : ProductPresentation.Panel(title + " refused", fields);
        var commandResult = new RichProductResult(
            succeed,
            fields,
            view,
            new HytalePlayView(
                instance.Id,
                profile?.Id ?? account!.Id,
                !input.AllowLaunch,
                result.Started,
                result.ExitCode,
                command,
                online,
                account?.Id,
                result.SessionId,
                result.Detached)
            {
                Warnings = warnings.ToArray(),
                Next = next,
                Error = result.Error ?? result.Refusal?.Message,
                Diagnostics = result.Diagnostics,
            });
        if (result.Refusal is { } launchRefusal)
        {
            return commandResult with
            {
                Error = new ProductError(launchRefusal.Code, launchRefusal.Message, launchRefusal.Next),
            };
        }
        if (succeed)
            return commandResult;
        var details = result.Diagnostics is null
            ? null
            : new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["diagnostics"] = result.Diagnostics,
            };
        return commandResult with
        {
            Error = new ProductError(
                "hytale.launch-failed",
                result.Error ?? "The Hytale launch did not succeed.",
                Details: details),
        };
    }

    /// <summary>A refused play result with the typed view and its continuation.</summary>
    private static ProductCommandResult RefusedPlay(
        HytaleInstance instance,
        string? profileId,
        bool online,
        ProductError error,
        IReadOnlyList<string>? warnings = null,
        string? accountId = null)
    {
        warnings ??= [];
        var fields = new List<ResultField>
        {
            new("Error code", error.Code),
            new("Error", error.Message),
        };
        if (!string.IsNullOrWhiteSpace(error.Next))
            fields.Add(new ResultField("Next", error.Next));
        fields.AddRange(warnings.Select(warning => new ResultField("Warning", warning)));
        return new ProductCommandResult(
            false,
            fields,
            new HytalePlayView(
                instance.Id,
                profileId ?? string.Empty,
                Preview: false,
                Started: false,
                ExitCode: null,
                Launch: "refused",
                Online: online,
                AccountId: accountId)
            {
                Warnings = warnings.ToArray(),
                Next = error.Next,
                Error = error.Message,
            })
        {
            Error = error,
        };
    }

    private async Task<ProductCommandResult> DiscoverAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var report = game.Discovery.Discover();
        var views = report.Installations.Select(HytaleInstallView.From).ToArray();
        var fields = views
            .Select(view => new ResultField(
                $"{view.DisplayName} ({view.Id})",
                $"{view.Kind}; {(view.Installed ? "installed" : "client missing")}; "
                + $"{view.Branch}; {view.Build ?? "latest"}; {view.GameDirectory}"))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Searched", string.Join(", ", report.Searched)));
        var table = ProductPresentation.Table(
            "Discovered Hytale installs",
            ["Id", "Kind", "Name", "Patchline", "Build", "Client", "Game directory"],
            views.Select(view => new[]
            {
                ProductPresentation.Cell(view.Id, Emphasis.Muted),
                ProductPresentation.Cell(view.Kind),
                ProductPresentation.Cell(view.DisplayName),
                ProductPresentation.Cell(view.Branch),
                ProductPresentation.Cell(view.Build ?? "latest", Emphasis.Muted),
                ProductPresentation.Cell(
                    view.Installed ? "installed" : "missing",
                    view.Installed ? Emphasis.Positive : Emphasis.Negative),
                ProductPresentation.Cell(DisplayText.Home(view.GameDirectory), Emphasis.Muted),
            }));
        return new RichProductResult(
            true,
            fields,
            table,
            new HytaleDiscoveryView(views, report.Searched));
    }

    private async Task<ProductCommandResult> InstancesAsync(CancellationToken ct)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var running = await game.RunningSessionsAsync(document, ct).ConfigureAwait(false);
        var play = await ReadPlayAsync(ct).ConfigureAwait(false);
        var views = InstanceViews(document.Instances, document, running, play, ct);
        if (views.Length == 0)
        {
            return ProductCommandResult.Success(
                "Instances",
                "none; run: rl hytale setup --name NAME")
                with { Payload = new HytaleInstanceList([]) };
        }
        var fields = views
            .Select(view => new ResultField(
                $"{view.Name} ({view.Id})",
                $"{view.Branch}; {view.Build ?? "latest"}; "
                + $"{(view.Installed ? "installed" : "client missing")}; "
                + $"{view.GameDirectory}"))
            .ToArray();
        var table = ProductPresentation.Table(
            "Hytale instances",
            [" ", "Name", "Id", "Patchline", "Build", "Client", "Running", "Mods", "Played"],
            views.Select(view => new[]
            {
                ProductPresentation.Cell(
                    view.Selected ? "\u25cf" : " ",
                    view.Selected ? Emphasis.Accent : Emphasis.Neutral),
                ProductPresentation.Cell(
                    view.Name,
                    view.Selected ? Emphasis.Accent : Emphasis.Neutral),
                ProductPresentation.Cell(view.Id, Emphasis.Muted),
                ProductPresentation.Cell(view.Branch),
                ProductPresentation.Cell(view.Build ?? "latest", Emphasis.Muted),
                ProductPresentation.Cell(
                    view.Installed ? "installed" : "missing",
                    view.Installed ? Emphasis.Positive : Emphasis.Negative),
                ProductPresentation.Cell(
                    view.Running ? "running" : "—",
                    view.Running ? Emphasis.Positive : Emphasis.Muted),
                ProductPresentation.Cell(
                    view.Mods.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
                ProductPresentation.Cell(Played(view.PlayedSeconds), Emphasis.Muted),
            }));
        return new RichProductResult(
            true,
            fields,
            table,
            new HytaleInstanceList(views));
    }

    private async Task<ProductCommandResult> AddInstanceAsync(
        HytaleInstanceAddInput input,
        CancellationToken ct)
    {
        var instance = await game.AddInstanceAsync(
            input.Name,
            input.Source,
            input.GameDirectory,
            input.UserData,
            input.Java,
            input.Isolated,
            ct).ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var play = await ReadPlayAsync(ct).ConfigureAwait(false);
        var view = View(instance, document, null, play, ct);
        return InstanceResult(view, "Hytale instance added");
    }

    private async Task<ProductCommandResult> ShowInstanceAsync(
        string reference,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(reference, ct).ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var play = await ReadPlayAsync(ct).ConfigureAwait(false);
        var view = View(instance, document, null, play, ct);
        return InstanceResult(view, view.Name);
    }

    private async Task<ProductCommandResult> UseInstanceAsync(
        string reference,
        CancellationToken ct)
    {
        var instance = await game.State.SelectInstanceAsync(reference, ct).ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var play = await ReadPlayAsync(ct).ConfigureAwait(false);
        var view = View(instance, document, null, play, ct);
        return InstanceResult(view, "Hytale instance selected");
    }

    private async Task<ProductCommandResult> RemoveInstanceAsync(
        HytaleInstanceRemoveInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Failure("Removing an instance needs --yes.");
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        await game.RemoveInstanceAsync(instance.Id, input.DeleteUserData, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
            new("Deleted user data", input.DeleteUserData ? "yes" : "no"),
            new("Next", "rl hytale instance list"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale instance removed", fields),
            new HytaleInstanceRemoveView(instance.Id, input.DeleteUserData));
    }

    private async Task<ProductCommandResult> JavaAsync(
        HytaleInstanceJavaInput input,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        if (input.Auto && !string.IsNullOrWhiteSpace(input.Java))
            return ProductCommandResult.Failure("Use --java or --auto, not both.");
        if (input.Auto)
        {
            instance = await game.State.SetInstanceJavaAsync(instance.Id, javaExecutable: null, ct)
                .ConfigureAwait(false);
        }
        else if (!string.IsNullOrWhiteSpace(input.Java))
        {
            instance = await game.State.SetInstanceJavaAsync(instance.Id, input.Java, ct)
                .ConfigureAwait(false);
        }
        var java = await game.JavaForAsync(instance, ct).ConfigureAwait(false);
        var info = await game.Java.InspectAsync(java, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
            new("Java", java ?? "not found"),
            new("Exists", info.Exists ? "yes" : "no"),
            new("Major", info.Major?.ToString(CultureInfo.InvariantCulture) ?? "unknown"),
            new("Compatible", info.Compatible ? "yes" : "no"),
            new("Detail", info.Detail ?? "—"),
            new("Next", info.Compatible
                ? "rl hytale play --allow-launch"
                : "rl hytale instance java NAME --java /path/to/java25"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale Java", fields),
            new HytaleJavaView(
                instance.Id,
                java,
                info.Exists,
                info.Compatible,
                info.Major,
                info.Detail));
    }

    private async Task<ProductCommandResult> ProfilesAsync(CancellationToken ct)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var views = document.Profiles
            .Select(profile => HytaleProfileView.From(profile, document))
            .ToArray();
        if (views.Length == 0)
        {
            return ProductCommandResult.Success(
                "Profiles",
                "none; run: rl hytale profile create NAME")
                with { Payload = new HytaleProfileList([]) };
        }
        var fields = views
            .Select(view => new ResultField(
                $"{view.Name} ({view.Id})",
                $"{view.Uuid}{(view.Selected ? "; selected" : string.Empty)}"))
            .ToArray();
        var table = ProductPresentation.Table(
            "Hytale offline profiles",
            [" ", "Name", "Id", "UUID"],
            views.Select(view => new[]
            {
                ProductPresentation.Cell(
                    view.Selected ? "\u25cf" : " ",
                    view.Selected ? Emphasis.Accent : Emphasis.Neutral),
                ProductPresentation.Cell(
                    view.Name,
                    view.Selected ? Emphasis.Accent : Emphasis.Neutral),
                ProductPresentation.Cell(view.Id, Emphasis.Muted),
                ProductPresentation.Cell(view.Uuid, Emphasis.Muted),
            }));
        return new RichProductResult(true, fields, table, new HytaleProfileList(views));
    }

    private async Task<ProductCommandResult> CreateProfileAsync(
        HytaleProfileCreateInput input,
        CancellationToken ct)
    {
        var profile = await game.State.AddProfileAsync(input.Name, input.Uuid, select: true, ct)
            .ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var view = HytaleProfileView.From(profile, document);
        var fields = ProfileFields(view);
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale offline profile", fields),
            view);
    }

    private async Task<ProductCommandResult> UseProfileAsync(
        string reference,
        CancellationToken ct)
    {
        var profile = await game.State.SelectProfileAsync(reference, ct).ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var view = HytaleProfileView.From(profile, document);
        var fields = ProfileFields(view);
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale offline profile", fields),
            view);
    }

    private async Task<ProductCommandResult> DeleteProfileAsync(
        HytaleProfileDeleteInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Failure("Deleting a profile needs --yes.");
        var profile = await game.ResolveProfileAsync(input.Profile, ct).ConfigureAwait(false);
        await game.State.RemoveProfileAsync(profile.Id, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Profile", $"{profile.Name} ({profile.Id})"),
            new("Deleted", "yes"),
            new("Next", "rl hytale profile list"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale profile deleted", fields),
            new HytaleProfileDeleteView(profile.Id));
    }

    private async Task<ProductCommandResult> ModsAsync(
        HytaleModsListInput input,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var mods = await _mods.ListAsync(instance.Id, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(input.Query))
        {
            var query = input.Query.Trim();
            mods = mods.Where(mod =>
                mod.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || mod.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                || mod.File.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (mod.Author?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                .ToArray();
        }

        var state = input.State?.Trim().ToLowerInvariant() ?? "all";
        mods = state switch
        {
            "all" => mods,
            "enabled" => mods.Where(mod => mod.Enabled).ToArray(),
            "disabled" => mods.Where(mod => !mod.Enabled).ToArray(),
            _ => throw new HytaleException("Use --state all, enabled or disabled."),
        };
        return ModsResult(instance, mods);
    }

    private async Task<ProductCommandResult> AddModAsync(
        HytaleModsAddInput input,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        using var staged = await HytaleSelectedFiles
            .StageAsync(selectedFiles, input.Path, stagingRoot, ct)
            .ConfigureAwait(false);
        var added = await _mods.AddAsync(instance.Id, staged.Path, input.AllowWrite, ct)
            .ConfigureAwait(false);
        var mods = await _mods.ListAsync(instance.Id, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
            new("Added", added.File),
            new("Manifest", added.Readable ? "readable" : "not readable; file kept as-is"),
            new("Next", "enable the mod for a world in Hytale's world settings"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale mod added", fields),
            new HytaleModList(instance.Id, mods));
    }

    private async Task<ProductCommandResult> WorldsAsync(
        string? instanceReference,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        var worlds = (await _worlds.ListAsync(instance.Id, ct).ConfigureAwait(false))
            .OrderByDescending(world => world.LastWrite)
            .ThenBy(world => world.Name, StringComparer.Ordinal)
            .ToArray();
        var fields = worlds
            .Select(world => new ResultField(
                world.Name,
                $"{world.LastWrite?.ToString("u", CultureInfo.InvariantCulture) ?? "—"}; "
                + $"{Size(world.SizeBytes)}"
                + (world.PreviewPath is null ? string.Empty : "; preview")))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Worlds", "none"));
        var table = ProductPresentation.Table(
            "Hytale worlds",
            ["Name", "Last write", "Size", "Preview"],
            worlds.Select(world => new[]
            {
                ProductPresentation.Cell(world.Name),
                ProductPresentation.Cell(
                    world.LastWrite?.ToString("u", CultureInfo.InvariantCulture) ?? "—",
                    Emphasis.Muted),
                ProductPresentation.Cell(Size(world.SizeBytes), Emphasis.Muted),
                ProductPresentation.Cell(
                    world.PreviewPath is null ? "—" : "available",
                    world.PreviewPath is null ? Emphasis.Muted : Emphasis.Positive),
            }));
        return new RichProductResult(
            true,
            fields,
            table,
            new HytaleWorldList(instance.Id, worlds));
    }

    private async Task<ProductCommandResult> ImportHyprismAsync(CancellationToken ct)
    {
        var result = await game.ImportHyprismAsync(ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Instances added", result.InstancesAdded.ToString(CultureInfo.InvariantCulture)),
            new("Instances skipped", result.InstancesSkipped.ToString(CultureInfo.InvariantCulture)),
            new("Profiles added", result.ProfilesAdded.ToString(CultureInfo.InvariantCulture)),
            new("Profiles skipped", result.ProfilesSkipped.ToString(CultureInfo.InvariantCulture)),
            new("Roots", result.Roots.Count == 0 ? "none" : string.Join(", ", result.Roots)),
            new("Next", "rl hytale status"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("HyPrism import", fields),
            new HytaleImportView(
                result.InstancesAdded,
                result.InstancesSkipped,
                result.ProfilesAdded,
                result.ProfilesSkipped,
                result.Roots));
    }

    private async Task<ProductCommandResult> DoctorAsync(CancellationToken ct)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var selected = status.SelectedInstance;
        var assets = selected is null
            ? status.Discovery.Preferred?.HasAssets ?? false
            : Directory.Exists(HytaleLayout.AssetsDirectory(selected.GameDirectory))
                || File.Exists(HytaleLayout.AssetsArchive(selected.GameDirectory));
        var java = await game.Java.InspectAsync(status.JavaExecutable, ct).ConfigureAwait(false);
        var play = await ReadPlayAsync(ct).ConfigureAwait(false);
        var instances = InstanceViews(
            document.Instances, document, status.RunningSessions, play, ct);
        var profiles = document.Profiles
            .Select(profile => HytaleProfileView.From(profile, document))
            .ToArray();
        var discovery = DiscoveryView(status.Discovery);
        var fields = new List<ResultField>
        {
            new("Discovery", $"{status.Discovery.Installations.Count} install(s), "
                + $"{status.Discovery.Searched.Count} root(s) searched"),
            new("Client", status.ClientInstalled ? "installed" : "missing"),
            new("Assets", assets ? "present" : "missing"),
            new("Java", java.Exists
                ? $"{java.Detail ?? "present"}{(java.Compatible ? string.Empty : "; needs Java 25")}"
                : "not found"),
            new("Instances", instances.Length.ToString(CultureInfo.InvariantCulture)),
            new("Profiles", profiles.Length.ToString(CultureInfo.InvariantCulture)),
            new("Selected instance", status.SelectedInstanceId ?? "none"),
            new("Selected profile", status.SelectedProfileId ?? "none"),
            new("Running", status.Running ? "yes" : "no"),
            new("Next", status.Next),
        };
        foreach (var root in status.Discovery.Searched)
            fields.Add(new ResultField("Searched", DisplayText.Home(root)));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale diagnostics", fields),
            new HytaleDoctorView(
                discovery,
                instances,
                profiles,
                status.SelectedInstanceId,
                status.SelectedProfileId,
                status.ClientInstalled,
                assets,
                status.JavaExecutable,
                java.Exists,
                java.Compatible,
                java.Major,
                status.Running,
                status.Next));
    }

    private ProductCommandResult InstanceResult(HytaleInstanceView view, string title)
    {
        var fields = InstanceFields(view);
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel(title, fields),
            view);
    }

    private ProductCommandResult ModsResult(
        HytaleInstance instance,
        IReadOnlyList<HytaleModInfo> mods)
    {
        if (mods.Count == 0)
        {
            return new RichProductResult(
                true,
                [new ResultField("Mods", "none")],
                ProductPresentation.Panel(
                    "Hytale mods",
                    [new ResultField("Instance", $"{instance.Name} ({instance.Id})"),
                     new ResultField("Mods", "none")]),
                new HytaleModList(instance.Id, []));
        }
        var fields = mods
            .Select(mod => new ResultField(
                mod.Title,
                $"{mod.Id}; {mod.Version}; {mod.File}"
                + (mod.Author is null ? string.Empty : $"; by {mod.Author}")
                + (mod.ReleaseType is null ? string.Empty : $"; {mod.ReleaseType}")
                + (mod.Enabled ? string.Empty : "; disabled")
                + (mod.Readable ? string.Empty : "; no manifest")))
            .ToArray();
        var table = ProductPresentation.Table(
            "Hytale mods",
            ["File", "Title", "Id", "Version", "Author", "Release", "Enabled", "Manifest"],
            mods.Select(mod => new[]
            {
                ProductPresentation.Cell(mod.File),
                ProductPresentation.Cell(mod.Title),
                ProductPresentation.Cell(mod.Id, Emphasis.Muted),
                ProductPresentation.Cell(mod.Version, Emphasis.Muted),
                ProductPresentation.Cell(mod.Author ?? "—", Emphasis.Muted),
                ProductPresentation.Cell(mod.ReleaseType ?? "—", Emphasis.Muted),
                ProductPresentation.Cell(
                    mod.Enabled ? "yes" : "no",
                    mod.Enabled ? Emphasis.Positive : Emphasis.Warning),
                ProductPresentation.Cell(
                    mod.Readable ? "readable" : "missing",
                    mod.Readable ? Emphasis.Positive : Emphasis.Warning),
            }));
        return new RichProductResult(
            true,
            fields,
            table,
            new HytaleModList(instance.Id, mods));
    }

    private HytaleInstanceView[] InstanceViews(
        IReadOnlyList<HytaleInstance> instances,
        HytaleStateDocument document,
        IReadOnlyList<PlaySession>? running,
        GameStats? play,
        CancellationToken ct)
    {
        var views = new List<HytaleInstanceView>(instances.Count);
        foreach (var instance in instances)
        {
            ct.ThrowIfCancellationRequested();
            views.Add(View(instance, document, running, play, ct));
        }
        return [.. views];
    }

    private HytaleInstanceView View(
        HytaleInstance instance,
        HytaleStateDocument document,
        IReadOnlyList<PlaySession>? running,
        GameStats? play,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var mods = _mods.List(instance);
        var worlds = _worlds.Count(instance);
        var instanceStats = play?.Instances.FirstOrDefault(item =>
            string.Equals(item.InstanceId, instance.Id, StringComparison.Ordinal));
        var session = running?.FirstOrDefault(item => string.Equals(
            item.InstanceId, instance.Id, StringComparison.Ordinal));
        return HytaleInstanceView.From(
            instance, document, mods.Count, worlds, instanceStats, session);
    }

    /// <summary>Reads the ledger once for the whole command. The platform owns the projection;
    /// a broken ledger falls back to the instance's legacy counter.</summary>
    private async Task<GameStats?> ReadPlayAsync(CancellationToken ct)
    {
        if (stats is null)
            return null;
        try
        {
            return await GameStatusPlayProjection.ReadGameAsync(
                stats, HytaleGameStatus.EcosystemId, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private static HytaleDiscoveryView DiscoveryView(HytaleDiscoveryReport report) =>
        new(report.Installations.Select(HytaleInstallView.From).ToArray(), report.Searched);

    private static List<ResultField> ProfileFields(HytaleProfileView view) =>
    [
        new("Profile", $"{view.Name} ({view.Id})"),
        new("UUID", view.Uuid),
        new("Selected", view.Selected ? "yes" : "no"),
        new("Next", "rl hytale play --allow-launch"),
    ];

    private static List<ResultField> InstanceFields(HytaleInstanceView view) =>
    [
        new("Instance", $"{view.Name} ({view.Id})"),
        new("Source", view.Source),
        new("Game", view.GameDirectory),
        new("User data", DisplayText.Home(view.UserDataDirectory)),
        new("Owned data", view.OwnsUserData ? "yes" : "no; borrowed"),
        new("Patchline", view.Branch),
        new("Build", view.Build ?? "latest"),
        new("Version", view.VersionName ?? "—"),
        new("Java", DisplayText.Home(view.JavaExecutable)),
        new("Mods", view.Mods.ToString(CultureInfo.InvariantCulture)),
        new("Worlds", view.Worlds.ToString(CultureInfo.InvariantCulture)),
        new("Played", Played(view.PlayedSeconds)),
        new("Last played", view.LastPlayed?.ToString("u", CultureInfo.InvariantCulture) ?? "never"),
        new("Description", view.Description ?? "—"),
        new("Icon", view.IconPath is null ? "—" : DisplayText.Home(view.IconPath)),
        new("Running", view.Running
            ? $"yes; session {view.SessionId}"
            : "no"),
        new("Environment", view.Environment is null || view.Environment.Count == 0
            ? "—"
            : string.Join(", ", view.Environment.Select(pair => $"{pair.Key}={pair.Value}"))),
    ];

    private static string Command(LaunchDescription description) =>
        string.Join(
            ' ',
            new[] { Quote(description.Executable) }.Concat(description.Arguments.Select(Quote)));

    private static string Quote(string value) =>
        value.Length > 0 && value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '/' or '\\' or '.' or '-' or '_' or ':' or '=' or '@' or '+')
            ? value
            : "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string Played(long seconds) => DisplayText.Playtime(seconds);

    private static string Size(long? bytes) => bytes switch
    {
        null or < 0 => "—",
        < 1024 => $"{bytes} B",
        < 1024L * 1024 => $"{bytes.Value / 1024.0:0.#} KiB",
        < 1024L * 1024 * 1024 => $"{bytes.Value / (1024.0 * 1024):0.#} MiB",
        _ => $"{bytes.Value / (1024.0 * 1024 * 1024):0.#} GiB",
    };
}

/// <summary>Maps the module's exceptions to the stable <see cref="ProductError"/> a surface reads.
/// The message stays the human diagnostic; the code is what a GUI or script branches on.</summary>
internal static class HytaleProductError
{
    public static ProductError Map(Exception exception) => exception switch
    {
        ContentException content => new(content.Code, content.Message),
        ContentUpdateException update => new(update.Code, update.Message),
        GameUpdateException game => new(game.Code, game.Message),
        GameTargetException target => new(target.Code, target.Message),
        HytaleInstanceNotFoundException missing => new(
            "hytale.instance.not-found", missing.Message, "rl hytale instance list"),
        HytaleInstanceNameConflictException conflict => new(
            "hytale.instance.name-conflict", conflict.Message, "rl hytale instance list"),
        HytaleInstanceAmbiguousException ambiguous => new(
            "hytale.instance.ambiguous", ambiguous.Message, "rl hytale instance list"),
        HytaleProfileNotFoundException missing => new(
            "hytale.profile.not-found", missing.Message, "rl hytale profile list"),
        HytaleProfileNameConflictException conflict => new(
            "hytale.profile.name-conflict", conflict.Message, "rl hytale profile list"),
        HytaleProfileAmbiguousException ambiguous => new(
            "hytale.profile.ambiguous", ambiguous.Message, "rl hytale profile list"),
        HytalePatchException patch => new(
            "hytale.patch.failed", patch.Message, "rl hytale update --allow-download"),
        HytaleInstallException install => new(
            "hytale.install.failed", install.Message, "rl hytale install --allow-download"),
        HytaleCatalogException catalog => new("hytale.catalog.failed", catalog.Message),
        HytaleException hytale => new("hytale.failed", hytale.Message),
        IOException or UnauthorizedAccessException => new("hytale.io.failed", exception.Message),
        _ => new("hytale.failed", exception.Message),
    };
}
