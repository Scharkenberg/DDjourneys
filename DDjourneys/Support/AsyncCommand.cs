using DDjourneys.Core.Diagnostics;
using System.Windows.Input;

namespace DDjourneys.Support;

/// <summary>
/// An ICommand for async work that cannot crash the app: exceptions are caught and reported,
/// cancellation is ignored, and it refuses to run twice at once (double taps, impatient users).
/// A run is NOT reported through <see cref="CanExecute"/>: a button that greys out while its command runs (a navigation
/// runs until the next page is built) reads as a sticky tap, and a row command made every row's button flash. A page that
/// wants a busy look shows its own (spinner, skeleton).
/// </summary>
public abstract partial class AsyncCommandBase(Action<Exception>? onError) : ICommand
{
	private bool _running;

	public event EventHandler? CanExecuteChanged;

	public abstract bool CanExecute(object? parameter);

	public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);

	// async void is safe here: nothing escapes RunAsync.
	public async void Execute(object? parameter)
	{
		if (CanExecute(parameter)) await RunAsync(() => InvokeAsync(parameter));
	}

	protected abstract Task InvokeAsync(object? parameter);

	protected async Task RunAsync(Func<Task> work)
	{
		if (_running) return;

		_running = true;

		try
		{
			await work();
		}
		catch (OperationCanceledException) { }
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Command failed:\n{ex}");

			onError?.Invoke(ex);
		}
		finally
		{
			_running = false;
		}
	}
}

/// <summary>A command without a parameter.</summary>
public sealed partial class AsyncCommand(Func<Task> execute, Func<bool>? canExecute = null, Action<Exception>? onError = null)
	: AsyncCommandBase(onError)
{
	public override bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

	public Task ExecuteAsync() => CanExecute(null) ? RunAsync(execute) : Task.CompletedTask;

	protected override Task InvokeAsync(object? parameter) => execute();
}

/// <summary>
/// Typed variant. A parameter of the wrong type is ignored, never cast blindly. One command serves many buttons (the
/// rows of a list), each with its own parameter, so the parameter travels with the call: it is never kept in the command.
/// </summary>
public sealed partial class AsyncCommand<T>(Func<T, Task> execute, Action<Exception>? onError = null)
	: AsyncCommandBase(onError)
{
	public override bool CanExecute(object? parameter) => parameter is T;

	protected override Task InvokeAsync(object? parameter) => execute((T)parameter!);
}
