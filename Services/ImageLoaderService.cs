using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Docnet.Core;
using Docnet.Core.Converters;
using Docnet.Core.Models;
using Docnet.Core.Readers;
using PortableView.Models;
using PortableView.Services.Model3D;

namespace PortableView.Services;

public class ImageLoaderService
{
	private static readonly string[] SupportedImageExts = new string[11]
	{
		".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tiff", ".tif", ".ico", ".heic",
		".heif"
	};

	private static readonly object PdfLock = new object();

	public static bool IsSupported(string ext)
	{
		return FileItem.DetectType(ext) != FileType.Unknown;
	}

	public BitmapSource? LoadImage(string path)
	{
		bool codecMissing;
		return LoadImage(path, out codecMissing);
	}

	public BitmapSource? LoadImage(string path, out bool codecMissing)
	{
		codecMissing = false;
		try
		{
			return LoadStandardImage(path);
		}
		catch (Exception ex)
		{
			codecMissing = IsCodecMissing(ex);
			return null;
		}
	}

	public BitmapSource? LoadImageFromBytes(byte[] data)
	{
		try
		{
			using MemoryStream bitmapStream = new MemoryStream(data);
			BitmapDecoder bitmapDecoder = BitmapDecoder.Create(bitmapStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
			BitmapFrame bitmapFrame = bitmapDecoder.Frames[0];
			if (bitmapFrame.CanFreeze)
			{
				bitmapFrame.Freeze();
			}
			return ApplyOrientation(bitmapFrame, GetOrientation(bitmapDecoder, bitmapFrame));
		}
		catch
		{
			return null;
		}
	}

	private static bool IsCodecMissing(Exception ex)
	{
		if (!(ex is NotSupportedException) && ex.HResult != -2003292336)
		{
			if (ex.InnerException != null)
			{
				return IsCodecMissing(ex.InnerException);
			}
			return false;
		}
		return true;
	}

	private static BitmapSource LoadStandardImage(string path)
	{
		using FileStream bitmapStream = File.OpenRead(path);
		BitmapDecoder bitmapDecoder = BitmapDecoder.Create(bitmapStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
		BitmapFrame bitmapFrame = bitmapDecoder.Frames[0];
		if (bitmapFrame.CanFreeze)
		{
			bitmapFrame.Freeze();
		}
		return ApplyOrientation(bitmapFrame, GetOrientation(bitmapDecoder, bitmapFrame));
	}

	/// <summary>
	/// EXIF の向き（1〜8）。JPEG と TIFF だけを見る（試して確かめたのがこの 2 つだけで、
	/// HEIC などは Windows 側で既に回している可能性があり、二重に回さないため）。分からなければ 1
	/// </summary>
	internal static int GetOrientation(BitmapDecoder decoder, BitmapFrame frame)
	{
		if (!(decoder is JpegBitmapDecoder) && !(decoder is TiffBitmapDecoder))
		{
			return 1;
		}
		try
		{
			object obj = (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation");
			if (obj is ushort num && num >= 1 && num <= 8)
			{
				return num;
			}
		}
		catch
		{
		}
		return 1;
	}

	/// <summary>保存されている向きの画像を、EXIF の向きどおりに回して（鏡像も含む）正しい向きにする</summary>
	internal static BitmapSource ApplyOrientation(BitmapSource source, int orientation)
	{
		if (orientation <= 1 || orientation > 8)
		{
			return source;
		}
		Matrix identity = Matrix.Identity;
		switch (orientation)
		{
		case 2:
			identity.Scale(-1.0, 1.0);
			break;
		case 3:
			identity.Rotate(180.0);
			break;
		case 4:
			identity.Scale(1.0, -1.0);
			break;
		case 5:
			identity.Scale(-1.0, 1.0);
			identity.Rotate(270.0);
			break;
		case 6:
			identity.Rotate(90.0);
			break;
		case 7:
			identity.Scale(-1.0, 1.0);
			identity.Rotate(90.0);
			break;
		case 8:
			identity.Rotate(270.0);
			break;
		}
		// 表示のたびに回し直さないよう、回した画素をここで一度だけ作っておく
		BitmapSource bitmapSource = new CachedBitmap(new TransformedBitmap(source, new MatrixTransform(identity)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
		bitmapSource.Freeze();
		return bitmapSource;
	}

	public (BitmapSource? frame, int totalPages) LoadPdfPage(string path, int pageIndex, int renderWidth = 1200)
	{
		try
		{
			lock (PdfLock)
			{
				using IDocReader docReader = DocLib.Instance.GetDocReader(path, new PageDimensions(renderWidth, (int)((double)renderWidth * 1.414)));
				int pageCount = docReader.GetPageCount();
				using IPageReader pageReader = docReader.GetPageReader(pageIndex);
				int pageWidth = pageReader.GetPageWidth();
				int pageHeight = pageReader.GetPageHeight();
				byte[] image = pageReader.GetImage(new NaiveTransparencyRemover(byte.MaxValue, byte.MaxValue, byte.MaxValue));
				WriteableBitmap writeableBitmap = new WriteableBitmap(pageWidth, pageHeight, 96.0, 96.0, PixelFormats.Bgra32, null);
				writeableBitmap.WritePixels(new Int32Rect(0, 0, pageWidth, pageHeight), image, pageWidth * 4, 0);
				writeableBitmap.Freeze();
				return (frame: writeableBitmap, totalPages: pageCount);
			}
		}
		catch
		{
			return (frame: null, totalPages: 0);
		}
	}

	public int GetPdfPageCount(string path)
	{
		try
		{
			lock (PdfLock)
			{
				using IDocReader docReader = DocLib.Instance.GetDocReader(path, new PageDimensions(800, 1132));
				return docReader.GetPageCount();
			}
		}
		catch
		{
			return 0;
		}
	}

	public BitmapSource? LoadThumbnail(string path, int size)
	{
		FileType fileType = FileItem.DetectType(Path.GetExtension(path).ToLowerInvariant());
		try
		{
			BitmapSource result;
			switch (fileType)
			{
			case FileType.Pdf:
				result = LoadPdfThumbnail(path, size);
				break;
			case FileType.Svg:
				result = null;
				break;
			case FileType.Model3D:
				result = ModelThumbnailService.Load(path, size);
				break;
			case FileType.Zip:
			case FileType.Rar:
				result = LoadArchiveThumbnail(path, size);
				break;
			default:
				result = LoadImageThumbnail(path, size);
				break;
			}
			return result;
		}
		catch
		{
			return null;
		}
	}

	private static BitmapSource? LoadImageThumbnail(string path, int size)
	{
		using FileStream bitmapStream = File.OpenRead(path);
		BitmapDecoder bitmapDecoder = BitmapDecoder.Create(bitmapStream, BitmapCreateOptions.None, BitmapCacheOption.Default);
		BitmapFrame bitmapFrame = bitmapDecoder.Frames[0];
		int orientation = GetOrientation(bitmapDecoder, bitmapFrame);
		bool isJpeg = bitmapDecoder is JpegBitmapDecoder;
		// JPEG は埋め込みの縮小画像を使わない（他のソフトで画像だけ編集されると、古い絵のまま残っていることがあるため）。
		// JPEG は縮小しながら読めるので、埋め込みを使わなくても速い。RAW などは読むのが重いので、これまでどおり埋め込みを使う
		if (bitmapFrame.Thumbnail != null && !isJpeg)
		{
			bitmapFrame.Thumbnail.Freeze();
			return ApplyOrientation(bitmapFrame.Thumbnail, orientation);
		}
		double num = Math.Min((double)size / (double)bitmapFrame.PixelWidth, (double)size / (double)bitmapFrame.PixelHeight);
		if (isJpeg && num < 1.0)
		{
			bitmapStream.Position = 0L;
			return ApplyOrientation(DecodeScaled(bitmapStream, bitmapFrame.PixelWidth, bitmapFrame.PixelHeight, size), orientation);
		}
		// ファイルを閉じると画素が読めなくなるので、閉じる前に画素を写し取る（小さい画像も同じ）
		WriteableBitmap writeableBitmap = ((num >= 1.0) ? new WriteableBitmap(bitmapFrame) : new WriteableBitmap(new TransformedBitmap(bitmapFrame, new ScaleTransform(num, num))));
		writeableBitmap.Freeze();
		return ApplyOrientation(writeableBitmap, orientation);
	}

	/// <summary>
	/// 縦横比を保ったまま、長い辺が size に収まる大きさで読む（元より大きくはしない）。
	/// 縦長の画像も size を超えないよう、長い辺の側を指定する
	/// </summary>
	private static BitmapSource DecodeScaled(Stream stream, int pixelWidth, int pixelHeight, int size)
	{
		BitmapImage bitmapImage = new BitmapImage();
		bitmapImage.BeginInit();
		bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
		if (pixelWidth > size || pixelHeight > size)
		{
			if (pixelWidth >= pixelHeight)
			{
				bitmapImage.DecodePixelWidth = size;
			}
			else
			{
				bitmapImage.DecodePixelHeight = size;
			}
		}
		bitmapImage.StreamSource = stream;
		bitmapImage.EndInit();
		bitmapImage.Freeze();
		return bitmapImage;
	}

	private static BitmapSource? LoadArchiveThumbnail(string path, int size)
	{
		byte[] array = ArchiveService.ReadFirstImageEntry(path);
		if (array == null)
		{
			return null;
		}
		try
		{
			int orientation = 1;
			int pixelWidth;
			int pixelHeight;
			using (MemoryStream bitmapStream = new MemoryStream(array))
			{
				BitmapDecoder bitmapDecoder = BitmapDecoder.Create(bitmapStream, BitmapCreateOptions.None, BitmapCacheOption.None);
				orientation = GetOrientation(bitmapDecoder, bitmapDecoder.Frames[0]);
				pixelWidth = bitmapDecoder.Frames[0].PixelWidth;
				pixelHeight = bitmapDecoder.Frames[0].PixelHeight;
			}
			using MemoryStream streamSource = new MemoryStream(array);
			return ApplyOrientation(DecodeScaled(streamSource, pixelWidth, pixelHeight, size), orientation);
		}
		catch
		{
			return null;
		}
	}

	private static BitmapSource? LoadPdfThumbnail(string path, int size)
	{
		try
		{
			lock (PdfLock)
			{
				using IDocReader docReader = DocLib.Instance.GetDocReader(path, new PageDimensions(size, (int)((double)size * 1.414)));
				using IPageReader pageReader = docReader.GetPageReader(0);
				int pageWidth = pageReader.GetPageWidth();
				int pageHeight = pageReader.GetPageHeight();
				byte[] image = pageReader.GetImage(new NaiveTransparencyRemover(byte.MaxValue, byte.MaxValue, byte.MaxValue));
				WriteableBitmap writeableBitmap = new WriteableBitmap(pageWidth, pageHeight, 96.0, 96.0, PixelFormats.Bgra32, null);
				writeableBitmap.WritePixels(new Int32Rect(0, 0, pageWidth, pageHeight), image, pageWidth * 4, 0);
				writeableBitmap.Freeze();
				return writeableBitmap;
			}
		}
		catch
		{
			return null;
		}
	}

	public List<string> GetZipEntries(string path)
	{
		List<string> list = new List<string>();
		try
		{
			using ZipArchive zipArchive = ZipFile.OpenRead(path);
			foreach (ZipArchiveEntry entry in zipArchive.Entries)
			{
				list.Add(entry.FullName);
			}
		}
		catch
		{
		}
		return list;
	}

	public List<string> GetSupportedFiles(string folder)
	{
		try
		{
			// エクスプローラーと同じ並び（img2 が img10 より前）
			return (from f in Directory.GetFiles(folder)
				where IsSupported(Path.GetExtension(f))
				select f).OrderBy((string f) => f, ArchiveService.Natural).ToList();
		}
		catch
		{
			return new List<string>();
		}
	}
}
