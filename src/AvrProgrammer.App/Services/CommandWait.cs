using System.Diagnostics;
using System.Windows.Input;
using AvrProgrammer.App.ViewModels;

namespace AvrProgrammer.App.Services;

/// <summary>Выполняет команду и ждёт завершения асинхронной операции, ориентируясь на State.IsBusy.</summary>
public static class CommandWait
{
    public static async Task<bool> ExecuteAsync(ICommand command, ProgrammerState state, int timeoutMs = 90000)
    {
        if (!command.CanExecute(null))
            return false;

        command.Execute(null);
        await Task.Delay(80);

        var stopwatch = Stopwatch.StartNew();
        while (state.IsBusy)
        {
            if (stopwatch.ElapsedMilliseconds > timeoutMs)
                return false;
            await Task.Delay(50);
        }

        await Task.Delay(200);
        return true;
    }
}
