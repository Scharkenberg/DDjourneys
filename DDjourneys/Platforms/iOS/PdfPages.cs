using CoreGraphics;
using UIKit;

namespace DDjourneys.Support;

public static partial class PdfPages
{
	public static partial Task<IPdfPage> OpenAsync(string path, CancellationToken cancellationToken) =>
		Task.Run<IPdfPage>(
			() =>
			{
				CGPDFDocument document = CGPDFDocument.FromFile(path) ?? throw new IOException($"The PDF '{path}' could not be opened.");

				if (document.Pages < 1 || document.GetPage(1) is not { } page)
				{
					document.Dispose();

					throw new InvalidDataException("The PDF has no page.");
				}

				return new QuartzPdfPage(document, page);
			},
			cancellationToken);

	private sealed class QuartzPdfPage : IPdfPage
	{
		private readonly Lock _gate = new();
		private readonly CGPDFDocument _document;
		private readonly CGPDFPage _page;
		private readonly double _width;
		private readonly double _height;
		private bool _disposed;

		public QuartzPdfPage(CGPDFDocument document, CGPDFPage page)
		{
			_document = document;
			_page = page;

			CGRect box = page.GetBoxRect(CGPDFBox.Crop);
			bool turned = page.RotationAngle % 180 != 0;

			_width = turned ? box.Height : box.Width;
			_height = turned ? box.Width : box.Height;
		}

		public double Aspect => _height > 0 ? _width / _height : 1;

		public Task<byte[]> RenderPngAsync(double left, double top, double width, double height, int pixelWidth, int pixelHeight,
			CancellationToken cancellationToken) =>
			Task.Run(
				() =>
				{
					lock (_gate)
					{
						ObjectDisposedException.ThrowIf(_disposed, this);
						cancellationToken.ThrowIfCancellationRequested();

						using CGColorSpace space = CGColorSpace.CreateDeviceRGB();
						using var context = new CGBitmapContext(IntPtr.Zero, pixelWidth, pixelHeight, 8, 0, space, CGImageAlphaInfo.PremultipliedLast);

						context.SetFillColor(1, 1, 1, 1);
						context.FillRect(new CGRect(0, 0, pixelWidth, pixelHeight));
						context.InterpolationQuality = CGInterpolationQuality.High;

						// The wanted part fills the bitmap. PDF and bitmap both count from the bottom, the part from the top.
						context.ScaleCTM((nfloat)(pixelWidth / (width * _width)), (nfloat)(pixelHeight / (height * _height)));
						context.TranslateCTM((nfloat)(-left * _width), (nfloat)(-(1 - top - height) * _height));
						context.ConcatCTM(_page.GetDrawingTransform(CGPDFBox.Crop, new CGRect(0, 0, _width, _height), 0, true));
						context.DrawPDFPage(_page);

						using CGImage image = context.ToImage() ?? throw new InvalidOperationException("The PDF part could not be drawn.");
						using var picture = new UIImage(image);
						using Foundation.NSData png = picture.AsPNG() ?? throw new InvalidOperationException("The PDF part could not be written.");

						return png.ToArray();
					}
				},
				cancellationToken);

		public void Dispose()
		{
			lock (_gate)
			{
				if (_disposed) return;

				_disposed = true;
				_page.Dispose();
				_document.Dispose();
			}
		}
	}
}
