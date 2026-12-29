using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace VpnZapretSwitcher.App.Dialogs;

public partial class ProcessPickerWindow : Window
{
    private List<string> _allProcesses = [];

    public string? SelectedExecutable { get; private set; }

    public ProcessPickerWindow()
    {
        InitializeComponent();
        WindowThemeHelper.EnableDarkTitleBar(this);
        LoadProcesses();
        Loaded += (_, _) => FilterBox.Focus();
    }

    private void LoadProcesses()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(p.ProcessName))
                    names.Add(p.ProcessName + ".exe");
            }
            catch
            {
                // Ignore inaccessible processes
            }
            finally
            {
                p.Dispose();
            }
        }

        _allProcesses = names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string filter = FilterBox.Text.Trim();
        var items = string.IsNullOrEmpty(filter)
            ? _allProcesses
            : _allProcesses.Where(n => n.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        ProcessList.ItemsSource = items;
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void Refresh_Click(object sender, RoutedEventArgs e) => LoadProcesses();

    private void ProcessList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => ConfirmSelection();

    private void Select_Click(object sender, RoutedEventArgs e) => ConfirmSelection();

    private void ConfirmSelection()
    {
        if (ProcessList.SelectedItem is string exe)
        {
            SelectedExecutable = exe;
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
