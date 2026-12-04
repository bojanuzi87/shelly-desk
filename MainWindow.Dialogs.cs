using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace ShellyDesk;

public partial class MainWindow
{
    private Window CreateDeskDialog(string title, double width = 460) => new()
    {
        Owner = IsVisible ? this : null, Title = title, Width = width, SizeToContent = SizeToContent.Height, ShowInTaskbar = false,
        ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Background = Brush("Panel"), Foreground = Brush("Ink"), FontFamily = FontFamily, FontSize = FontSize,
        Icon = Icon, Language = XmlLanguage.GetLanguage(Lang.Current)
    };

    private StackPanel DialogContent(string title, string message, string icon, string color)
    {
        var content = new StackPanel { Margin = new(23) };
        var row = new DockPanel();
        var glyph = new TextBlock
        {
            Text = icon, FontFamily = new("Segoe MDL2 Assets"), FontSize = 25,
            Foreground = Brush(color), Margin = new(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top
        };
        DockPanel.SetDock(glyph, Dock.Left);
        row.Children.Add(glyph);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold });
        if (message.Length != 0) text.Children.Add(new TextBlock { Text = message, Margin = new(0, 7, 0, 0) });
        row.Children.Add(text);
        content.Children.Add(row);
        return content;
    }

    private void OpenAbout(object sender, RoutedEventArgs e) => CreateAboutDialog().ShowDialog();

    private Window CreateAboutDialog()
    {
        var version = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion.Split('+')[0] ?? typeof(App).Assembly.GetName().Version?.ToString(3);
        var dialog = CreateDeskDialog(Lang.T("O programu"));
        var panel = new StackPanel { Margin = new(24) };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(new Image
        {
            Source = (System.Windows.Media.ImageSource)FindResource("AppMark"),
            Width = 60, Height = 60, Margin = new(0, 0, 15, 0)
        });
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        details.Children.Add(new TextBlock { Text = "Shelly Desk", FontSize = 24, FontWeight = FontWeights.SemiBold });
        details.Children.Add(new TextBlock { Text = Lang.F($"Verzija {version}"), Foreground = Brush("Muted") });
        header.Children.Add(details);
        panel.Children.Add(header);
        panel.Children.Add(new TextBlock { Text = Lang.T("Program za pronalaženje i upravljanje Shelly uređajima."), Margin = new(0, 17, 0, 0) });
        panel.Children.Add(new TextBlock { Text = Lang.T("Kreirao Bojan Uzelac"), FontWeight = FontWeights.SemiBold, Margin = new(0, 12, 0, 0) });
        panel.Children.Add(CloseDialogButton(dialog, Lang.T("Zatvori")));
        dialog.Content = panel;
        return dialog;
    }

    private void OpenFirmware(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedItem = FirmwareTab;

    private void ReportError(string message, bool showDialog = true)
    {
        SetStatus(message, true);
        if (!showDialog || !IsVisible || lifetime.IsCancellationRequested) return;
        var dialog = CreateDeskDialog(Lang.T("Greška"));
        var panel = DialogContent(Lang.T("Radnja nije uspela"), message, "\uEA39", "Error");
        panel.Children.Add(CloseDialogButton(dialog, Lang.T("U redu")));
        dialog.Content = panel;
        dialog.ShowDialog();
    }

    private Button CloseDialogButton(Window dialog, string label)
    {
        var button = new Button
        {
            Content = label, IsDefault = true, IsCancel = true, Style = (Style)FindResource("Primary"),
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 20, 0, 0)
        };
        button.Click += (_, _) => dialog.DialogResult = true;
        return button;
    }
}
