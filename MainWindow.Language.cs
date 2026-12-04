using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace ShellyDesk;

public partial class MainWindow
{
    private void InitialiseLanguage()
    {
        Language = XmlLanguage.GetLanguage(Lang.Current);
        foreach (var item in LanguageMenu.Items.OfType<MenuItem>())
            item.IsChecked = string.Equals(item.Tag as string, Lang.Current, StringComparison.Ordinal);
    }

    private void SelectLanguage(object sender, RoutedEventArgs e)
    {
        if (busy || sender is not MenuItem { Tag: string language } || language == Lang.Current) return;
        try { Lang.Save(language); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportError(Lang.T("Windows nije mogao da sačuva podešavanja aplikacije."));
            return;
        }

        SaveWorkspace();
        var next = new MainWindow { WindowState = WindowState };
        Application.Current.MainWindow = next;
        next.Show();
        Close();
    }
}
