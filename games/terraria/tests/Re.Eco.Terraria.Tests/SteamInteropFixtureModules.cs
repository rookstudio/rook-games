using Re.Module.Sdk;
using Re.Steam;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Eco.Terraria.Tests;

/// <summary>First half of a two-module interop fixture: it publishes the <see cref="SteamApp"/>
/// type it actually loaded, so a second module can prove it sees the same runtime identity.</summary>
public sealed class SteamInteropModuleA : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "steam-interop-a";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder) =>
        builder.Services.Provide<Func<Type>>(() => typeof(SteamApp));
}

/// <summary>Second half: it resolves the first module's probe and records whether its own
/// <see cref="SteamApp"/> came from the same loaded assembly. Both modules live in the one loader
/// context, so a second copy would make this false.</summary>
public sealed class SteamInteropModuleB : ILauncherModule
{
    /// <summary>The observation of the last load, read by the test.</summary>
    public static bool SawTheSameSteamAssembly { get; private set; }

    /// <summary>Resets the observation before a new loader run.</summary>
    public static void Reset() => SawTheSameSteamAssembly = false;

    /// <inheritdoc />
    public string Id => "steam-interop-b";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        var probe = builder.Services.Require<Func<Type>>();
        builder.Services.Provide<Func<bool>>(
            () => ReferenceEquals(probe(), typeof(SteamApp)));
    }
}
