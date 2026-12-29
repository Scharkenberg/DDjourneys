using DDjourneys.Core.Widgets;
using DDjourneys.Platforms.Windows.LiveJourney;
using DDjourneys.Support.Widgets;
using Microsoft.Windows.Widgets.Providers;

namespace DDjourneys.Platforms.Windows.Widgets;

/// <summary>
/// What the Windows Widgets Board calls, on threads of its own: a widget that becomes visible is served its kept rows and
/// refreshed in the background, one without settings gets the set-up card, a tap refreshes, the link in the footer opens
/// the app.
/// </summary>
public sealed partial class DdWidgetProvider : IWidgetProvider
{
	public void CreateWidget(WidgetContext widgetContext)
	{
		string id = widgetContext.Id;

		WindowsTrace.Write($"[Widgets] CreateWidget {id} ({widgetContext.DefinitionId}, size {widgetContext.Size})");
		WindowsWidgets.RememberSize(widgetContext);

		try
		{
			// The entry chosen in the picker decides the kind the set-up page starts with.
			if (WidgetStore.LoadConfig(id) is null)
			{
				WidgetStore.SaveConfig(
					id,
					new WidgetConfig { Kind = widgetContext.DefinitionId == WindowsWidgets.RouteDefinition ? WidgetKind.Route : WidgetKind.Departures });
			}

			// The board expects a card right after a widget was created, not only when it first becomes visible.
			WidgetUpdaterWin.Serve(id);
		}
		catch (Exception ex)
		{
			WindowsTrace.Write("Creating the widget failed", ex);
		}
	}

	public void DeleteWidget(string widgetId, string customState)
	{
		WindowsTrace.Write($"[Widgets] DeleteWidget {widgetId}");
		WidgetUpdaterWin.Forget(widgetId);
	}

	public void Activate(WidgetContext widgetContext)
	{
		WindowsTrace.Write($"[Widgets] Activate {widgetContext.Id}");

		WindowsWidgets.RememberSize(widgetContext);
		WidgetUpdaterWin.SetVisible(widgetContext.Id, true);
		WidgetUpdaterWin.Serve(widgetContext.Id);
	}

	public void Deactivate(string widgetId)
	{
		WindowsTrace.Write($"[Widgets] Deactivate {widgetId}");

		// With none left on screen the process may end when nothing else needs it: the board starts it again.
		WidgetUpdaterWin.SetVisible(widgetId, false);
	}

	public void OnActionInvoked(WidgetActionInvokedArgs actionInvokedArgs)
	{
		string id = actionInvokedArgs.WidgetContext.Id;

		WindowsTrace.Write($"[Widgets] action '{actionInvokedArgs.Verb}' on {id}");
		WindowsWidgets.RememberSize(actionInvokedArgs.WidgetContext);

		switch (actionInvokedArgs.Verb)
		{
			case "refresh":
				_ = WidgetUpdaterWin.RefreshAsync(id);
				break;

			case "open":
				WindowsWidgets.OpenApp(id);
				break;

			case "setup":
				_ = WindowsWidgets.OpenSetupAsync(id);
				break;
		}
	}

	/// <summary>Another size: the card is built for it, and a bigger one has room for more rows.</summary>
	public void OnWidgetContextChanged(WidgetContextChangedArgs contextChangedArgs)
	{
		WidgetContext context = contextChangedArgs.WidgetContext;

		WindowsTrace.Write($"[Widgets] context changed {context.Id}: {context.Size}");
		WindowsWidgets.RememberSize(context);
		WidgetUpdaterWin.Serve(context.Id);
	}
}
