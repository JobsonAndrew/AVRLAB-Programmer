using System.Windows;
using System.Windows.Input;

namespace AvrProgrammer.App.Dialogs;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    public bool? Result { get; private set; }

    public static bool Show(
        Window? owner,
        string title,
        string message,
        string confirmText,
        string? cancelText,
        bool danger)
    {
        var dialog = new ConfirmDialog();
        if (owner is not null && owner.IsLoaded)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        dialog.HeadlineText.Text = title;
        dialog.MessageText.Text = message;
        dialog.ConfirmButton.Content = confirmText;
        dialog.ConfirmButton.Style = (Style)dialog.FindResource(danger ? "DangerButton" : "PrimaryButton");

        if (string.IsNullOrWhiteSpace(cancelText))
        {
            dialog.CancelButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            dialog.CancelButton.Content = cancelText;
        }

        if (danger)
        {
            dialog.IconCircle.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "DangerSoftBrush");
            dialog.IconGlyph.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DangerTextBrush");
            dialog.IconGlyph.Text = "\uE7BA";
        }

        dialog.Loaded += (_, _) => dialog.ConfirmButton.Focus();
        dialog.ShowDialog();
        return dialog.Result ?? false;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        Result = true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Result = false;
        DialogResult = false;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Result = false;
            DialogResult = false;
            e.Handled = true;
        }
    }

    private void Dialog_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // DragMove может быть вызван до появления окна на экране.
            }
        }
    }
}
