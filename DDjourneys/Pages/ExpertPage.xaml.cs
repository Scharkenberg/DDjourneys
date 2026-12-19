using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class ExpertPage : PlainPage
{
	public ExpertPage(ExpertViewModel vm)
	{
		InitializeComponent();
		Bind(vm);
	}
}
