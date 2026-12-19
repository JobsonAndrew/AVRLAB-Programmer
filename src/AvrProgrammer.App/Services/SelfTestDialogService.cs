namespace AvrProgrammer.App.Services;

/// <summary>Диалоги для режима --selftest: заранее заданные пути и результат подтверждения.</summary>
public sealed class SelfTestDialogService : IDialogService
{
    public Queue<string> OpenFilePaths { get; } = new();
    public Queue<string> SaveFilePaths { get; } = new();
    public Queue<string> FolderPaths { get; } = new();
    public bool ConfirmResult { get; set; } = true;
    public string? LastTitle { get; private set; }

    public string? OpenFile(string title, string filter, string? initialPath = null)
    {
        LastTitle = title;
        return OpenFilePaths.Count > 0 ? OpenFilePaths.Dequeue() : null;
    }

    public string? SaveFile(string title, string filter, string defaultFileName, string? initialPath = null)
    {
        LastTitle = title;
        return SaveFilePaths.Count > 0 ? SaveFilePaths.Dequeue() : null;
    }

    public string? PickFolder(string title, string? initialPath = null)
    {
        LastTitle = title;
        return FolderPaths.Count > 0 ? FolderPaths.Dequeue() : null;
    }

    public bool Confirm(string title, string message, string confirmText = "Продолжить", bool danger = false)
    {
        LastTitle = title;
        return ConfirmResult;
    }

    public void ShowMessage(string title, string message, bool isError = false) => LastTitle = title;
}
