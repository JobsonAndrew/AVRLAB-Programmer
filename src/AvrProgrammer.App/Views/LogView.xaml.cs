using System.Windows;
using System.Windows.Controls;

namespace AvrProgrammer.App.Views;

public partial class LogView : UserControl
{
    public LogView()
    {
        InitializeComponent();
    }

    private void LogTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox textBox)
            textBox.ScrollToEnd();
    }

    private async void LogTextBox_Loaded(object sender, RoutedEventArgs e)
    {
        // После загрузки привязка текста и layout могут завершиться чуть позже —
        // несколько попыток гарантированно показывают конец журнала.
        for (var i = 0; i < 3; i++)
        {
            await Task.Delay(80);
            LogTextBox.ScrollToEnd();
        }
    }
}
