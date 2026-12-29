using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VpnZapretSwitcher.App.Localization;
using VpnZapretSwitcher.Core.Services;

namespace VpnZapretSwitcher.App.Dialogs;

public partial class SteamGamePickerWindow : Window
{
    private List<SteamGameCandidate> _allGames = [];

    public List<SteamGameCandidate> SelectedGames { get; private set; } = [];

    public SteamGamePickerWindow()
    {
        InitializeComponent();
        WindowThemeHelper.EnableDarkTitleBar(this);
        Loaded += async (_, _) =>
        {
            FilterBox.Focus();
            await LoadGamesAsync();
        };
    }

    private async Task LoadGamesAsync()
    {
        StatusText.Text = Loc.Get("Steam_Scanning");
        GamesList.ItemsSource = null;

        try
        {
            _allGames = await Task.Run(SteamLibraryScanner.ScanInstalledGames);
            ApplyFilter();
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Steam_Error", ex.Message);
        }
    }

    private void ApplyFilter()
    {
        string filter = FilterBox.Text.Trim();
        var items = string.IsNullOrEmpty(filter)
            ? _allGames
            : _allGames.Where(g =>
                g.GameName.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || g.ExecutableName.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        GamesList.ItemsSource = items;
        StatusText.Text = _allGames.Count == 0
            ? Loc.Get("Steam_NoneFound")
            : Loc.Format("Steam_Found", items.Count);
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadGamesAsync();

    private void GamesList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => ConfirmSelection();

    private void Select_Click(object sender, RoutedEventArgs e) => ConfirmSelection();

    private void ConfirmSelection()
    {
        var selected = GamesList.SelectedItems.OfType<SteamGameCandidate>().ToList();
        if (selected.Count > 0)
        {
            SelectedGames = selected;
            DialogResult = true;
            Close();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
