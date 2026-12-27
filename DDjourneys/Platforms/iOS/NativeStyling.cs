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
		EntryHandler.Mapper.AppendToMapping(Key, (handler, _) => handler.PlatformView.BorderStyle = UITextBorderStyle.None);
		DatePickerHandler.Mapper.AppendToMapping(Key, (handler, _) => Field(handler.PlatformView));
		TimePickerHandler.Mapper.AppendToMapping(Key, (handler, _) => Field(handler.PlatformView));
	}

	private static void Field(UITextField field)
	{
		field.BorderStyle = UITextBorderStyle.None;
		field.Layer.CornerRadius = 4;
		field.LeftView = new UIView(new CoreGraphics.CGRect(0, 0, 10, 1));
		field.LeftViewMode = UITextFieldViewMode.Always;
		field.RightView = new UIView(new CoreGraphics.CGRect(0, 0, 10, 1));
		field.RightViewMode = UITextFieldViewMode.Always;
	}
}
