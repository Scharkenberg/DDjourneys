using DDjourneys.Core.Contract;
using SkiaSharp;

namespace DDjourneys.Support.Sharing;

/// <summary>
/// Draws a QR code as a PNG: black on white in every theme, a module a whole number of pixels. The quiet zone is
/// part of the matrix.
/// </summary>
public static class StopShareImage
{
	/// <summary>Drawn at about twice the size the share sheet shows it, so it is sharp on dense screens.</summary>
	private const int TargetPixels = 720;

	/// <summary>Renders the code and writes it to a PNG in the cache directory; returns its path.</summary>
	public static string Render(QrMatrix qr)
	{
		string path = FileSharing.NewPicture("stop-qr");
		int module = Math.Max(1, TargetPixels / qr.Size);
		int side = module * qr.Size;

		var info = new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Premul);

		using SKSurface surface = SKSurface.Create(info);

		surface.Canvas.Clear(SKColors.White);

		using var dark = new SKPaint { Color = SKColors.Black };

		for (int y = 0; y < qr.Size; y++)
		{
			for (int x = 0; x < qr.Size; x++)
			{
				if (qr.Modules[y, x])
				{
					surface.Canvas.DrawRect(x * module, y * module, module, module, dark);
				}
			}
		}

		using SKImage image = surface.Snapshot();
		using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);

		using FileStream stream = File.Create(path);

		data.SaveTo(stream);

		return path;
	}
}
