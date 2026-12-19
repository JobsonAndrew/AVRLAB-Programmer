using System.Windows.Threading;

namespace AvrProgrammer.App.Services;

/// <summary>Синхронный IProgress: обработчик всегда вызывается в UI-потоке и до возврата из Report.</summary>
public sealed class DispatcherProgress<T> : IProgress<T>
{
    private readonly Dispatcher _dispatcher;
    private readonly Action<T> _handler;

    public DispatcherProgress(Dispatcher dispatcher, Action<T> handler)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public void Report(T value)
    {
        if (_dispatcher.CheckAccess())
            _handler(value);
        else if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
            _dispatcher.Invoke(() => _handler(value));
    }
}
