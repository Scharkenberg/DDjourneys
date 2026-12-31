using System.ComponentModel;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.Controls.Handlers.Items2;
using Microsoft.Maui.Handlers;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// The app's cards draw the only contour: the native text field frame goes, and the date and time fields (text fields
/// with wheels) get the room the frame used to give their text. The caret's colour comes with the window (IosLifecycle.Tint).
/// </summary>
internal static class NativeStyling
{
	private const string Key = "DDjourneysNoNativeFrame";

	public static void Install()
	{
		PlainBorder.Install();
		GlassView.Install();
		SpokenGroup.Install();
		ListHandler.Install();

		EntryHandler.Mapper.AppendToMapping(Key, (handler, view) =>
		{
			handler.PlatformView.BorderStyle = UITextBorderStyle.None;

			// MAUI floats a round X over the page, and a tap on it counts as Enter: in the place search it chose the first
			// place. Every keyboard of the app has its own Enter key, and scrolling puts it away.
			handler.PlatformView.InputAccessoryView = null;

			// The native frame gave the field its height; without it the field is as low as its text. 48 as on Android.
			if (view is Entry { MinimumHeightRequest: < 0 } entry) entry.MinimumHeightRequest = 48;
		});
		DatePickerHandler.Mapper.AppendToMapping(Key, (handler, _) => Field(handler.PlatformView));
		TimePickerHandler.Mapper.AppendToMapping(Key, (handler, _) => Field(handler.PlatformView));

		// Words that do not fit a button at a large text size get smaller there; UIKit cut them off.
		ButtonHandler.Mapper.AppendToMapping(Key, (handler, _) =>
		{
			if (handler.PlatformView.TitleLabel is not { } words) return;

			words.AdjustsFontSizeToFitWidth = true;
			words.MinimumScaleFactor = 0.6f;
		});

		// A row that goes on sideways fades out at that end, as on Android: a cut stop name or chip looked like a mistake.
		ScrollViewHandler.Mapper.AppendToMapping(Key, (handler, view) =>
		{
			if (view is not ScrollView { Orientation: ScrollOrientation.Horizontal } strip)
			{
				if (handler.PlatformView is UIScrollView page) page.KeyboardDismissMode = UIScrollViewKeyboardDismissMode.OnDrag;

				return;
			}

			strip.PropertyChanged -= OnStripChanged;
			strip.PropertyChanged += OnStripChanged;
			Fade(strip);
		});

		// MAUI switches the system's insets off for lists: one that fills the page runs under the tab bar and must end above it.
		CollectionViewHandler2.Mapper.AppendToMapping(Key, (handler, view) =>
		{
			for (Element? above = view.Parent; above is not null; above = above.Parent)
			{
				if (above is ScrollView) return;
			}

			UICollectionView? list = handler.PlatformView as UICollectionView
				?? handler.PlatformView.Subviews.OfType<UICollectionView>().FirstOrDefault();
			list?.ContentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentBehavior.Automatic;
			list?.KeyboardDismissMode = UIScrollViewKeyboardDismissMode.OnDrag;
		});
	}

	private const double FadeWidth = 20;

	private static void OnStripChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName is nameof(ScrollView.ScrollX) or nameof(ScrollView.ContentSize) or nameof(ScrollView.Width) or nameof(ScrollView.Height))
		{
			Fade((ScrollView)sender!);
		}
	}

	private static void Fade(ScrollView strip)
	{
		if (strip.Handler?.PlatformView is not UIScrollView native || strip.Width <= 0 || strip.Height <= 0) return;

		double x = native.ContentOffset.X;
		bool before = x > 1;
		bool after = strip.ContentSize.Width - x - strip.Width > 1;

		if (!before && !after)
		{
			native.Layer.Mask = null;

			return;
		}

		// The mask lies in the scrolled content's coordinates, so it moves along with every scroll step, without animation.
		CATransaction.Begin();
		CATransaction.DisableActions = true;

		if (native.Layer.Mask is not CAGradientLayer mask)
		{
			mask = new CAGradientLayer { StartPoint = new CGPoint(0, 0.5), EndPoint = new CGPoint(1, 0.5) };
			native.Layer.Mask = mask;
		}

		double share = Math.Min(0.5, FadeWidth / strip.Width);
		CGColor solid = UIColor.Black.CGColor, clear = UIColor.Clear.CGColor;
		mask.Colors = [before ? clear : solid, solid, solid, after ? clear : solid];
		mask.Locations = [0, new NSNumber(share), new NSNumber(1 - share), 1];
		mask.Frame = new CGRect(x, 0, strip.Width, strip.Height);
		CATransaction.Commit();
	}

	private static void Field(UITextField field)
	{
		field.BorderStyle = UITextBorderStyle.None;
		field.Layer.CornerRadius = (nfloat)Support.Corners.Control;
		field.LeftView = new UIView(new CGRect(0, 0, 10, 1));
		field.LeftViewMode = UITextFieldViewMode.Always;
		field.RightView = new UIView(new CGRect(0, 0, 10, 1));
		field.RightViewMode = UITextFieldViewMode.Always;
	}
}
