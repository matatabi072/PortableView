using System;
using System.Buffers;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PortableView.Services;

public static class ImageAdjustService
{
	public static bool IsNeutral(double brightness, double contrast)
	{
		return brightness == 0.0 && contrast == 0.0;
	}

	// Returns a frozen copy for display only; the source bitmap is left untouched.
	public static BitmapSource Apply(BitmapSource source, double brightness, double contrast)
	{
		FormatConvertedBitmap converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0.0);
		int width = converted.PixelWidth;
		int height = converted.PixelHeight;
		int stride = checked(width * 4);
		// Dragging a slider allocates this once per update, so large images would otherwise pile up until the next GC.
		byte[] pixels = ArrayPool<byte>.Shared.Rent(checked(stride * height));
		try
		{
			converted.CopyPixels(pixels, stride, 0);
			byte[] table = BuildTable(brightness, contrast);
			Parallel.For(0, height, delegate(int y)
			{
				int rowEnd = (y + 1) * stride;
				for (int i = y * stride; i < rowEnd; i += 4)
				{
					pixels[i] = table[pixels[i]];
					pixels[i + 1] = table[pixels[i + 1]];
					pixels[i + 2] = table[pixels[i + 2]];
				}
			});
			double dpiX = (source.DpiX > 0.0) ? source.DpiX : 96.0;
			double dpiY = (source.DpiY > 0.0) ? source.DpiY : 96.0;
			BitmapSource result = BitmapSource.Create(width, height, dpiX, dpiY, PixelFormats.Bgra32, null, pixels, stride);
			result.Freeze();
			return result;
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(pixels);
		}
	}

	// brightness and contrast are both -100 to 100, where 0 leaves the value unchanged.
	private static byte[] BuildTable(double brightness, double contrast)
	{
		double gain = (contrast >= 0.0) ? (1.0 + contrast / 50.0) : (1.0 + contrast / 100.0);
		double offset = brightness * 255.0 / 100.0;
		byte[] table = new byte[256];
		for (int i = 0; i < 256; i++)
		{
			table[i] = (byte)Math.Clamp(Math.Round((i - 127.5) * gain + 127.5 + offset), 0.0, 255.0);
		}
		return table;
	}
}
