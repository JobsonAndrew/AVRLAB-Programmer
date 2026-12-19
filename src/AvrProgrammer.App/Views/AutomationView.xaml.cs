using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AvrProgrammer.App.ViewModels;

namespace AvrProgrammer.App.Views;

public partial class AutomationView : UserControl
{
    public AutomationView()
    {
        InitializeComponent();
    }

    private static bool IsDigitsOnly(string? text) =>
        !string.IsNullOrEmpty(text) && text.All(char.IsDigit);

    private void NumericTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = !IsDigitsOnly(e.Text);
    }

    private void NumericTextBox_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetDataPresent(typeof(string)) &&
            e.DataObject.GetData(typeof(string)) is string text &&
            IsDigitsOnly(text))
        {
            return;
        }

        e.CancelCommand();
    }

    private void NumericTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox textBox)
            return;

        // После завершения обновления привязки возвращаем актуальное значение,
        // если поле осталось пустым или содержало недопустимый текст.
        textBox.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (textBox.DataContext is AutomationViewModel vm)
                textBox.Text = vm.State.SerialCount.ToString(CultureInfo.InvariantCulture);
        }), DispatcherPriority.ContextIdle);
    }
}
