using StudyFlow.Helpers;

namespace StudyFlow.Tests;

public sealed class AsyncRelayCommandTests
{
    [Fact]
    public async Task ExecuteAsync_ActionThrows_PassesExceptionToOnError()
    {
        Exception? captured = null;
        var error = new InvalidOperationException("fallo");
        var command = new AsyncRelayCommand(() => Task.FromException(error), ex => { captured = ex; return Task.CompletedTask; });

        await command.ExecuteAsync();

        Assert.Same(error, captured);
        Assert.True(command.CanExecute(null));
    }

    [Fact]
    public async Task ExecuteAsync_WhileRunning_IgnoresSecondExecution()
    {
        var gate = new TaskCompletionSource();
        var calls = 0;
        var command = new AsyncRelayCommand(() => { calls++; return gate.Task; }, _ => Task.CompletedTask);

        var first = command.ExecuteAsync();
        Assert.False(command.CanExecute(null));
        await command.ExecuteAsync();
        gate.SetResult();
        await first;

        Assert.Equal(1, calls);
        Assert.True(command.CanExecute(null));
    }

    [Fact]
    public async Task GenericExecuteAsync_WithParameter_PassesParameter()
    {
        string? received = null;
        var command = new AsyncRelayCommand<string>(value => { received = value; return Task.CompletedTask; }, _ => Task.CompletedTask);

        await command.ExecuteAsync("hola");

        Assert.Equal("hola", received);
    }
}
