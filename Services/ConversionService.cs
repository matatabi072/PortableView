using System;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PortableView.Services;

public class ConversionService
{
	public static readonly string[] SupportedOutputFormats = new string[5] { "JPG", "PNG", "BMP", "TIFF", "GIF" };

	public bool Convert(string sourcePath, string outputPath, string targetFormat, int jpegQuality = 90)
	{
		try
		{
			BitmapFrame item;
			int orientation;
			bool sourceIsJpeg;
			bool sourceIsTiff;
			using (FileStream bitmapStream = File.OpenRead(sourcePath))
			{
				BitmapDecoder bitmapDecoder = BitmapDecoder.Create(bitmapStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
				item = bitmapDecoder.Frames[0];
				orientation = ImageLoaderService.GetOrientation(bitmapDecoder, item);
				sourceIsJpeg = bitmapDecoder is JpegBitmapDecoder;
				sourceIsTiff = bitmapDecoder is TiffBitmapDecoder;
			}
			string text = targetFormat.ToUpperInvariant();
			bool flag = text == "JPG" || text == "JPEG" || text == "BMP";
			if (orientation > 1 || (flag && HasTransparency(item)))
			{
				// 画像の向きどおりに回し、透明な部分は白で塗る（JPG・BMP は透明を持てず、そのままだと黒くなるため）。
				// 画素を作り直すので、メタデータは同じ形式どうしのときだけ写し、向きは「回転なし」にする
				BitmapSource bitmapSource = ImageLoaderService.ApplyOrientation(item, orientation);
				if (flag && HasTransparency(bitmapSource))
				{
					bitmapSource = FlattenOnWhite(bitmapSource);
				}
				BitmapMetadata? bitmapMetadata = null;
				bool flag2 = text == "JPG" || text == "JPEG";
				if ((sourceIsJpeg && flag2) || (sourceIsTiff && text == "TIFF"))
				{
					try
					{
						bitmapMetadata = (item.Metadata as BitmapMetadata)?.Clone();
						bitmapMetadata?.SetQuery("System.Photo.Orientation", (ushort)1);
					}
					catch
					{
						bitmapMetadata = null;
					}
				}
				item = BitmapFrame.Create(bitmapSource, null, bitmapMetadata, null);
			}
			BitmapEncoder bitmapEncoder;
			switch (targetFormat.ToUpperInvariant())
			{
			case "JPG":
			case "JPEG":
				bitmapEncoder = new JpegBitmapEncoder
				{
					QualityLevel = jpegQuality
				};
				break;
			case "PNG":
				bitmapEncoder = new PngBitmapEncoder();
				break;
			case "BMP":
				bitmapEncoder = new BmpBitmapEncoder();
				break;
			case "TIFF":
				bitmapEncoder = new TiffBitmapEncoder();
				break;
			case "GIF":
				bitmapEncoder = new GifBitmapEncoder();
				break;
			default:
				throw new NotSupportedException("Format " + targetFormat + " not supported");
			}
			BitmapEncoder bitmapEncoder2 = bitmapEncoder;
			bitmapEncoder2.Frames.Add(item);
			// 途中で失敗しても既存のファイルを壊さないよう、別名に書いてから置き換える
			string text2 = outputPath + ".converting.tmp";
			try
			{
				using (FileStream stream = File.Create(text2))
				{
					bitmapEncoder2.Save(stream);
				}
				File.Move(text2, outputPath, overwrite: true);
			}
			finally
			{
				try
				{
					if (File.Exists(text2))
					{
						File.Delete(text2);
					}
				}
				catch
				{
				}
			}
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static bool HasTransparency(BitmapSource source)
	{
		PixelFormat format = source.Format;
		if (format == PixelFormats.Bgra32 || format == PixelFormats.Pbgra32 || format == PixelFormats.Rgba64 || format == PixelFormats.Prgba64 || format == PixelFormats.Rgba128Float || format == PixelFormats.Prgba128Float)
		{
			return true;
		}
		BitmapPalette? palette = source.Palette;
		if (palette != null)
		{
			return palette.Colors.Any((Color c) => c.A < byte.MaxValue);
		}
		return false;
	}

	/// <summary>白い背景に重ねた画像を作る（透明度を反映して白と混ぜる）</summary>
	private static BitmapSource FlattenOnWhite(BitmapSource source)
	{
		FormatConvertedBitmap formatConvertedBitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0.0);
		int pixelWidth = formatConvertedBitmap.PixelWidth;
		int pixelHeight = formatConvertedBitmap.PixelHeight;
		int num = checked(pixelWidth * 4);
		byte[] array = new byte[checked(num * pixelHeight)];
		formatConvertedBitmap.CopyPixels(array, num, 0);
		int num2 = checked(pixelWidth * 3);
		byte[] array2 = new byte[checked(num2 * pixelHeight)];
		for (int i = 0; i < pixelHeight; i++)
		{
			for (int j = 0; j < pixelWidth; j++)
			{
				int num3 = i * num + j * 4;
				int num4 = i * num2 + j * 3;
				int num5 = array[num3 + 3];
				for (int k = 0; k < 3; k++)
				{
					array2[num4 + k] = (byte)((array[num3 + k] * num5 + 255 * (255 - num5) + 127) / 255);
				}
			}
		}
		BitmapSource bitmapSource = BitmapSource.Create(pixelWidth, pixelHeight, source.DpiX, source.DpiY, PixelFormats.Bgr24, null, array2, num2);
		bitmapSource.Freeze();
		return bitmapSource;
	}

	public string SuggestOutputPath(string sourcePath, string targetFormat, string? outputFolder = null)
	{
		string path = outputFolder ?? Path.GetDirectoryName(sourcePath) ?? "";
		string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(sourcePath);
		string text = "." + targetFormat.ToLowerInvariant();
		string text2 = Path.Combine(path, fileNameWithoutExtension + text);
		if (!File.Exists(text2))
		{
			return text2;
		}
		for (int i = 2; i < 1000; i++)
		{
			string text3 = Path.Combine(path, $"{fileNameWithoutExtension}_{i}{text}");
			if (!File.Exists(text3))
			{
				return text3;
			}
		}
		return text2;
	}
}
