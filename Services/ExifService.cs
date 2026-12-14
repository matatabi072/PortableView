using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using MetadataExtractor;
using PortableView.Models;

namespace PortableView.Services;

public class ExifService
{
	private const int TagImageDescription = 270;

	private const int TagArtist = 315;

	private const int TagDateTime = 306;

	private const int TagCopyright = 33432;

	private const int TagDateTimeOriginal = 36867;

	private const int TagXPTitle = 40091;

	private const int TagXPComment = 40092;

	private const int TagXPAuthor = 40093;

	private const int TagXPKeywords = 40094;

	private const int TagOrientation = 274;

	private const int TagIccProfile = 34675;

	private const int TagXmp = 700;

	private const string NsDc = "http://purl.org/dc/elements/1.1/";

	private const string NsXmp = "http://ns.adobe.com/xap/1.0/";

	private const string NsExif = "http://ns.adobe.com/exif/1.0/";

	private const string NsPhotoshop = "http://ns.adobe.com/photoshop/1.0/";

	private const string NsTiff = "http://ns.adobe.com/tiff/1.0/";

	private const string XmpHeader = "http://ns.adobe.com/xap/1.0/\0";

	public static bool CanEditFile(string path)
	{
		switch (Path.GetExtension(path).ToLowerInvariant())
		{
		case ".jpg":
		case ".jpeg":
		case ".tif":
		case ".tiff":
			return true;
		default:
			return false;
		}
	}

	public List<ExifEntry> ReadExif(string filePath)
	{
		List<ExifEntry> list = new List<ExifEntry>();
		try
		{
			foreach (MetadataExtractor.Directory item in ImageMetadataReader.ReadMetadata(filePath))
			{
				foreach (Tag tag in item.Tags)
				{
					list.Add(new ExifEntry
					{
						Directory = item.Name,
						TagName = tag.Name,
						Value = (tag.Description ?? "")
					});
				}
			}
		}
		catch
		{
		}
		return list;
	}

	public ExifEditFields ReadEditableFields(string path)
	{
		ExifEditFields exifEditFields = new ExifEditFields();
		if (!CanEditFile(path))
		{
			return exifEditFields;
		}
		try
		{
			using FileStream stream = File.OpenRead(path);
			Image img = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
			try
			{
				exifEditFields.Title = FirstNonEmpty(Get(40091, utf16: true), Get(270, utf16: false));
				exifEditFields.Author = FirstNonEmpty(Get(40093, utf16: true), Get(315, utf16: false));
				exifEditFields.Keywords = Get(40094, utf16: true);
				exifEditFields.Comment = Get(40092, utf16: true);
				exifEditFields.Copyright = Get(33432, utf16: false);
				exifEditFields.DateTaken = FirstNonEmpty(Get(36867, utf16: false), Get(306, utf16: false));
			}
			finally
			{
				if (img != null)
				{
					((IDisposable)img).Dispose();
				}
			}
			string Get(int id, bool utf16)
			{
				try
				{
					PropertyItem propertyItem = img.PropertyItems.FirstOrDefault((PropertyItem p) => p.Id == id);
					if (propertyItem?.Value == null || propertyItem.Value.Length == 0)
					{
						return "";
					}
					return (utf16 ? Encoding.Unicode.GetString(propertyItem.Value) : Encoding.UTF8.GetString(propertyItem.Value)).TrimEnd('\0').Trim();
				}
				catch
				{
					return "";
				}
			}
		}
		catch
		{
		}
		return exifEditFields;
	}

	private static string FirstNonEmpty(string a, string b)
	{
		if (a.Length <= 0)
		{
			return b;
		}
		return a;
	}

	public bool WriteEditableFields(string path, ExifEditFields f, out string? error)
	{
		error = null;
		if (!CanEditFile(path))
		{
			error = "EXIFの書き込みはJPEGまたはTIFF形式のみ対応しています。";
			return false;
		}
		DateTime? dateTime = null;
		if (!string.IsNullOrWhiteSpace(f.DateTaken))
		{
			if (!TryParseExifDate(f.DateTaken, out var result))
			{
				error = "撮影日時の形式が不正です。例: 2026:06:10 12:34:56";
				return false;
			}
			dateTime = result;
		}
		string text = path + ".tmp";
		try
		{
			// 書き換える項目は XMP 側の同じ項目を消す（Windows は XMP を優先して読むので、古い値が見え続けるのを防ぐ）。
			// 値を変えていない項目の XMP は残す
			ExifEditFields before = ReadEditableFields(path);
			List<(string Ns, string Name)> xmpRemove = ChangedXmpProperties(before, f, dateTime.HasValue);
			byte[] originalBytes = File.ReadAllBytes(path);
			string ext = Path.GetExtension(path).ToLowerInvariant();
			if (ext == ".tif" || ext == ".tiff")
			{
				// TIFF は書き換えた項目だけを差し替える（画素や GPS・メーカーノートなど、他の情報は元のバイトのまま残す）
				File.WriteAllBytes(text, RewriteTiffFields(originalBytes, before, f, dateTime, xmpRemove));
			}
			else
			{
			// Image.FromStream の画像は保存が終わるまでストリームを開いておく必要がある
			using MemoryStream stream = new MemoryStream(originalBytes);
			Image img = Image.FromStream(stream);
			using (img)
			{
				if (IsMultiPageTiff(img, path))
				{
					error = "複数ページのTIFFは編集できません（2ページ目以降が失われるため）。";
					return false;
				}
				PropertyItem proto = img.PropertyItems.FirstOrDefault() ?? ((PropertyItem)RuntimeHelpers.GetUninitializedObject(typeof(PropertyItem)));
				SetTag(40091, Utf(f.Title), 1);
				SetTag(270, Utf8(f.Title), 2);
				SetTag(40093, Utf(f.Author), 1);
				SetTag(315, Utf8(f.Author), 2);
				SetTag(40094, Utf(f.Keywords), 1);
				SetTag(40092, Utf(f.Comment), 1);
				SetTag(33432, Utf8(f.Copyright), 2);
				if (dateTime.HasValue)
				{
					byte[] value = Utf8(dateTime.Value.ToString("yyyy:MM:dd HH:mm:ss"));
					SetTag(36867, value, 2);
					SetTag(306, value, 2);
				}
				{
					ImageCodecInfo encoder = ImageCodecInfo.GetImageEncoders().First((ImageCodecInfo c) => c.FormatID == ImageFormat.Jpeg.Guid);
					using EncoderParameters encoderParameters = new EncoderParameters(1);
					encoderParameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
					img.Save(text, encoder, encoderParameters);
					// 保存し直した JPEG からは EXIF だけを取り出し、元の圧縮データに付け替える（画質を落とさない）
					File.WriteAllBytes(text, SpliceJpegMetadata(originalBytes, File.ReadAllBytes(text), clearAll: false, xmpRemove));
				}
				void SetTag(int id, byte[] array, short type)
				{
					if (array.Length == 0)
					{
						try
						{
							img.RemovePropertyItem(id);
							return;
						}
						catch
						{
							return;
						}
					}
					PropertyItem propertyItem;
					try
					{
						propertyItem = img.GetPropertyItem(id) ?? proto;
					}
					catch
					{
						propertyItem = proto;
					}
					propertyItem.Id = id;
					propertyItem.Type = type;
					propertyItem.Value = array;
					propertyItem.Len = array.Length;
					img.SetPropertyItem(propertyItem);
				}
			}
			}
			string backupPath = GetBackupPath(path);
			bool createdBackup = false;
			if (!File.Exists(backupPath))
			{
				File.Copy(path, backupPath);
				createdBackup = true;
			}
			try
			{
				File.Move(text, path, overwrite: true);
			}
			catch
			{
				// 置き換えに失敗したら、今回作ったバックアップは消す（前からあるものは残す）
				if (createdBackup)
				{
					try
					{
						// 元が読み取り専用だと、コピーしたバックアップも読み取り専用になっていて消せないので外す
						File.SetAttributes(backupPath, File.GetAttributes(backupPath) & ~FileAttributes.ReadOnly);
						File.Delete(backupPath);
					}
					catch
					{
					}
				}
				throw;
			}
			return true;
		}
		catch (Exception ex)
		{
			error = ErrorMessages.Describe(ex, "保存");
			try
			{
				if (File.Exists(text))
				{
					File.Delete(text);
				}
			}
			catch
			{
			}
			return false;
		}
		static byte[] Utf(string s)
		{
			if (s.Length != 0)
			{
				return Encoding.Unicode.GetBytes(s + "\0");
			}
			return Array.Empty<byte>();
		}
		static byte[] Utf8(string s)
		{
			if (s.Length != 0)
			{
				return Encoding.UTF8.GetBytes(s + "\0");
			}
			return Array.Empty<byte>();
		}
	}

	public bool ClearExif(string path, out string? error)
	{
		error = null;
		if (!CanEditFile(path))
		{
			error = "EXIFの消去はJPEGまたはTIFF形式のみ対応しています。";
			return false;
		}
		string text = path + ".tmp";
		try
		{
			byte[] originalBytes = File.ReadAllBytes(path);
			// Image.FromStream の画像は保存が終わるまでストリームを開いておく必要がある
			using MemoryStream stream = new MemoryStream(originalBytes);
			Image image = Image.FromStream(stream);
			using (image)
			{
				if (IsMultiPageTiff(image, path))
				{
					error = "複数ページのTIFFは編集できません（2ページ目以降が失われるため）。";
					return false;
				}
				string text2 = Path.GetExtension(path).ToLowerInvariant();
				if ((text2 == ".tif" || text2 == ".tiff") ? true : false)
				{
					// TIFF は WIC で画素をそのまま写す（GDI+ だと 24 ビットの画像が 32 ビットに変わるため）。
					// 向きと色プロファイルは個人情報ではなく、消すと見た目が変わるので残す
					ClearTiffWithWic(originalBytes, text, image.PropertyIdList.Contains(TagIccProfile));
				}
				else
				{
					// RemovePropertyItem で消しても保存時に元データのタグが残るので、新しい画像に向きだけを付けて EXIF を作る
					using Bitmap bitmap = new Bitmap(image);
					bitmap.SetResolution(image.HorizontalResolution, image.VerticalResolution);
					if (image.PropertyIdList.Contains(TagOrientation))
					{
						bitmap.SetPropertyItem(image.GetPropertyItem(TagOrientation));
					}
					ImageCodecInfo encoder = ImageCodecInfo.GetImageEncoders().First((ImageCodecInfo c) => c.FormatID == ImageFormat.Jpeg.Guid);
					using EncoderParameters encoderParameters = new EncoderParameters(1);
					encoderParameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
					bitmap.Save(text, encoder, encoderParameters);
					// 作った EXIF だけを元の圧縮データに付け替え、ほかのメタデータ（XMP など）は捨てる。色プロファイルは元のまま残す
					File.WriteAllBytes(text, SpliceJpegMetadata(originalBytes, File.ReadAllBytes(text), clearAll: true));
				}
			}
			string backupPath = GetBackupPath(path);
			bool createdBackup = false;
			if (!File.Exists(backupPath))
			{
				File.Copy(path, backupPath);
				createdBackup = true;
			}
			try
			{
				File.Move(text, path, overwrite: true);
			}
			catch
			{
				// 置き換えに失敗したら、今回作ったバックアップは消す（前からあるものは残す）
				if (createdBackup)
				{
					try
					{
						// 元が読み取り専用だと、コピーしたバックアップも読み取り専用になっていて消せないので外す
						File.SetAttributes(backupPath, File.GetAttributes(backupPath) & ~FileAttributes.ReadOnly);
						File.Delete(backupPath);
					}
					catch
					{
					}
				}
				throw;
			}
			return true;
		}
		catch (Exception ex)
		{
			error = ErrorMessages.Describe(ex, "消去");
			try
			{
				if (File.Exists(text))
				{
					File.Delete(text);
				}
			}
			catch
			{
			}
			return false;
		}
	}

	private readonly record struct JpegSegment(int Marker, int Start, int Length);

	/// <summary>
	/// JPEG の先頭（SOS の手前まで）の区画を読む。圧縮データの始まり（SOS の位置）を scanStart に返す。
	/// 構造が読めないときは例外（そのときは保存しない）
	/// </summary>
	private static List<JpegSegment> ReadJpegSegments(byte[] data, out int scanStart)
	{
		if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
		{
			throw new InvalidDataException("JPEG の構造を読めません。");
		}
		List<JpegSegment> list = new List<JpegSegment>();
		int num = 2;
		while (true)
		{
			if (num + 1 >= data.Length || data[num] != 0xFF)
			{
				throw new InvalidDataException("JPEG の構造を読めません。");
			}
			int num2 = data[num + 1];
			if (num2 == 0xFF)
			{
				// 区画の間の詰め物
				num++;
				continue;
			}
			if (num2 == 0xDA)
			{
				scanStart = num;
				return list;
			}
			if (num2 == 0x01 || (num2 >= 0xD0 && num2 <= 0xD7))
			{
				list.Add(new JpegSegment(num2, num, 2));
				num += 2;
				continue;
			}
			if (num2 == 0xD9 || num + 3 >= data.Length)
			{
				throw new InvalidDataException("JPEG の構造を読めません。");
			}
			int num3 = (data[num + 2] << 8) | data[num + 3];
			if (num3 < 2 || num + 2 + num3 > data.Length)
			{
				throw new InvalidDataException("JPEG の構造を読めません。");
			}
			list.Add(new JpegSegment(num2, num, 2 + num3));
			num += 2 + num3;
		}
	}

	private static bool SegmentStartsWith(byte[] data, JpegSegment seg, string id)
	{
		byte[] bytes = Encoding.ASCII.GetBytes(id);
		if (seg.Length < 4 + bytes.Length)
		{
			return false;
		}
		return data.AsSpan(seg.Start + 4, bytes.Length).SequenceEqual(bytes);
	}

	private static bool IsExifSegment(byte[] data, JpegSegment seg)
	{
		if (seg.Marker == 0xE1)
		{
			return SegmentStartsWith(data, seg, "Exif\0\0");
		}
		return false;
	}

	/// <summary>
	/// 元の JPEG の圧縮データ（画素）には手を付けず、EXIF の区画だけを GDI+ で保存し直した JPEG のものに差し替える。
	/// clearAll のときは、表示に必要な区画（JFIF・色プロファイル・Adobe の色変換・量子化表など）以外のメタデータも捨てる
	/// </summary>
	private static byte[] SpliceJpegMetadata(byte[] original, byte[] reencoded, bool clearAll, List<(string Ns, string Name)>? xmpRemove = null)
	{
		int scanStart;
		List<JpegSegment> list = ReadJpegSegments(original, out scanStart);
		int scanStart2;
		JpegSegment? jpegSegment = ReadJpegSegments(reencoded, out scanStart2).Where((JpegSegment x) => IsExifSegment(reencoded, x)).Cast<JpegSegment?>()
			.FirstOrDefault();
		using MemoryStream memoryStream = new MemoryStream(original.Length + (jpegSegment?.Length ?? 0));
		memoryStream.Write(original, 0, 2);
		bool exifWritten = false;
		int num = 0;
		// JFIF（APP0）は先頭に置く決まりなので、EXIF はその後ろに入れる
		while (num < list.Count && list[num].Marker == 0xE0)
		{
			memoryStream.Write(original, list[num].Start, list[num].Length);
			num++;
		}
		WriteExif();
		for (; num < list.Count; num++)
		{
			JpegSegment seg = list[num];
			if (IsExifSegment(original, seg))
			{
				continue;
			}
			if (clearAll && !KeepWhenClearing(seg))
			{
				continue;
			}
			if (!clearAll && xmpRemove != null && xmpRemove.Count > 0 && seg.Marker == 0xE1 && SegmentStartsWith(original, seg, XmpHeader))
			{
				// 書き換えた項目を XMP から消す。読めない XMP は、修正前と同じく丸ごと捨てる
				int num4 = 4 + XmpHeader.Length;
				byte[]? array = CleanXmp(original.AsSpan(seg.Start + num4, seg.Length - num4).ToArray(), xmpRemove);
				if (array != null && 2 + XmpHeader.Length + array.Length <= 0xFFFF)
				{
					int num5 = 2 + XmpHeader.Length + array.Length;
					memoryStream.WriteByte(0xFF);
					memoryStream.WriteByte(0xE1);
					memoryStream.WriteByte((byte)(num5 >> 8));
					memoryStream.WriteByte((byte)(num5 & 0xFF));
					memoryStream.Write(Encoding.ASCII.GetBytes(XmpHeader));
					memoryStream.Write(array);
				}
				continue;
			}
			memoryStream.Write(original, seg.Start, seg.Length);
		}
		memoryStream.Write(original, scanStart, original.Length - scanStart);
		return memoryStream.ToArray();
		bool KeepWhenClearing(JpegSegment x)
		{
			int marker = x.Marker;
			if (marker == 0xFE)
			{
				// コメント
				return false;
			}
			if (marker < 0xE0 || marker > 0xEF)
			{
				return true;
			}
			if (marker == 0xE0 || marker == 0xEE)
			{
				return true;
			}
			if (marker == 0xE2)
			{
				return SegmentStartsWith(original, x, "ICC_PROFILE\0");
			}
			return false;
		}
		void WriteExif()
		{
			if (!exifWritten && jpegSegment.HasValue)
			{
				memoryStream.Write(reencoded, jpegSegment.Value.Start, jpegSegment.Value.Length);
				exifWritten = true;
			}
		}
	}

	/// <summary>編集欄の値が変わった項目について、XMP 側で同じ意味を持つ項目の一覧</summary>
	private static List<(string Ns, string Name)> ChangedXmpProperties(ExifEditFields before, ExifEditFields after, bool dateChanged)
	{
		List<(string, string)> list = new List<(string, string)>();
		if (!Same(before.Title, after.Title))
		{
			// 題名は ImageDescription にも書くので、XMP の説明も消す
			list.Add((NsDc, "title"));
			list.Add((NsDc, "description"));
		}
		if (!Same(before.Author, after.Author))
		{
			list.Add((NsDc, "creator"));
			list.Add((NsTiff, "Artist"));
		}
		if (!Same(before.Keywords, after.Keywords))
		{
			list.Add((NsDc, "subject"));
		}
		if (!Same(before.Comment, after.Comment))
		{
			list.Add((NsExif, "UserComment"));
		}
		if (!Same(before.Copyright, after.Copyright))
		{
			list.Add((NsDc, "rights"));
		}
		if (dateChanged && !Same(before.DateTaken, after.DateTaken))
		{
			list.Add((NsXmp, "CreateDate"));
			list.Add((NsExif, "DateTimeOriginal"));
			list.Add((NsPhotoshop, "DateCreated"));
		}
		return list;
	}

	private static bool Same(string a, string b)
	{
		return string.Equals(a.Trim(), b.Trim(), StringComparison.Ordinal);
	}

	/// <summary>
	/// XMP（UTF-8 の XML）から指定の項目を消す。要素で書かれていても属性で書かれていても消す。
	/// 読めないときは null（呼び出し側で XMP を捨てる。修正前と同じ扱い）
	/// </summary>
	private static byte[]? CleanXmp(byte[] xmp, List<(string Ns, string Name)> remove)
	{
		try
		{
			string text = Encoding.UTF8.GetString(xmp).TrimEnd('\0');
			XmlDocument xmlDocument = new XmlDocument
			{
				PreserveWhitespace = true,
				XmlResolver = null
			};
			using (XmlReader reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
			{
				DtdProcessing = DtdProcessing.Prohibit,
				XmlResolver = null
			}))
			{
				xmlDocument.Load(reader);
			}
			bool changed = false;
			foreach (XmlElement item in xmlDocument.GetElementsByTagName("*").OfType<XmlElement>().ToList())
			{
				if (remove.Contains((item.NamespaceURI, item.LocalName)))
				{
					item.ParentNode?.RemoveChild(item);
					changed = true;
					continue;
				}
				foreach (XmlAttribute item2 in item.Attributes.OfType<XmlAttribute>().ToList())
				{
					if (remove.Contains((item2.NamespaceURI, item2.LocalName)))
					{
						item.Attributes.Remove(item2);
						changed = true;
					}
				}
			}
			if (!changed)
			{
				return xmp;
			}
			return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(xmlDocument.OuterXml);
		}
		catch
		{
			return null;
		}
	}

	/// <summary>TIFF のメタデータを向きだけ残して消す。画素と色の形式はそのまま（色プロファイルは元にあれば残す）</summary>
	// ---- TIFF の項目だけを書き換える ----
	// 元のファイルの後ろに、作り直した項目の一覧（IFD）と新しい値を足し、先頭の「最初の一覧の位置」だけを向け直す。
	// 元のバイトは 1 バイトも動かさないので、画素・GPS・メーカーノートなど位置を記録している情報もずれない。
	// 使われなくなった古い一覧は、そのままファイル内に残る（数百バイト）

	private const int TagExifIfd = 34665;

	private sealed class TiffEntry
	{
		public int Tag;

		public ushort Type;

		public uint Count;

		// 値が 4 バイト以内なら値そのもの、それより長ければ値の位置（元のファイルのバイト順のまま）
		public byte[] Raw4 = new byte[4];

		// 新しく書く値（4 バイトを超えるものは末尾に足す）
		public byte[]? NewValue;
	}

	private static byte[] RewriteTiffFields(byte[] src, ExifEditFields before, ExifEditFields f, DateTime? dateTime, List<(string Ns, string Name)> xmpRemove)
	{
		Dictionary<int, (ushort Type, byte[]? Value)> ifd0 = new Dictionary<int, (ushort, byte[])>();
		Dictionary<int, (ushort Type, byte[]? Value)> exif = new Dictionary<int, (ushort, byte[])>();
		if (!Same(before.Title, f.Title))
		{
			ifd0[TagXPTitle] = (1, Utf16(f.Title));
			ifd0[TagImageDescription] = (2, Utf8(f.Title));
		}
		if (!Same(before.Author, f.Author))
		{
			ifd0[TagXPAuthor] = (1, Utf16(f.Author));
			ifd0[TagArtist] = (2, Utf8(f.Author));
		}
		if (!Same(before.Keywords, f.Keywords))
		{
			ifd0[TagXPKeywords] = (1, Utf16(f.Keywords));
		}
		if (!Same(before.Comment, f.Comment))
		{
			ifd0[TagXPComment] = (1, Utf16(f.Comment));
		}
		if (!Same(before.Copyright, f.Copyright))
		{
			ifd0[TagCopyright] = (2, Utf8(f.Copyright));
		}
		if (dateTime.HasValue && !Same(before.DateTaken, f.DateTaken))
		{
			byte[] value = Utf8(dateTime.Value.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture));
			ifd0[TagDateTime] = (2, value);
			exif[TagDateTimeOriginal] = (2, value);
		}
		if (src.Length < 8)
		{
			throw new InvalidDataException("TIFF の構造を読めません。");
		}
		bool le;
		if (src[0] == 73 && src[1] == 73)
		{
			le = true;
		}
		else
		{
			if (src[0] != 77 || src[1] != 77)
			{
				throw new InvalidDataException("TIFF の構造を読めません。");
			}
			le = false;
		}
		ushort magic = U16(src, 2, le);
		if (magic == 43)
		{
			throw new InvalidDataException("BigTIFF 形式のファイルは EXIF を編集できません。");
		}
		if (magic != 42)
		{
			throw new InvalidDataException("TIFF の構造を読めません。");
		}
		uint ifd0Offset = U32(src, 4, le);
		List<TiffEntry> entries0 = ReadTiffIfd(src, ifd0Offset, le, out uint next0);
		if (next0 != 0)
		{
			throw new InvalidDataException("複数ページのTIFFは編集できません（2ページ目以降が失われるため）。");
		}
		// XMP（タグ 700）は、書き換えた項目のぶんだけ消す
		TiffEntry? xmp = entries0.FirstOrDefault((TiffEntry e) => e.Tag == TagXmp);
		if (xmp != null && xmpRemove.Count > 0)
		{
			byte[]? cleaned = CleanXmp(ReadTiffValue(src, xmp, le), xmpRemove);
			ifd0[TagXmp] = (xmp.Type, cleaned);
		}
		if (ifd0.Count == 0 && exif.Count == 0)
		{
			// 何も変わっていなければ元のまま
			return src;
		}
		MemoryStream output = new MemoryStream(src.Length + 4096);
		output.Write(src, 0, src.Length);
		if (exif.Count > 0)
		{
			TiffEntry? pointer = entries0.FirstOrDefault((TiffEntry e) => e.Tag == TagExifIfd);
			List<TiffEntry> entriesExif;
			uint nextExif = 0u;
			if (pointer != null)
			{
				entriesExif = ReadTiffIfd(src, U32(pointer.Raw4, 0, le), le, out nextExif);
			}
			else
			{
				// EXIF の一覧が無いファイルには、最小限の一覧（版番号 0230）を作る
				entriesExif = new List<TiffEntry>
				{
					new TiffEntry
					{
						Tag = 36864,
						Type = 7,
						Count = 4u,
						NewValue = Encoding.ASCII.GetBytes("0230")
					}
				};
				pointer = new TiffEntry
				{
					Tag = TagExifIfd,
					Type = 4,
					Count = 1u
				};
				entries0.Add(pointer);
			}
			ApplyTiffChanges(entriesExif, exif);
			uint exifOffset = WriteTiffIfd(output, entriesExif, nextExif, le);
			pointer.NewValue = null;
			pointer.Raw4 = Bytes32(exifOffset, le);
		}
		ApplyTiffChanges(entries0, ifd0);
		uint newIfd0 = WriteTiffIfd(output, entries0, next0, le);
		if (output.Length > uint.MaxValue)
		{
			throw new InvalidDataException("ファイルが大きすぎるため EXIF を編集できません。");
		}
		byte[] result = output.ToArray();
		Array.Copy(Bytes32(newIfd0, le), 0, result, 4, 4);
		return result;
		static byte[] Utf16(string s)
		{
			if (s.Length != 0)
			{
				return Encoding.Unicode.GetBytes(s + "\0");
			}
			return Array.Empty<byte>();
		}
		static byte[] Utf8(string s)
		{
			if (s.Length != 0)
			{
				return Encoding.UTF8.GetBytes(s + "\0");
			}
			return Array.Empty<byte>();
		}
	}

	private static List<TiffEntry> ReadTiffIfd(byte[] src, uint offset, bool le, out uint next)
	{
		if (offset < 8 || (long)offset + 2 > src.Length)
		{
			throw new InvalidDataException("TIFF の構造を読めません。");
		}
		int count = U16(src, (int)offset, le);
		long end = (long)offset + 2 + 12L * count;
		if (end + 4 > src.Length)
		{
			throw new InvalidDataException("TIFF の構造を読めません。");
		}
		List<TiffEntry> list = new List<TiffEntry>(count);
		for (int i = 0; i < count; i++)
		{
			int p = (int)offset + 2 + 12 * i;
			TiffEntry entry = new TiffEntry
			{
				Tag = U16(src, p, le),
				Type = U16(src, p + 2, le),
				Count = U32(src, p + 4, le)
			};
			Array.Copy(src, p + 8, entry.Raw4, 0, 4);
			list.Add(entry);
		}
		next = U32(src, (int)end, le);
		return list;
	}

	private static int TiffTypeSize(ushort type)
	{
		switch (type)
		{
		case 3:
		case 8:
			return 2;
		case 4:
		case 9:
		case 11:
		case 13:
			return 4;
		case 5:
		case 10:
		case 12:
		case 16:
		case 17:
		case 18:
			return 8;
		default:
			return 1;
		}
	}

	private static byte[] ReadTiffValue(byte[] src, TiffEntry entry, bool le)
	{
		long length = (long)entry.Count * TiffTypeSize(entry.Type);
		if (length <= 4)
		{
			return entry.Raw4.Take((int)length).ToArray();
		}
		uint offset = U32(entry.Raw4, 0, le);
		if ((long)offset + length > src.Length)
		{
			throw new InvalidDataException("TIFF の構造を読めません。");
		}
		byte[] array = new byte[length];
		Array.Copy(src, offset, array, 0, length);
		return array;
	}

	private static void ApplyTiffChanges(List<TiffEntry> entries, Dictionary<int, (ushort Type, byte[]? Value)> changes)
	{
		foreach (KeyValuePair<int, (ushort Type, byte[]? Value)> change in changes)
		{
			entries.RemoveAll((TiffEntry e) => e.Tag == change.Key);
			byte[]? value = change.Value.Value;
			if (value != null && value.Length != 0)
			{
				entries.Add(new TiffEntry
				{
					Tag = change.Key,
					Type = change.Value.Type,
					Count = (uint)(value.Length / TiffTypeSize(change.Value.Type)),
					NewValue = value
				});
			}
		}
		// TIFF の決まりで、一覧はタグ番号の小さい順に並べる（同じ番号どうしは元の順を保つ）
		List<TiffEntry> sorted = entries.OrderBy((TiffEntry e) => e.Tag).ToList();
		entries.Clear();
		entries.AddRange(sorted);
	}

	private static uint WriteTiffIfd(MemoryStream output, List<TiffEntry> entries, uint next, bool le)
	{
		foreach (TiffEntry entry in entries)
		{
			if (entry.NewValue == null)
			{
				continue;
			}
			if (entry.NewValue.Length <= 4)
			{
				entry.Raw4 = new byte[4];
				Array.Copy(entry.NewValue, entry.Raw4, entry.NewValue.Length);
			}
			else
			{
				AlignTiff(output);
				entry.Raw4 = Bytes32((uint)output.Length, le);
				output.Write(entry.NewValue, 0, entry.NewValue.Length);
			}
		}
		AlignTiff(output);
		uint position = (uint)output.Length;
		output.Write(Bytes16((ushort)entries.Count, le), 0, 2);
		foreach (TiffEntry entry in entries)
		{
			output.Write(Bytes16((ushort)entry.Tag, le), 0, 2);
			output.Write(Bytes16(entry.Type, le), 0, 2);
			output.Write(Bytes32(entry.Count, le), 0, 4);
			output.Write(entry.Raw4, 0, 4);
		}
		output.Write(Bytes32(next, le), 0, 4);
		return position;
	}

	// TIFF の値と一覧は偶数の位置から始める決まり
	private static void AlignTiff(MemoryStream output)
	{
		if (output.Length % 2 != 0)
		{
			output.WriteByte(0);
		}
	}

	private static ushort U16(byte[] b, int p, bool le)
	{
		return le ? ((ushort)(b[p] | (b[p + 1] << 8))) : ((ushort)((b[p] << 8) | b[p + 1]));
	}

	private static uint U32(byte[] b, int p, bool le)
	{
		return le ? ((uint)(b[p] | (b[p + 1] << 8) | (b[p + 2] << 16) | (b[p + 3] << 24))) : ((uint)((b[p] << 24) | (b[p + 1] << 16) | (b[p + 2] << 8) | b[p + 3]));
	}

	private static byte[] Bytes16(ushort v, bool le)
	{
		return le ? new byte[2]
		{
			(byte)v,
			(byte)(v >> 8)
		} : new byte[2]
		{
			(byte)(v >> 8),
			(byte)v
		};
	}

	private static byte[] Bytes32(uint v, bool le)
	{
		return le ? new byte[4]
		{
			(byte)v,
			(byte)(v >> 8),
			(byte)(v >> 16),
			(byte)(v >> 24)
		} : new byte[4]
		{
			(byte)(v >> 24),
			(byte)(v >> 16),
			(byte)(v >> 8),
			(byte)v
		};
	}

	private static void ClearTiffWithWic(byte[] original, string outPath, bool keepColorProfile)
	{
		using MemoryStream bitmapStream = new MemoryStream(original);
		System.Windows.Media.Imaging.BitmapDecoder bitmapDecoder = System.Windows.Media.Imaging.BitmapDecoder.Create(bitmapStream, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat | System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile, System.Windows.Media.Imaging.BitmapCacheOption.None);
		System.Windows.Media.Imaging.BitmapFrame bitmapFrame = bitmapDecoder.Frames[0];
		object? obj = null;
		try
		{
			obj = (bitmapFrame.Metadata as System.Windows.Media.Imaging.BitmapMetadata)?.GetQuery("/ifd/{ushort=274}");
		}
		catch
		{
		}
		// 中身が空のメタデータを渡すと保存に失敗するので、残すものが無いときは null にする
		System.Windows.Media.Imaging.BitmapMetadata? bitmapMetadata = null;
		if (obj != null)
		{
			bitmapMetadata = new System.Windows.Media.Imaging.BitmapMetadata("tiff");
			bitmapMetadata.SetQuery("/ifd/{ushort=274}", obj);
		}
		System.Windows.Media.Imaging.TiffBitmapEncoder tiffBitmapEncoder = new System.Windows.Media.Imaging.TiffBitmapEncoder();
		tiffBitmapEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmapFrame, null, bitmapMetadata, keepColorProfile ? bitmapFrame.ColorContexts : null));
		using FileStream stream = File.Create(outPath);
		tiffBitmapEncoder.Save(stream);
	}

	private static bool IsMultiPageTiff(Image image, string path)
	{
		string text = Path.GetExtension(path).ToLowerInvariant();
		if ((text == ".tif" || text == ".tiff") ? true : false)
		{
			return image.GetFrameCount(FrameDimension.Page) > 1;
		}
		return false;
	}

	private static bool TryParseExifDate(string text, out DateTime result)
	{
		text = text.Trim();
		if (DateTime.TryParseExact(text, "yyyy:MM:dd HH:mm:ss", null, DateTimeStyles.None, out result))
		{
			return true;
		}
		return DateTime.TryParse(text, out result);
	}

	public static string GetBackupPath(string filePath)
	{
		string? path = Path.GetDirectoryName(filePath) ?? "";
		string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(filePath);
		string extension = Path.GetExtension(filePath);
		return Path.Combine(path, fileNameWithoutExtension + "_backup" + extension);
	}
}
