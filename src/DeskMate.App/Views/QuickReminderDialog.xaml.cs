using System.Windows;
using DeskMate.App.Localization;
using DeskMate.App.UI;
using DeskMate.Core.Models;

namespace DeskMate.App.Views;

/// <summary>
/// Compact Liquid Glass dialog allowing users to schedule a custom timed reminder with an optional note.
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

        InitializeComponent();
        LiquidGlassTheme.AttachWindow(this);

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
