using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DDjourneys.Controls;
using Foundation;
using Microsoft.Maui.Handlers;
using ObjCRuntime;
using UIKit;
using WebKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// A card or row with a spoken description. MAUI makes it one element for VoiceOver, which hides every button in it.
/// Here it is a group instead: first the description (a double tap does what a tap on the card does), then its buttons.
/// </summary>
internal static partial class SpokenGroup
{
	private static readonly ConditionalWeakTable<UIView, Summary> Groups = [];

	public static void Install() =>
		ViewHandler.ViewMapper.AppendToMapping(nameof(IView.Semantics), static (handler, view) =>
		{
			// The app's own small controls hold nothing but their icon and word.
			if (view is not (Layout or Border or ContentView) || view is IconButton or ChipButton or LinkButton) return;
			if (string.IsNullOrWhiteSpace(view.Semantics?.Description) || handler.PlatformView is not UIView native) return;

			// MAUI's own step before this one switches it on, with every new description.
			native.IsAccessibilityElement = false;

			if (!Groups.TryGetValue(native, out _)) Groups.Add(native, Attach(native, (View)view));
		});

	/// <summary>The elements are asked for while VoiceOver runs, not kept: rows fold open and buttons come and go.</summary>
	private static unsafe Summary Attach(UIView native, View view)
	{
		var summary = new Summary(native, view);
		var weak = new WeakReference<Summary>(summary);

		Func<NSObject[]> elements = () => weak.TryGetTarget(out Summary? group) ? group.Elements() : [];

		// The signature written out (returns an object, takes the block): Native AOT cannot look the method up by its name.
		using var block = new BlockLiteral((delegate* unmanaged<IntPtr, IntPtr>)&Answer, elements, "@@?");

		Send(native.Handle, Selector.GetHandle("setAccessibilityElementsBlock:"), (IntPtr)(&block));

		return summary;
	}

	[UnmanagedCallersOnly]
	private static IntPtr Answer(IntPtr block) =>
		NSArray.FromNSObjects(BlockLiteral.GetTarget<Func<NSObject[]>>(block)!()).DangerousRetain().DangerousAutorelease().Handle;

	private static void Collect(UIView parent, List<NSObject> elements)
	{
		foreach (UIView view in parent.Subviews)
		{
			if (view.Hidden || view.Alpha < 0.01) continue;

			if (view is UIControl or WKWebView || view.AccessibilityTraits.HasFlag(UIAccessibilityTrait.Button))
			{
				elements.Add(view);
			}
			else
			{
				Collect(view, elements);
			}
		}
	}

	[LibraryImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
	private static partial void Send(IntPtr receiver, IntPtr selector, IntPtr argument);

	/// <summary>The description as an element of its own, always as the card has it now.</summary>
	[Register("DDSpokenSummary")]
	private sealed class Summary(UIView native, View view) : UIAccessibilityElement(native)
	{
		// Weak: the card keeps this element, not the other way round.
		private readonly WeakReference<UIView> _native = new(native);
		private readonly WeakReference<View> _view = new(view);

		private UIView? Native => _native.TryGetTarget(out UIView? native) ? native : null;

		public NSObject[] Elements()
		{
			List<NSObject> elements = [this];

			if (Native is { } native) Collect(native, elements);

			return [.. elements];
		}

		public override string? AccessibilityLabel { get => Native?.AccessibilityLabel; set { } }

		public override string? AccessibilityHint { get => Native?.AccessibilityHint; set { } }

		public override ulong AccessibilityTraits { get => (ulong)(Native?.AccessibilityTraits ?? UIAccessibilityTrait.None); set { } }

		public override CoreGraphics.CGRect AccessibilityFrame
		{
			get => Native is { } native ? UIAccessibility.ConvertFrameToScreenCoordinates(native.Bounds, native) : CoreGraphics.CGRect.Empty;
			set { }
		}

		[Export("accessibilityActivate")]
		public bool Activate()
		{
			// A layout answers through MAUI; without an answer VoiceOver taps the middle of the card itself.
			if (Native?.AccessibilityActivate() == true) return true;

			if (!_view.TryGetTarget(out View? view)) return false;

			foreach (TapGestureRecognizer tap in view.GestureRecognizers.OfType<TapGestureRecognizer>())
			{
				if (tap.Command is not { } command) continue;

				command.Execute(tap.CommandParameter);

				return true;
			}

			return false;
		}
	}
}
