using System.IO;
using System.Windows;
using AvrProgrammer.App.Dialogs;
using Microsoft.Win32;

namespace AvrProgrammer.App.Services;

public interface IDialogService
{
    string? OpenFile(string title, string filter, string? initialPath = null);
    string? SaveFile(string title, string filter, string defaultFileName, string? initialPath = null);
    string? PickFolder(string title, string? initialPath = null);
    bool Confirm(string title, string message, string confirmText = "Продолжить", bool danger = false);
    void ShowMessage(string title, string message, bool isError = false);
}

public sealed class DialogService : IDialogService
{
    public string? OpenFile(string title, string filter, string? initialPath = null)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true,
            Multiselect = false
        };

        var initialDirectory = ResolveInitialDirectory(initialPath);
        if (initialDirectory is not null)
            dialog.InitialDirectory = initialDirectory;

        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public string? SaveFile(string title, string filter, string defaultFileName, string? initialPath = null)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = defaultFileName,
            OverwritePrompt = true,
            AddExtension = true
        };

        var initialDirectory = ResolveInitialDirectory(initialPath);
        if (initialDirectory is not null)
            dialog.InitialDirectory = initialDirectory;

        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public string? PickFolder(string title, string? initialPath = null)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false
        };

        var initialDirectory = ResolveInitialDirectory(initialPath);
        if (initialDirectory is not null)
            dialog.InitialDirectory = initialDirectory;

        return dialog.ShowDialog(Owner) == true ? dialog.FolderName : null;
    }

    public bool Confirm(string title, string message, string confirmText = "Продолжить", bool danger = false) =>
        ConfirmDialog.Show(Owner, title, message, confirmText, "Отмена", danger);

    public void ShowMessage(string title, string message, bool isError = false) =>
        ConfirmDialog.Show(Owner, title, message, "Понятно", null, isError);

    private static Window? Owner => Application.Current?.MainWindow;

    private static string? ResolveInitialDirectory(string? initialPath)
    {
        if (string.IsNullOrWhiteSpace(initialPath))
            return null;

        try
        {
            if (File.Exists(initialPath))
                return Path.GetDirectoryName(initialPath);
            if (Directory.Exists(initialPath))
                return initialPath;
            var directory = Path.GetDirectoryName(initialPath);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
                return directory;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Игнорируем некорректный путь.
        }

        return null;
    }
}
