using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Re.Product.Api;
using Respect.Avalonia.UI;

namespace Re.Module.Minecraft.Desktop;

internal sealed partial class InstanceEditor
{
    private string? _archive;
    private string? _sourceWorld;

    private static Grid Row(GlyphKind glyph, string title, string detail, params Button[] tools)
    {
        var row = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 14, Margin = new Thickness(0, 3) };
        row.Children.Add(Icon(glyph));
        var label = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (detail.Length > 0) label.Children.Add(new TextBlock { Text = detail, Classes = { "hint" }, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis });
        ToolTip.SetTip(label, detail.Length > 0 ? $"{title}\n{detail}" : title);
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        if (tools.Length > 0)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
            foreach (var tool in tools) actions.Children.Add(tool);
            Grid.SetColumn(actions, 2);
            row.Children.Add(actions);
        }
        return row;
    }

    private static Button Tool(string title, Action run)
    {
        var button = new Button { Content = title };
        button.Click += (_, _) => run();
        return button;
    }

    private Button OpenFolder(string path) => Tool("Open", () => Run("Opening folder…", async _ =>
    {
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path) || TopLevel.GetTopLevel(this) is not { } top
            || !await top.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path)))
            Status.Text = "Couldn't open this folder on this device.";
    }));

    private void BrowseWorlds(object? sender, RoutedEventArgs e) => Navigate(4);

    private void SetLaunchWorld(string id)
    {
        World.Text = id;
        Destination.SelectedIndex = 2;
        Navigate(3);
        World.Focus();
    }

    private CancellationTokenSource? _fileRead;

    // Worlds and Folders share a snapshot. Reading it never locks the editor or its navigation.
    private async void ReadFiles()
    {
        if (_fileRead is { IsCancellationRequested: false }) return;
        using var read = new CancellationTokenSource();
        _fileRead = read;
        try { await PopulateFiles(read.Token); }
        catch (OperationCanceledException) when (read.IsCancellationRequested) { }
        catch (ApiException error) { if (!read.IsCancellationRequested) Status.Text = error.Message; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.Text.Json.JsonException)
        {
            if (!read.IsCancellationRequested) Status.Text = "Couldn't read folders. Check file access and try again.";
        }
        finally { if (ReferenceEquals(_fileRead, read)) _fileRead = null; }
    }

    private async Task PopulateFiles(CancellationToken ct)
    {
        var files = EditorWire.Decode<EditorFiles>((await Exchange(EditorWire.Files, ct)).Output);
        ct.ThrowIfCancellationRequested();
        WorldList.Children.Clear();
        Folders.Children.Clear();
        if (files.Worlds.Length == 0)
            WorldList.Children.Add(Row(GlyphKind.Compass, "No worlds yet", "Start a single-player game or import a world ZIP."));
        foreach (var world in files.Worlds)
        {
            var detail = string.Join("  ·  ", new[] {
                world.Name != world.Id ? $"Folder: {world.Id}" : null,
                world.Version != "unknown" ? world.Version : null,
                world.LastPlayed?.ToLocalTime().ToString("g"),
                world.Broken ? "Unreadable level data" : null
            }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var select = Tool("Set for launch", () => SetLaunchWorld(world.Id));
            select.IsVisible = !world.Broken;
            select[!IsEnabledProperty] = Launch[!IsEnabledProperty];
            var copy = Tool("Copy", () => StartWorld(world.Id, null));
            WorldList.Children.Add(Row(GlyphKind.Compass, world.Name, detail, select, copy, OpenFolder(world.Path)));
        }
        if (string.IsNullOrEmpty(files.Root))
        {
            Folders.Children.Add(Row(GlyphKind.Folder, "No local files yet", "Prepare this instance to create its game folder."));
            return;
        }
        var copyPath = Tool("Copy path", () => Run("Copying path…", async _ =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
            await clipboard.SetTextAsync(files.Root);
            Status.Text = "Path copied";
        }));
        Folders.Children.Add(Row(GlyphKind.Grid, "Game folder", files.Root, copyPath, OpenFolder(files.Root)));
        Folders.Children.Add(new Border { Classes = { "rule" } });
        foreach (var folder in files.Folders.Where(folder => folder.Path != files.Root))
            Folders.Children.Add(Row(GlyphKind.Folder, folder.Label, Path.GetRelativePath(files.Root, folder.Path), OpenFolder(folder.Path)));
    }

    private void Import(object? sender, RoutedEventArgs e) => Run("Choosing a world…", async ct =>
    {
        if (await PickFile("Import world", true) is { } path && !ct.IsCancellationRequested) StartWorld(null, path);
    });

    private void StartWorld(string? world, string? archive)
    {
        _sourceWorld = world;
        _archive = archive;
        WorldAction.Text = world is null ? $"Import {Path.GetFileName(archive)}" : $"Copy {world}";
        CreateWorld.Content = world is null ? "Import" : "Copy";
        WorldName.PlaceholderText = world is null ? "Use the world's name" : "New folder name";
        WorldName.Text = world is null ? Path.GetFileNameWithoutExtension(archive) : $"{world} - Copy";
        NewWorld.IsVisible = true;
        Scroll.ScrollToHome();
        WorldName.Focus();
        WorldName.SelectAll();
    }

    private void CancelWorld(object? sender, RoutedEventArgs e) => NewWorld.IsVisible = false;

    private void AddWorld(object? sender, RoutedEventArgs e) => Run("Saving world…", async ct =>
    {
        var action = _sourceWorld is null ? EditorWire.Import : EditorWire.Copy;
        var name = WorldName.Text?.Trim() ?? "";
        await Exchange(action, ct, _sourceWorld ?? _archive, new Dictionary<string, string> { ["name"] = name });
        NewWorld.IsVisible = false;
        await PopulateFiles(ct);
        Status.Text = name.Length == 0 ? "World imported" : $"Saved to {name}";
    });
}
