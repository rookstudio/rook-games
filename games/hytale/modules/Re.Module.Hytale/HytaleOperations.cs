using System.Diagnostics;
using System.Globalization;
using Re.Abi;
using Re.Application;
using Re.Application.Launching;
using Re.Eco.Hytale;
using Re.Vocab.Core;

namespace Re.Module.Hytale;

/// <summary>Turns local Hytale facts and requests into the shared product result shape. No terminal
/// code lives here: the flat fields stay the plain-text truth and the typed payloads are what a
/// machine surface reads.</summary>
internal sealed class HytaleOperations(
    HytaleGame game,
    HytaleLaunch launch,
    HytaleInstaller installer,
    HytaleMirrors mirrors,
    LaunchWorkflow? launchWorkflow,
    bool machineReadable = false,
    IProgress<OperationProgress>? progress = null) : IHytaleOperations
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
                    await ModsAsync(value.Instance, ct),
                ("hytale.mods.add", HytaleModsAddInput value) =>
                    await AddModAsync(value, ct),
                ("hytale.mods.remove", HytaleModsRemoveInput value) =>
                    await RemoveModAsync(value, ct),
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
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> StatusAsync(CancellationToken ct)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var instances = await InstanceViewsAsync(status.Instances, document, ct)
            .ConfigureAwait(false);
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
            new("User data", selected is null ? "—" : HomePath(selected.UserDataDirectory)),
            new("Java", status.JavaFound ? HomePath(status.JavaExecutable) : "not found"),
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
                        HomePath(selected?.GameDirectory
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
                        HomePath(selected?.UserDataDirectory)),
                    ProductPresentation.Fact(
                        FetchIcon.Java,
                        "Java 25",
                        status.JavaFound
                            ? HomePath(status.JavaExecutable)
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
            new("User data", HomePath(instance.UserDataDirectory)),
            new("Java", instance.JavaExecutable is null
                ? "not found; install Java 25"
                : HomePath(instance.JavaExecutable)),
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
        if (!string.IsNullOrWhiteSpace(input.Mirror))
            return await InstallMirrorAsync(input, ct);

        if (!string.IsNullOrWhiteSpace(input.Version))
            return ProductCommandResult.Refusal(
                "hytale.version-without-mirror",
                "--version selects a mirror build; add --mirror NAME.");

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

        if (archive is null && !context.CanPrompt)
        {
            return ProductCommandResult.Refusal(
                "hytale.sign-in-required",
                "The official Hytale download needs an interactive device-code sign-in. Run this "
                + "command in a terminal, or use --archive for an offline package.");
        }

        try
        {
            var result = await installer.InstallAsync(
                new HytaleInstallRequest(input.Patchline, archive, input.Force),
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
            var fields = new List<ResultField>
            {
                new("Version", result.Version),
                new("Patchline", result.Patchline),
                new("Game", result.GameDirectory),
                new("Client", result.ClientExecutable),
                new("Assets", result.HasAssets ? "present" : "missing"),
                new("Archive", HomePath(result.ArchivePath)),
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
                    result.ArchiveBytes));
        }
        catch (HytaleInstallException exception)
        {
            return ProductCommandResult.Failure(exception.Message);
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
            var fields = new List<ResultField>
            {
                new("Mirror", $"{mirror.Name} ({mirror.Id})"),
                new("Version", result.Version),
                new("Patchline", result.Patchline),
                new("Game", result.GameDirectory),
                new("Client", result.ClientExecutable),
                new("Assets", result.HasAssets ? "present" : "missing"),
                new("Archive", HomePath(result.ArchivePath)),
                new("Next", "rl hytale setup --name <name>"),
            };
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
                    result.ArchiveBytes));
        }
        catch (HytaleInstallException exception)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> AddMirrorAsync(
        HytaleMirrorAddInput input,
        CancellationToken ct)
    {
        var remote = Uri.TryCreate(input.Source.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        if (remote && !input.AllowDownload)
        {
            return ProductCommandResult.Refusal(
                "hytale.mirror-download-consent",
                "Loading a mirror descriptor from a URL needs --allow-download.");
        }

        try
        {
            var descriptor = await installer.LoadMirrorDescriptorAsync(
                input.Source,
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
            return ProductCommandResult.Failure(exception.Message);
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
            return ProductCommandResult.Failure(exception.Message);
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
        var profile = await game.ResolveProfileAsync(input.Profile, ct).ConfigureAwait(false);
        var javaOverride = string.IsNullOrWhiteSpace(input.Java)
            ? null
            : Path.GetFullPath(input.Java.Trim());
        if (javaOverride is not null && !File.Exists(javaOverride))
            return ProductCommandResult.Failure($"Java executable '{javaOverride}' does not exist.");

        var java = javaOverride ?? await game.JavaForAsync(instance, ct).ConfigureAwait(false);
        if (input.AllowLaunch)
        {
            var info = await game.Java.InspectAsync(java, ct).ConfigureAwait(false);
            if (!info.Compatible)
            {
                return ProductCommandResult.Failure(
                    $"Hytale needs Java 25 or newer; {info.Detail ?? "no usable Java was found"}. "
                    + "Install Java 25, or run: rl hytale instance java NAME --java "
                    + "/path/to/java25");
            }
        }

        if (launchWorkflow is null)
        {
            return ProductCommandResult.Refusal(
                "hytale.launch-unavailable",
                "The platform launch workflow is not available in this build, so Hytale cannot "
                + "start through the supervised process path.");
        }

        launch.SetOverrides(HytaleArguments.Split(input.Args), javaOverride);
        try
        {
            ApplicationLaunchResult result;
            var stopwatch = Stopwatch.StartNew();
            try
            {
                result = await launchWorkflow.LaunchAsync(
                    new ApplicationLaunchRequest(
                        new LaunchTarget(instance.Id, HytalePlugin.Kind),
                        Identity: profile.Id,
                        AllowLaunch: input.AllowLaunch,
                        Offline: true),
                    ct).ConfigureAwait(false);
            }
            finally
            {
                stopwatch.Stop();
            }

            if (result.Started)
            {
                await game.State.RecordPlayAsync(instance.Id, stopwatch.Elapsed, ct)
                    .ConfigureAwait(false);
            }

            var description = result.Preview?.Description;
            var command = description is null ? "not described" : Command(description);
            var fields = new List<ResultField>
            {
                new("Instance", $"{instance.Name} ({instance.Id})"),
                new("Profile", $"{profile.Name} ({profile.Uuid})"),
                new("Launch", result.Approved ? "approved" : "preview"),
                new("Command", command),
            };
            if (result.Started)
                fields.Add(new ResultField("Started", "yes"));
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
            fields.Add(new ResultField("Caveat", result.Caveat ?? HytaleLaunch.OfflineCaveat));
            if (!result.Approved)
                fields.Add(new ResultField("Consent", result.Consent));
            if (result.Recovered.Count > 0)
                fields.Add(new ResultField("Recovered", string.Join("; ", result.Recovered)));
            fields.Add(new ResultField(
                "Next",
                result.Refusal?.Next
                    ?? (result.Approved ? "rl hytale status" : "rl hytale play --allow-launch")));

            var succeed = result.Succeeded;
            var view = succeed
                ? ProductPresentation.Panel("Hytale offline launch", fields)
                : ProductPresentation.Panel("Hytale offline launch refused", fields);
            var commandResult = new RichProductResult(
                succeed,
                fields,
                view,
                new HytalePlayView(
                    instance.Id,
                    profile.Id,
                    !input.AllowLaunch,
                    result.Started,
                    result.ExitCode,
                    command));
            return result.Refusal is { } launchRefusal
                ? commandResult with
                {
                    Error = new ProductError(launchRefusal.Code, launchRefusal.Message, launchRefusal.Next),
                }
                : commandResult;
        }
        finally
        {
            launch.ClearOverrides();
        }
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
                ProductPresentation.Cell(HomePath(view.GameDirectory), Emphasis.Muted),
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
        var views = await InstanceViewsAsync(document.Instances, document, ct)
            .ConfigureAwait(false);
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
            [" ", "Name", "Id", "Patchline", "Build", "Client", "Mods", "Played"],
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
        var view = await ViewAsync(instance, document, ct).ConfigureAwait(false);
        return InstanceResult(view, "Hytale instance added");
    }

    private async Task<ProductCommandResult> ShowInstanceAsync(
        string reference,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(reference, ct).ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var view = await ViewAsync(instance, document, ct).ConfigureAwait(false);
        return InstanceResult(view, view.Name);
    }

    private async Task<ProductCommandResult> UseInstanceAsync(
        string reference,
        CancellationToken ct)
    {
        var instance = await game.State.SelectInstanceAsync(reference, ct).ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var view = await ViewAsync(instance, document, ct).ConfigureAwait(false);
        return InstanceResult(view, "Hytale instance selected");
    }

    private async Task<ProductCommandResult> RemoveInstanceAsync(
        HytaleInstanceRemoveInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Failure("Removing an instance needs --yes.");
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        await game.State.RemoveInstanceAsync(instance.Id, input.DeleteUserData, ct)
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
        string? instanceReference,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        var mods = await _mods.ListAsync(instance.Id, ct).ConfigureAwait(false);
        return ModsResult(instance, mods);
    }

    private async Task<ProductCommandResult> AddModAsync(
        HytaleModsAddInput input,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var added = await _mods.AddAsync(instance.Id, input.Path, input.AllowWrite, ct)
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

    private async Task<ProductCommandResult> RemoveModAsync(
        HytaleModsRemoveInput input,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        await _mods.RemoveAsync(instance.Id, input.File, input.Yes, ct).ConfigureAwait(false);
        var mods = await _mods.ListAsync(instance.Id, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
            new("Removed", input.File),
            new("Next", "rl hytale mods list"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale mod removed", fields),
            new HytaleModList(instance.Id, mods));
    }

    private async Task<ProductCommandResult> WorldsAsync(
        string? instanceReference,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        var worlds = await _worlds.ListAsync(instance.Id, ct).ConfigureAwait(false);
        var fields = worlds
            .Select(world => new ResultField(
                world.Name,
                world.LastWrite?.ToString("u", CultureInfo.InvariantCulture) ?? "—"))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Worlds", "none"));
        var table = ProductPresentation.Table(
            "Hytale worlds",
            ["Name", "Last write"],
            worlds.Select(world => new[]
            {
                ProductPresentation.Cell(world.Name),
                ProductPresentation.Cell(
                    world.LastWrite?.ToString("u", CultureInfo.InvariantCulture) ?? "—",
                    Emphasis.Muted),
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
        var instances = await InstanceViewsAsync(document.Instances, document, ct)
            .ConfigureAwait(false);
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
            fields.Add(new ResultField("Searched", HomePath(root)));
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
                + (mod.Readable ? string.Empty : "; no manifest")))
            .ToArray();
        var table = ProductPresentation.Table(
            "Hytale mods",
            ["File", "Title", "Id", "Version", "Manifest"],
            mods.Select(mod => new[]
            {
                ProductPresentation.Cell(mod.File),
                ProductPresentation.Cell(mod.Title),
                ProductPresentation.Cell(mod.Id, Emphasis.Muted),
                ProductPresentation.Cell(mod.Version, Emphasis.Muted),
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

    private async Task<HytaleInstanceView[]> InstanceViewsAsync(
        IReadOnlyList<HytaleInstance> instances,
        HytaleStateDocument document,
        CancellationToken ct)
    {
        var views = new List<HytaleInstanceView>(instances.Count);
        foreach (var instance in instances)
        {
            ct.ThrowIfCancellationRequested();
            views.Add(await ViewAsync(instance, document, ct).ConfigureAwait(false));
        }
        return [.. views];
    }

    private Task<HytaleInstanceView> ViewAsync(
        HytaleInstance instance,
        HytaleStateDocument document,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var mods = _mods.List(instance);
        var worlds = _worlds.List(instance);
        return Task.FromResult(
            HytaleInstanceView.From(instance, document, mods.Count, worlds.Count));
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
        new("User data", HomePath(view.UserDataDirectory)),
        new("Owned data", view.OwnsUserData ? "yes" : "no; borrowed"),
        new("Patchline", view.Branch),
        new("Build", view.Build ?? "latest"),
        new("Version", view.VersionName ?? "—"),
        new("Java", HomePath(view.JavaExecutable)),
        new("Mods", view.Mods.ToString(CultureInfo.InvariantCulture)),
        new("Worlds", view.Worlds.ToString(CultureInfo.InvariantCulture)),
        new("Played", Played(view.PlayedSeconds)),
        new("Last played", view.LastPlayed?.ToString("u", CultureInfo.InvariantCulture) ?? "never"),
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

    private static string Played(long seconds)
    {
        if (seconds <= 0)
            return "0m";
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}h {span.Minutes}m"
            : $"{span.Minutes}m";
    }

    private static string? HomePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            return path;
        home = Path.TrimEndingDirectorySeparator(home);
        if (string.Equals(path, home, StringComparison.Ordinal))
            return "~";
        var prefix = home + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal)
            ? "~" + path[home.Length..]
            : path;
    }
}
