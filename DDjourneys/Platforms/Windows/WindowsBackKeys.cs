using DDjourneys.Core.Diagnostics;
using DDjourneys.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace DDjourneys.Platforms.Windows;

/// <summary>
/// Back on a PC, as Android's back button: Esc, Alt+Left and the mouse's back button close a sheet, then the deepest
/// pane, then the page on top (<see cref="Panes.GoBack"/> first, as everywhere). The title bar's own back arrow is off
/// (<see cref="FramedPage"/>): the page header carries the one back arrow.
/// </summary>
internal static class WindowsBackKeys
{
	public static void Attach(Microsoft.UI.Xaml.Window window)
	{
		if (window.Content is UIElement root)
		{
			Install(root);
			return;
		}

		// The window's content is set after the handler maps the window.
		void OnActivated(object sender, WindowActivatedEventArgs args)
		{
			if (window.Content is not UIElement content) return;

			window.Activated -= OnActivated;
			Install(content);
		}

		window.Activated += OnActivated;
	}

	private static void Install(UIElement root)
	{
		if (root.KeyboardAccelerators.Count > 0) return;

		// Else WinUI shows "Esc" as a tooltip of the whole window.
		root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

		Add(root, global::Windows.System.VirtualKey.Escape, global::Windows.System.VirtualKeyModifiers.None);
		Add(root, global::Windows.System.VirtualKey.Left, global::Windows.System.VirtualKeyModifiers.Menu);
		Add(root, global::Windows.System.VirtualKey.GoBack, global::Windows.System.VirtualKeyModifiers.None);

		root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPointerPressed), handledEventsToo: true);
	}

	private static void Add(UIElement root, global::Windows.System.VirtualKey key, global::Windows.System.VirtualKeyModifiers modifiers)
	{
		var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = modifiers };

		accelerator.Invoked += (_, args) =>
		{
			args.Handled = true;
			GoBack();
		};

		root.KeyboardAccelerators.Add(accelerator);
	}

	private static void OnPointerPressed(object sender, PointerRoutedEventArgs e)
	{
		if (sender is UIElement root && e.GetCurrentPoint(root).Properties.IsXButton1Pressed) GoBack();
	}

	private static async void GoBack()
	{
		try
		{
			if (Shell.Current is not { } shell) return;

			if (shell.Navigation.ModalStack.Count > 0)
			{
				await shell.Navigation.PopModalAsync();
				return;
			}

			if (Panes.GoBack()) return;

			if (shell.Navigation.NavigationStack.Count > 1) await shell.GoToAsync("..");
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Page] back key failed: {ex.Message}"); }
	}
}
