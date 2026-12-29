using System.Windows;
using VpnZapretSwitcher.App.Localization;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Parsers;
using VpnZapretSwitcher.Core.Services;

namespace VpnZapretSwitcher.App.Dialogs;

public partial class ImportUriWindow : Window
{
    public List<AwgProfile> ImportedProfiles { get; private set; } = [];
    public VpnSubscription? ImportedSubscription { get; private set; }

    public ImportUriWindow()
    {
        InitializeComponent();
        WindowThemeHelper.EnableDarkTitleBar(this);
        Loaded += (_, _) => UriTextBox.Focus();
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        string trimmed = UriTextBox.Text.Trim();

        if (SubscriptionService.IsSubscriptionUrl(trimmed))
        {
            ImportBtn.IsEnabled = false;
            UriTextBox.IsEnabled = false;
            ImportBtn.Content = Loc.Get("Import_Loading");

            try
            {
                var sub = new VpnSubscription
                {
                    Url = trimmed
                };
                var (suggestedName, profiles) = await SubscriptionService.FetchSubscriptionAsync(trimmed, sub.Id);
                sub.Name = suggestedName;
                sub.LastUpdated = DateTimeOffset.UtcNow;

                ImportedSubscription = sub;
                ImportedProfiles = profiles;
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                ErrorText.Text = Loc.Format("Import_SubError", ex.Message);
                ErrorText.Visibility = Visibility.Visible;
            }
            finally
            {
                ImportBtn.IsEnabled = true;
                UriTextBox.IsEnabled = true;
                ImportBtn.Content = Loc.Get("Import_Button");
            }
            return;
        }

        try
        {
            ImportedProfiles = ProxyUriParser.ParseImportText(UriTextBox.Text);
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
