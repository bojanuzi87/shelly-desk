using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace ShellyDesk;

public partial class LanguageSelectionWindow : Window
{
    public LanguageSelectionWindow() => InitializeComponent();

    private void ChooseLanguage(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string language }) return;
        try { Lang.Save(language); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LanguageError.Text = Lang.Translate("Windows nije mogao da sačuva podešavanja aplikacije.", language);
            LanguageError.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
    }
}
