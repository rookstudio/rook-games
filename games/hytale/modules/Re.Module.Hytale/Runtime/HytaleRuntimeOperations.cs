using System.Globalization;
using Re.Abi;
using Re.Eco.Hytale;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Hytale;

/// <summary>The managed-runtime and instance-package use cases exposed to the <c>rl hytale</c>
/// surface.</summary>
public interface IHytaleRuntimeOperations : IProductOperations;

/// <summary>A managed Java runtime as a machine surface reads it.</summary>
public sealed record HytaleRuntimeView(
    string Version,
    string JavaExecutable,
    string Os,
    string Arch,
    bool Installed);

/// <summary>One exported package as a machine surface reads it.</summary>
public sealed record HytalePackageExportView(
    string Kind,
    string Format,
    string Destination,
    int Files,
    long Bytes);

/// <summary>One imported package as a machine surface reads it.</summary>
public sealed record HytalePackageImportView(
    string Format,
    string Kind,
    bool Registered,
    string? InstanceId,
    string? InstanceName,
    string GameDirectory,
    string? UserDataDirectory,
    bool ClientInstalled,
    int Files,
    string Next);

/// <summary>Turns runtime and package requests into the shared product result shape: flat fields
/// for plain text and a typed payload for a machine surface.</summary>
internal sealed class HytaleRuntimeOperations : IHytaleRuntimeOperations
{
    private readonly HytaleRuntimeProvisioner _runtime;
    private readonly HytaleInstancePackage _packages;

    public HytaleRuntimeOperations(
        HytaleRuntimeProvisioner runtime,
        HytaleInstancePackage packages)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _packages = packages ?? throw new ArgumentNullException(nameof(packages));
    }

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
                ("hytale.java.install", HytaleJavaInstallInput value) =>
                    await InstallJavaAsync(value, ct),
                ("hytale.instance.export", HytaleInstanceExportInput value) =>
                    await ExportAsync(value, ct),
                ("hytale.instance.import", HytaleInstanceImportInput value) =>
                    await ImportAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Hytale runtime operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failed(HytaleProductError.Map(exception));
        }
    }

    private async Task<ProductCommandResult> InstallJavaAsync(
        HytaleJavaInstallInput input,
        CancellationToken ct)
    {
        if (!input.AllowDownload)
        {
            return ProductCommandResult.Refusal(
                "hytale.java.download-consent",
                "Installing a Java runtime downloads Eclipse Temurin 25 from Adoptium; re-run "
                + "with --allow-download.");
        }

        var runtime = await _runtime
            .InstallAsync(input.Instance, input.AllowDownload, progress: null, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Version", runtime.Version),
            new("Java", runtime.JavaExecutable),
            new("OS", runtime.Os),
            new("Arch", runtime.Arch),
            new("Installed", runtime.Installed ? "yes" : "no"),
            new("Next", "rl hytale play --allow-launch"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale Java runtime", fields),
            new HytaleRuntimeView(
                runtime.Version,
                runtime.JavaExecutable,
                runtime.Os,
                runtime.Arch,
                runtime.Installed));
    }

    private async Task<ProductCommandResult> ExportAsync(
        HytaleInstanceExportInput input,
        CancellationToken ct)
    {
        if (!input.AllowWrite)
        {
            return ProductCommandResult.Refusal(
                "hytale.package.write-consent",
                "Exporting a package writes a file; re-run with --allow-write.");
        }

        if (!TryKind(input.Mode, out var kind))
        {
            return ProductCommandResult.Refusal(
                "hytale.package.mode",
                $"'{input.Mode}' is not a package mode; use build, game or modpack.");
        }

        if (!TryFormat(input.Format, out var format))
        {
            return ProductCommandResult.Refusal(
                "hytale.package.format",
                $"'{input.Format}' is not a package format; use json or zip.");
        }

        var result = await _packages
            .ExportAsync(input.Instance, input.To, kind, format, input.AllowWrite, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Instance", input.Instance.Trim()),
            new("Kind", result.Kind),
            new("Format", result.Format),
            new("Destination", result.Destination),
            new("Files", result.Files.ToString(CultureInfo.InvariantCulture)),
            new("Bytes", result.Bytes.ToString(CultureInfo.InvariantCulture)),
            new("Next", $"rl hytale instance import {Quote(result.Destination)} --allow-write"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale package exported", fields),
            new HytalePackageExportView(
                result.Kind,
                result.Format,
                result.Destination,
                result.Files,
                result.Bytes));
    }

    private async Task<ProductCommandResult> ImportAsync(
        HytaleInstanceImportInput input,
        CancellationToken ct)
    {
        if (!input.AllowWrite)
        {
            return ProductCommandResult.Refusal(
                "hytale.package.write-consent",
                "Importing a package writes instances; re-run with --allow-write.");
        }

        var result = await _packages
            .ImportAsync(
                input.Path,
                input.Name,
                input.Instance,
                input.AllowWrite,
                input.AllowDownload,
                ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Format", result.Format),
            new("Kind", result.Kind),
            new("Registered", result.Registered ? "yes" : "no"),
            new("Instance", result.InstanceName is null
                ? "\u2014"
                : $"{result.InstanceName} ({result.InstanceId})"),
            new("Game", result.GameDirectory),
            new("User data", result.UserDataDirectory ?? "\u2014"),
            new("Client", result.ClientInstalled ? "installed" : "missing"),
            new("Files", result.Files.ToString(CultureInfo.InvariantCulture)),
            new("Next", result.Next),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale package imported", fields),
            new HytalePackageImportView(
                result.Format,
                result.Kind,
                result.Registered,
                result.InstanceId,
                result.InstanceName,
                result.GameDirectory,
                result.UserDataDirectory,
                result.ClientInstalled,
                result.Files,
                result.Next));
    }

    private static bool TryKind(string? value, out HytalePackageKind kind)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "build":
                kind = HytalePackageKind.Build;
                return true;
            case "game":
                kind = HytalePackageKind.Game;
                return true;
            case "modpack":
                kind = HytalePackageKind.Modpack;
                return true;
            default:
                kind = HytalePackageKind.Build;
                return false;
        }
    }

    private static bool TryFormat(string? value, out HytalePackageFormat format)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "json":
                format = HytalePackageFormat.Json;
                return true;
            case "zip":
                format = HytalePackageFormat.Zip;
                return true;
            default:
                format = HytalePackageFormat.Zip;
                return false;
        }
    }

    private static string Quote(string value) =>
        value.Contains(' ') ? $"\"{value}\"" : value;
}
