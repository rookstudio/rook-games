using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Re.Product;
using Re.Product.Api;
using Respect.Avalonia.UI;
using Rook.Desktop.Sdk;

namespace Re.Module.Minecraft.Desktop;

internal sealed partial class InstanceEditor : UserControl
{
    private static readonly string[] Titles = ["General", "Versions", "Java & JVM", "Launch", "Worlds", "Folders"];
    private static readonly GlyphKind[] Icons = [GlyphKind.Filter, GlyphKind.Layers, GlyphKind.Activity, GlyphKind.Play, GlyphKind.Compass, GlyphKind.Folder];
    private static readonly string[] Modes = ["automatic", "managed", "explicit"];
    private DesktopSurfaceContext _context = null!;
    private readonly string _item = null!;
    private readonly Action<int> _remember = null!;
    private EditorSnapshot? _snapshot;
    private string? _revision;
    private CancellationTokenSource? _pending;
    private CancellationTokenSource? _backgroundRead;
    private int _page;
    private bool _filling;
    private bool _versionsChanged;
    private bool _refreshing;

    internal bool Rebind(DesktopSurfaceContext context, string item)
    {
        if (item != _item) return false;
        _context = context;
        if (!_refreshing && !Save.IsVisible && !NewWorld.IsVisible && _pending is null)
            ReloadInstance(background: _snapshot is not null);
        return true;
    }

    public InstanceEditor() => InitializeComponent();

    internal InstanceEditor(DesktopSurfaceContext context, SurfaceItem item, int page, Action<int> remember) : this()
    {
        _context = context;
        _item = item.Id;
        _remember = remember;
        _page = page;
        for (var i = 0; i < Titles.Length; i++)
        {
            var index = i;
            var button = new Button
            {
                Classes = { "quiet", "nav" },
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 11,
                    Children = { Icon(Icons[i]), new TextBlock { Text = Titles[i], FontWeight = Avalonia.Media.FontWeight.Medium } },
                },
            };
            button.Click += (_, _) => Navigate(index);
            Nav.Children.Add(button);
        }
        CompactNav.ItemsSource = Titles;
        CompactNav.SelectionChanged += (_, _) => Navigate(CompactNav.SelectedIndex);
        JavaMode.ItemsSource = new[] { "Automatic", "Managed by Rook", "Custom executable" };
        Destination.ItemsSource = new[] { "Show main menu", "Join a server", "Open a world  ·  1.20+" };
        foreach (var size in new[] { 2, 4, 6, 8, 12, 16 })
        {
            var button = new Button { Content = $"{size} GiB", Tag = size * 1024, Classes = { "memory" }, Margin = new Thickness(0, 0, 7, 7) };
            button.Click += (_, _) => Maximum.Text = Number(size * 1024);
            Limits.Children.Add(button);
        }
        SetupVersions();
        foreach (var box in new[] { DisplayName, GroupName, Notes, Minimum, Maximum, GameWidth, GameHeight, Server, Port, World, JavaPath, Arguments, GameVersion, Release })
            box.TextChanged += (_, _) => UpdateDraft();
        JavaMode.SelectionChanged += (_, _) => UpdateDraft();
        Destination.SelectionChanged += (_, _) => UpdateDraft();
        Fullscreen.IsCheckedChanged += (_, _) => UpdateDraft();
        SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 790;
            Rail.IsVisible = Heading.IsVisible = !compact;
            CompactNav.IsVisible = compact;
            Page.Margin = new Thickness(compact ? 0 : 24, 0, 0, 0);
            Actions.Margin = new Thickness(compact ? 0 : 24, 8, 0, 8);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.S || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || !Save.IsVisible) return;
            e.Handled = true;
            SaveDraft();
        };
        // Lay out the actual page immediately using the public form. The private
        // read supplies notes, launch details and the revision required for edits.
        _filling = true;
        string? Field(string name) => item.Form?.Fields.FirstOrDefault(f => f.Name == name)?.Default;
        InstanceName.Text = DisplayName.Text = item.Subtitle;
        GroupName.Text = Field("group") is { } group && group != "(none)" ? group : "";
        Minimum.Text = Field("minMemoryMiB");
        Maximum.Text = Field("maxMemoryMiB");
        GameWidth.Text = Field("width");
        GameHeight.Text = Field("height");
        Fullscreen.IsChecked = Field("fullscreen") == "true";
        GameVersion.Text = Field("gameVersion");
        BuildName.Text = $"{GameVersion.Text}  ·  {Field("loader")}";
        _filling = false;
        Pages.IsEnabled = false;
        ShowPage();
        AttachedToVisualTree += (_, _) =>
        {
            if (_snapshot is null) ReloadInstance();
            else if (_page >= 4) ReadFiles();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _pending?.Cancel();
            _backgroundRead?.Cancel();
            _fileRead?.Cancel();
        };
    }

    private static Glyph Icon(GlyphKind kind) => new() { Kind = kind, Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
    private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static int Value(TextBox field) => int.TryParse(field.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;

    private void Navigate(int page)
    {
        if (_snapshot is null || page < 0 || page == _page) return;
        _page = page;
        _remember(page);
        ShowPage();
        if (page >= 4 && WorldList.Children.Count == 0) ReadFiles();
    }

    private void ShowPage()
    {
        CompactNav.SelectedIndex = _page;
        Heading.Text = Titles[_page];
        for (var i = 0; i < Pages.Children.Count; i++)
        {
            Nav.Children[i].Classes.Set("selected", _page == i);
            Pages.Children[i].IsVisible = _page == i;
        }
        ImportWorld.IsVisible = _page == 4;
        Scroll.ScrollToHome();
        UpdateDraft();
    }

    private void Refresh(object? sender, RoutedEventArgs e)
    {
        if (_page >= 4 && _snapshot is not null) ReadFiles();
        else ReloadInstance();
    }

    private void ReloadInstance(bool background = false) => Run("Opening instance…", async ct =>
    {
        var response = await Exchange(EditorWire.Read, ct);
        ct.ThrowIfCancellationRequested();
        if (background && (Save.IsVisible || NewWorld.IsVisible)) return;
        if (!background || response.Revision != _revision) Accept(response);
        if (_page >= 4) ReadFiles();
    }, background);

    private Task<SurfaceExchangeResult> Exchange(string action, CancellationToken ct, string? input = null,
        IReadOnlyDictionary<string, string>? options = null) =>
        _context.ExchangeAsync!(new(_context.Surface.Id, action, _item, input, options, _revision), ct);

    private async void Run(string status, Func<CancellationToken, Task> action, bool background = false)
    {
        if (_pending is not null) return;
        using var request = new CancellationTokenSource();
        _backgroundRead?.Cancel();
        if (background)
            _backgroundRead = request;
        else
            _pending = request;
        if (!background) _fileRead?.Cancel();
        if (!background)
        {
            Pages.IsEnabled = Actions.IsEnabled = false;
            Status.Text = status;
        }
        try
        {
            await action(request.Token);
            if (Status.Text == status) Status.Text = string.Empty;
        }
        catch (OperationCanceledException) { if (!background) Status.Text = string.Empty; }
        catch (ApiException error) { Status.Text = error.Message; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.Text.Json.JsonException)
        {
            Status.Text = "Couldn't open this data. Check file access and try again.";
        }
        finally
        {
            if (background)
            {
                if (_backgroundRead == request) _backgroundRead = null;
            }
            else
            {
                Pages.IsEnabled = _snapshot is not null;
                Actions.IsEnabled = true;
                _pending = null;
            }
        }
    }

    private void Accept(SurfaceExchangeResult response)
    {
        _snapshot = EditorWire.Decode<EditorSnapshot>(response.Output);
        _revision = response.Revision;
        Fill();
        ShowPage();
    }

    private void Fill()
    {
        _filling = true;
        var settings = _snapshot!.Settings;
        InstanceName.Text = DisplayName.Text = settings.Name;
        ToolTip.SetTip(InstanceName, settings.Name);
        GroupName.Text = settings.Group;
        Notes.Text = settings.Notes;
        Minimum.Text = Number(settings.MinMemory);
        Maximum.Text = Number(settings.MaxMemory);
        GameWidth.Text = Number(settings.Width);
        GameHeight.Text = Number(settings.Height);
        Fullscreen.IsChecked = settings.Fullscreen;
        Server.Text = settings.Server;
        Port.Text = Number(settings.Port);
        World.Text = settings.World;
        Destination.SelectedIndex = DestinationIndex(settings);
        JavaMode.SelectedIndex = Array.IndexOf(Modes, settings.JavaMode);
        JavaPath.Text = settings.JavaPath;
        Arguments.Text = settings.Arguments;
        FillVersions(_snapshot.Components);
        _filling = false;
        UpdateDraft();
    }

    private static int DestinationIndex(EditorSettings settings) =>
        settings.Server.Length > 0 ? 1 : settings.World.Length > 0 ? 2 : 0;

    private EditorSettings Settings() => new(DisplayName.Text ?? "", GroupName.Text ?? "", Notes.Text ?? "",
        Value(Minimum), Value(Maximum), Value(GameWidth), Value(GameHeight), Fullscreen.IsChecked == true,
        Destination.SelectedIndex == 1 ? Server.Text ?? "" : "", Destination.SelectedIndex == 1 ? Value(Port) : _snapshot!.Settings.Port,
        Destination.SelectedIndex == 2 ? World.Text ?? "" : "", Modes[JavaMode.SelectedIndex],
        JavaMode.SelectedIndex == 2 ? JavaPath.Text ?? "" : "", Arguments.Text ?? "");

    private void UpdateDraft()
    {
        if (_snapshot is null || _filling || JavaMode.SelectedIndex < 0) return;
        Executable.IsVisible = JavaMode.SelectedIndex == 2;
        ServerFields.IsVisible = Destination.SelectedIndex == 1;
        WorldFields.IsVisible = Destination.SelectedIndex == 2;
        Dimensions.IsEnabled = Fullscreen.IsChecked != true;
        var settings = Settings();
        foreach (var button in Limits.Children.OfType<Button>()) button.Classes.Set("selected", Equals(button.Tag, settings.MaxMemory));
        var c = _snapshot.Components;
        _versionsChanged = Pins() != new EditorPins(c.Version, c.Loader, c.LoaderVersion);
        var edited = settings != _snapshot.Settings || Destination.SelectedIndex != DestinationIndex(_snapshot.Settings);
        Versions.IsEnabled = !edited;
        General.IsEnabled = Launch.IsEnabled = Runtime.IsEnabled = !_versionsChanged;
        Save.IsVisible = Discard.IsVisible = edited || _versionsChanged;
        Reload.IsEnabled = !Save.IsVisible || _page >= 4;
        Save.Content = _versionsChanged ? "Save versions" : "Save changes";
        if (Save.IsVisible)
            Status.Text = !Pages.Children[_page].IsEnabled ? "Save or discard your changes before editing this section." : "Unsaved changes";
        else if (Status.Text is "Unsaved changes" or "Save or discard your changes before editing this section.") Status.Text = "";
    }

    private void Undo(object? sender, RoutedEventArgs e)
    {
        Fill();
        Status.Text = "";
    }

    private void Apply(object? sender, RoutedEventArgs e) => SaveDraft();

    private void SaveDraft()
    {
        var settings = Settings();
        if (Destination.SelectedIndex == 1 && string.IsNullOrWhiteSpace(settings.Server)
            || Destination.SelectedIndex == 2 && string.IsNullOrWhiteSpace(settings.World))
        {
            Status.Text = "Choose a destination under Launch or return to the main menu.";
            return;
        }
        var action = _versionsChanged ? EditorWire.Change : EditorWire.Save;
        var data = _versionsChanged ? EditorWire.Encode(Pins()) : EditorWire.Encode(settings);
        Run("Saving…", async ct =>
        {
            Accept(await Exchange(action, ct, data));
            Status.Text = "Changes saved";
            if (_context.RefreshAsync is not { } refresh) return;
            _refreshing = true;
            try { await refresh(); }
            finally { _refreshing = false; }
        });
    }

    private async Task<string?> PickFile(string title, bool zip)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            FileTypeFilter = zip ? [new FilePickerFileType("World archive") { Patterns = ["*.zip"] }] : null,
        });
        using var file = files.FirstOrDefault();
        return file?.TryGetLocalPath();
    }

    private void PickJava(object? sender, RoutedEventArgs e) => Run("Choosing Java…", async ct =>
    {
        if (await PickFile("Choose Java executable", false) is { } path && !ct.IsCancellationRequested) JavaPath.Text = path;
    });
}
