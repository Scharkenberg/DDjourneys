using DDjourneys.Support;
using Foundation;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// The glass under the content of a <see cref="Border"/> marked with <see cref="Glass"/>: the system's Liquid Glass from
/// iOS 26 on, its blur before. The system makes both solid by itself with Reduce Transparency; the high-contrast
/// colours get their own solid fill. The tint keeps text as readable as on a card.
/// </summary>
[Register("DDGlassView")]
internal sealed class GlassView : UIVisualEffectView
{
	private readonly GlassKind _kind;
	private bool _following;

	private GlassView(GlassKind kind)
		: base((UIVisualEffect?)null)
	{
		_kind = kind;
		UserInteractionEnabled = false;
		AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;

		double radius = kind switch { GlassKind.Sheet => Corners.Sheet, GlassKind.Panel => Corners.Card, _ => 20 };

		if (OperatingSystem.IsIOSVersionAtLeast(26))
		{
			CornerConfiguration =
				kind == GlassKind.Control
					? UICornerConfiguration.CreateCapsule()
					: UICornerConfiguration.CreateUniformCorners(UICornerRadius.CreateFixed((nfloat)radius));
		}
		else
		{
			Layer.CornerRadius = (nfloat)radius;
			ClipsToBounds = true;
		}

		Paint();
	}

	/// <summary>After MAUI has put a border's content in place (it clears the native view first).</summary>
	public static void Install() =>
		BorderHandler.Mapper.AppendToMapping(nameof(IContentView.Content), (handler, view) =>
		{
			if (view is not Border border || Glass.GetKind(border) is not (not GlassKind.None and var kind)) return;

			border.SetDynamicResource(VisualElement.BackgroundColorProperty, "Clear");
			border.StrokeThickness = 0;
			border.Opacity = 1; // the system draws no glass in a translucent view

			UIView native = handler.PlatformView;

			native.InsertSubview(new GlassView(kind) { Frame = native.Bounds }, 0);
		});

	/// <summary>What dims under the finger: only the content of a glass view, glass cannot be translucent.</summary>
	public static UIView Dimmable(UIView native) =>
		native.Subviews is [GlassView, _, ..] views ? views[1] : native;

	public override void MovedToWindow()
	{
		base.MovedToWindow();

		bool shown = Window is not null;

		if (shown) Paint();

		Theme.Follow(OnTheme, ref _following, shown);
	}

	private void OnTheme(object? sender, EventArgs e) => Paint();

	private void Paint()
	{
		if (Theme.ColorId == ColorCatalog.ContrastId)
		{
			Effect = null;
			BackgroundColor = _kind == GlassKind.Control ? UIColor.Clear : Theme.ColorOf("Surface", Colors.White).ToPlatform();

			return;
		}

		BackgroundColor = null;

		if (!OperatingSystem.IsIOSVersionAtLeast(26))
		{
			Effect = UIBlurEffect.FromStyle(_kind == GlassKind.Sheet ? UIBlurEffectStyle.SystemThickMaterial : UIBlurEffectStyle.SystemMaterial);

			return;
		}

		UIGlassEffect glass = UIGlassEffect.Create(UIGlassEffectStyle.Regular);

		if (_kind != GlassKind.Control)
		{
			glass.TintColor = Theme.ColorOf("Surface", Colors.White).WithAlpha(_kind == GlassKind.Sheet ? 0.72f : 0.6f).ToPlatform();
		}

		Effect = glass;
	}
}
