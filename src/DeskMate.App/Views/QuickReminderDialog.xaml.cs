using System.Windows;
using System.Windows.Interop;
using DeskMate.App.Localization;
using DeskMate.Core.Models;
using DeskMate.Platform.Windows.Lifecycle;

namespace DeskMate.App.Views;

/// <summary>
/// Compact modal dialog allowing users to schedule a custom timed reminder with an optional note.
/// </summary>
public partial class QuickReminderDialog : Window
{
    private readonly AppLanguage _language;

    /// <summary>Selected countdown duration in minutes [1..240].</summary>
    public int SelectedMinutes { get; private set; } = 15;

    /// <summary>Optional reminder message entered by the user.</summary>
    public string? ReminderNote { get; private set; }

    public QuickReminderDialog(AppLanguage language)
    {
        _language = language;
        bool isDark = DwmThemeHelper.IsWindowsDarkMode();

        InitializeComponent();
        ApplyThemeResources(isDark);

        SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            DwmThemeHelper.ApplyTitleBarTheme(hwnd, DwmThemeHelper.IsWindowsDarkMode());
        };

        ApplyLocalization();
        Loaded += (_, _) =>
        {
            MinutesBox.Focus();
            MinutesBox.SelectAll();
        };
    }

    private void ApplyLocalization()
    {
        Title = Localizer.Get(_language, "QuickDialogTitle");
        HeaderText.Text = Localizer.Get(_language, "QuickDialogHeader");
        MinutesLabelText.Text = Localizer.Get(_language, "QuickDialogMinutesLabel");
        NoteLabelText.Text = Localizer.Get(_language, "QuickDialogNoteLabel");
        NoteHintText.Text = Localizer.Get(_language, "QuickDialogNoteHint");
        CancelBtn.Content = Localizer.Get(_language, "EditorBtnCancel");
        StartBtn.Content = Localizer.Get(_language, "QuickDialogBtnStart");
    }

    private void ApplyThemeResources(bool dark)
    {
        if (dark)
        {
            Resources["AppBgBrush"] = CreateBrush(24, 26, 32);
            Resources["CardBgBrush"] = CreateBrush(38, 41, 51);
            Resources["CardBorderBrush"] = CreateBrush(58, 63, 78);
            Resources["TextPrimaryBrush"] = CreateBrush(242, 244, 248);
            Resources["TextSecondaryBrush"] = CreateBrush(164, 173, 190);
            Resources["AccentBrush"] = CreateBrush(59, 130, 246);
            Resources["AccentSoftBrush"] = CreateBrush(49, 64, 96);
        }
        else
        {
            Resources["AppBgBrush"] = CreateBrush(243, 245, 249);
            Resources["CardBgBrush"] = CreateBrush(255, 255, 255);
            Resources["CardBorderBrush"] = CreateBrush(221, 227, 236);
            Resources["TextPrimaryBrush"] = CreateBrush(24, 28, 36);
            Resources["TextSecondaryBrush"] = CreateBrush(91, 100, 116);
            Resources["AccentBrush"] = CreateBrush(37, 99, 235);
            Resources["AccentSoftBrush"] = CreateBrush(220, 231, 254);
        }
    }

    private static System.Windows.Media.SolidColorBrush CreateBrush(byte r, byte g, byte b)
    {
        System.Windows.Media.SolidColorBrush brush = new(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private void OnPresetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag)
        {
            MinutesBox.Text = tag;
            NoteBox.Focus();
        }
    }

    private void OnCancelClicked(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnStartClicked(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(MinutesBox.Text.Trim(), out int minutes) || minutes < 1 || minutes > 240)
        {
            System.Windows.MessageBox.Show(
                this,
                Localizer.Get(_language, "QuickDialogInvalidMinutes"),
                "DeskMate",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            MinutesBox.Focus();
            MinutesBox.SelectAll();
            return;
        }

        SelectedMinutes = minutes;
        ReminderNote = string.IsNullOrWhiteSpace(NoteBox.Text) ? null : NoteBox.Text.Trim();
        DialogResult = true;
        Close();
    }
}
