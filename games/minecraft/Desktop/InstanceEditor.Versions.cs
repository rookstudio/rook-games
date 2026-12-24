using Avalonia.Controls;
using Avalonia.Interactivity;
using Respect.Avalonia.UI;

namespace Re.Module.Minecraft.Desktop;

internal sealed partial class InstanceEditor
{
    private static readonly string[] Families = ["Vanilla", "Fabric", "Quilt", "Forge", "NeoForge", "LiteLoader"];
    private string[] _choices = [];
    private bool _choosingGame;

    private void SetupVersions()
    {
        Loader.ItemsSource = Families;
        Loader.SelectionChanged += (_, _) =>
        {
            ReleaseField.IsVisible = BrowseLoader.IsVisible = Loader.SelectedIndex > 0;
            if (_filling) return;
            Chooser.IsVisible = false;
            Release.Text = Family() == _snapshot?.Components.Loader ? _snapshot.Components.LoaderVersion : "";
            UpdateDraft();
        };
        GameVersion.TextChanged += (_, _) => { if (!_choosingGame) Chooser.IsVisible = false; };
        FindVersion.TextChanged += (_, _) => FilterChoices();
        Choices.SelectionChanged += (_, _) =>
        {
            if (Choices.SelectedItem is not string version) return;
            if (_choosingGame) GameVersion.Text = version;
            else Release.Text = version;
            Chooser.IsVisible = false;
        };
    }

    private string Family() => (Loader.SelectedItem as string ?? "Vanilla").ToLowerInvariant();

    private EditorPins Pins() => new(GameVersion.Text ?? "", Family(), Loader.SelectedIndex > 0 ? Release.Text ?? "" : "");

    private void FillVersions(EditorComponents data)
    {
        Chooser.IsVisible = false;
        GameVersion.Text = data.Version;
        Loader.SelectedIndex = Array.FindIndex(Families, name => name.Equals(data.Loader, StringComparison.OrdinalIgnoreCase));
        Release.Text = data.LoaderVersion;
        BuildName.Text = $"{data.Version}  ·  {Loader.SelectedItem} {data.LoaderVersion}".TrimEnd();
        JavaHint.Text = data.Java == "automatic" ? "Rook can select Java for this game version." : $"This instance requires {data.Java}.";
        Components.Children.Clear();
        Components.Children.Add(Row(GlyphKind.Grid, "Minecraft", data.Version));
        if (Loader.SelectedIndex > 0) Components.Children.Add(Row(GlyphKind.Layers, (string)Loader.SelectedItem!, data.LoaderVersion));
        foreach (var pin in data.Pins) Components.Children.Add(Row(GlyphKind.Modules, pin, ""));
    }

    private void BrowseVersions(object? sender, RoutedEventArgs e) => Browse(true);
    private void BrowseReleases(object? sender, RoutedEventArgs e) => Browse(false);
    private void CloseChoices(object? sender, RoutedEventArgs e) => Chooser.IsVisible = false;

    private void Browse(bool game) => Run("Checking available versions…", async ct =>
    {
        Chooser.IsVisible = false;
        var pins = game ? Pins() with { Loader = "vanilla" } : Pins();
        var result = await Exchange(EditorWire.Catalog, ct, EditorWire.Encode(pins),
            new Dictionary<string, string> { ["versions"] = game ? "true" : "false" });
        var catalog = EditorWire.Decode<EditorChoices>(result.Output);
        _choosingGame = game;
        _choices = game ? catalog.Versions : catalog.Loaders;
        if (_choices.Length == 0)
        {
            Status.Text = "No compatible releases found. Check the game version or enter a version manually.";
            return;
        }
        FindVersion.Text = "";
        FilterChoices();
        Chooser.IsVisible = true;
    });

    private void FilterChoices()
    {
        Choices.SelectedIndex = -1;
        var filter = FindVersion.Text?.Trim();
        Choices.ItemsSource = string.IsNullOrEmpty(filter) ? _choices :
            _choices.Where(value => value.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
    }
}
