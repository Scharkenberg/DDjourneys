using System.Collections;
using QRCoder;

namespace DDjourneys.Core.Contract;

/// <summary>
/// A QR code as its module matrix, with the standard quiet zone of four modules on every side (the engine adds it).
/// </summary>
/// <param name="Modules">Dark modules as <c>modules[y, x]</c>, quiet zone included.</param>
public sealed record QrMatrix(bool[,] Modules, int Version)
{
	/// <summary>The side length in modules, quiet zone included.</summary>
	public int Size => Modules.GetLength(0);
}

/// <summary>The one call of the vendored QR engine.</summary>
public static class QrCode
{
	/// <summary>About 15 % may be damaged; Q and H make the code denser, which scans worse from a screen.</summary>
	public const QRCodeGenerator.ECCLevel EccLevel = QRCodeGenerator.ECCLevel.M;

	/// <summary>Encodes the payload at error correction level M. Throws when the payload cannot fit a QR code.</summary>
	public static QrMatrix Encode(string payload)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(payload);

		using QRCodeData data = QRCodeGenerator.GenerateQrCode(payload, EccLevel);

		int size = data.ModuleMatrix.Count;
		var modules = new bool[size, size];

		for (int y = 0; y < size; y++)
		{
			BitArray row = data.ModuleMatrix[y];

			for (int x = 0; x < size; x++)
			{
				modules[y, x] = row[x];
			}
		}

		return new QrMatrix(modules, data.Version);
	}
}
