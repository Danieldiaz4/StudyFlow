using System.Diagnostics;
using System.Windows.Input;

namespace StudyFlow.Helpers;

/// <summary>
/// Comando asíncrono: evita la reentrada mientras se ejecuta y entrega cualquier
/// excepción a <c>onError</c>, de modo que nunca queda sin observar.
/// </summary>
public sealed class AsyncRelayCommand(Func<Task> execute, Func<Exception, Task> onError, Func<bool>? canExecute = null) : ICommand
{
    private bool _isExecuting;

    public event EventHandler? CanExecuteChanged;
    public bool IsExecuting => _isExecuting;
    public bool CanExecute(object? parameter) => !_isExecuting && (canExecute?.Invoke() ?? true);
    public void Execute(object? parameter) => _ = ExecuteAsync();
    public void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);

    public async Task ExecuteAsync()
    {
        if (!CanExecute(null)) return;
        _isExecuting = true;
        NotifyCanExecuteChanged();
        try { await execute(); }
        catch (Exception ex) { await CommandErrors.HandleAsync(onError, ex); }
        finally
        {
            _isExecuting = false;
            NotifyCanExecuteChanged();
        }
    }
}

public sealed class AsyncRelayCommand<T>(Func<T?, Task> execute, Func<Exception, Task> onError) : ICommand
{
    private bool _isExecuting;

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => !_isExecuting;
    public void Execute(object? parameter) => _ = ExecuteAsync(parameter is T value ? value : default);

    public async Task ExecuteAsync(T? parameter)
    {
        if (_isExecuting) return;
        _isExecuting = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try { await execute(parameter); }
        catch (Exception ex) { await CommandErrors.HandleAsync(onError, ex); }
        finally
        {
            _isExecuting = false;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

internal static class CommandErrors
{
    /// <summary>Ejecuta el manejador de errores; si este también falla, lo deja en la traza en vez de perderlo.</summary>
    public static async Task HandleAsync(Func<Exception, Task> onError, Exception error)
    {
        try { await onError(error); }
        catch (Exception handlerError)
        {
            Trace.TraceError($"Falló el manejador de errores del comando: {handlerError}. Error original: {error}");
        }
    }
}
