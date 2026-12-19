namespace DDjourneys.Support;

/// <summary>
/// A page view model with one status line (<c>Controls/StatusBlock</c>): the text, and whether it says that a load
/// failed (the block then offers "Try again"). A new message clears the failure flag.
/// </summary>
public abstract class StatusViewModel : DisposableViewModel
{
	public string Message
	{
		get;
		protected set
		{
			if (SetProperty(ref field, value))
			{
				MessageIsError = false;
			}
		}
	} = string.Empty;

	public bool MessageIsError
	{
		get;
		private set => SetProperty(ref field, value);
	}

	/// <summary>Shows a failed load.</summary>
	protected void ShowFailure(string text)
	{
		Message = text;
		MessageIsError = true;
	}
}
