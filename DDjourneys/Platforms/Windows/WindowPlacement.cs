using DDjourneys.Core.Diagnostics;
using Microsoft.UI.Windowing;
using System.Globalization;
using Windows.Graphics;

namespace DDjourneys.Platforms.Windows;

/// <summary>
/// The desktop window: a minimum size that still lets it snap to a third or a quarter of a screen, and on the next start
/// the size, the display and the maximised state of the last one. Kept in the screen's own pixels: MAUI's window sizes are
/// scaled by the display the window stands on, which says nothing about a second display with another scale.
/// </summary>
internal static class WindowPlacement
{
	private const double MinWidth = 360;
	private const double MinHeight = 400;
	private const double DefaultWidth = 500;
	private const double DefaultHeight = 800;
	private const string Key = "windowPlacement";

	/// <summary>The invisible resize border: a snapped window reaches this far over the edge of its display.</summary>
	private const int Border = 16;

	/// <summary>Where the window stands when it is neither maximised nor minimised.</summary>
	private static RectInt32 _bounds;
	private static bool _maximised;
	private static Microsoft.UI.Xaml.Window? _window;

	/// <summary>Before there is a native window: the limits and the size of a first start.</summary>
	public static void Prepare(Window window)
	{
		window.MinimumWidth = MinWidth;
		window.MinimumHeight = MinHeight;
		window.Width = DefaultWidth;
		window.Height = DefaultHeight;
	}

	/// <summary>Puts the native window where the last one stood, before it is shown, and follows it from then on.</summary>
	public static void Attach(Microsoft.UI.Xaml.Window window)
	{
		if (ReferenceEquals(_window, window)) return;

		_window = window;

		try
		{
			AppWindow app = window.AppWindow;

			_bounds = BoundsOf(app);
			Read();
			Fit();

			// First to its display, then the size: the move may change the scale, and the system resizes a window for that.
			app.Move(new PointInt32(_bounds.X, _bounds.Y));
			app.Resize(new SizeInt32(_bounds.Width, _bounds.Height));

			if (_maximised) (app.Presenter as OverlappedPresenter)?.Maximize();

			app.Changed += OnChanged;
			window.Activated += (_, e) =>
			{
				if (e.WindowActivationState == Microsoft.UI.Xaml.WindowActivationState.Deactivated) Save();
			};
			window.Closed += (_, _) => Save();
		}
		catch (Exception ex) { DiagnosticLog.Write($"Window placement not restored: {ex.Message}"); }
	}

	/// <summary>Forgets the saved placement (the next window opens at its default).</summary>
	public static void Forget()
	{
		try
		{
			Preferences.Default.Remove(Key);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Window placement not forgotten: {ex.Message}"); }
	}

	private static RectInt32 BoundsOf(AppWindow app) => new(app.Position.X, app.Position.Y, app.Size.Width, app.Size.Height);

	private static void OnChanged(AppWindow sender, AppWindowChangedEventArgs args)
	{
		if (!args.DidPositionChange && !args.DidSizeChange && !args.DidPresenterChange) return;
		if (sender.Presenter is not OverlappedPresenter presenter) return;

		if (presenter.State == OverlappedPresenterState.Restored)
		{
			_bounds = BoundsOf(sender);
			_maximised = false;
		}
		else if (presenter.State == OverlappedPresenterState.Maximized)
		{
			_maximised = true;
		}
	}

	/// <summary>Onto the display the window stood on, or the nearest one left, and never larger than that.</summary>
	private static void Fit()
	{
		RectInt32 area = DisplayArea.GetFromRect(_bounds, DisplayAreaFallback.Nearest).WorkArea;
		int width = Math.Min(_bounds.Width, area.Width + Border);
		int height = Math.Min(_bounds.Height, area.Height + Border);

		_bounds = new RectInt32(
			Math.Clamp(_bounds.X, area.X - Border, area.X + area.Width + Border - width),
			Math.Clamp(_bounds.Y, area.Y, Math.Max(area.Y, area.Y + area.Height + Border - height)),
			width, height);
	}

	private static void Read()
	{
		int[] saved = [.. Preferences.Default.Get(Key, string.Empty).Split(';')
			.Select(part => int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0)];

		// Five numbers; the four of older versions were in another unit.
		if (saved is not [var x, var y, > 0 and var width, > 0 and var height, var maximised]) return;

		_bounds = new RectInt32(x, y, width, height);
		_maximised = maximised == 1;
	}

	private static void Save()
	{
		try
		{
			Preferences.Default.Set(Key, string.Create(CultureInfo.InvariantCulture,
				$"{_bounds.X};{_bounds.Y};{_bounds.Width};{_bounds.Height};{(_maximised ? 1 : 0)}"));
		}
		catch (Exception ex) { DiagnosticLog.Write($"Window placement not saved: {ex.Message}"); }
	}
}
