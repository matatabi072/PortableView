using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace PortableView.Services;

/// <summary>3D PDF に埋め込まれた 3D データ（U3D / PRC のストリーム）1 つ分。</summary>
public sealed class Pdf3DStreamInfo
{
	/// <summary>"U3D" または "PRC"。</summary>
	public string Format { get; init; } = "";

	public int ObjectNumber { get; init; }

	/// <summary>ファイル内でのデータの先頭位置。</summary>
	public long DataOffset { get; init; }

	/// <summary>ファイル内でのデータの長さ（圧縮されたまま）。</summary>
	public long RawLength { get; init; }

	/// <summary>/Filter の一覧（"FlateDecode" など）。</summary>
	public IReadOnlyList<string> Filters { get; init; } = Array.Empty<string>();

	public string Extension => Format == "PRC" ? ".prc" : ".u3d";

	/// <summary>この PDF の 3D データを取り出せるか（暗号化や未対応の圧縮でないか）。</summary>
	public bool CanExtract { get; init; }
}

public sealed class Pdf3DScanResult
{
	public List<Pdf3DStreamInfo> Streams { get; } = new List<Pdf3DStreamInfo>();

	public bool Encrypted { get; set; }
}

/// <summary>
/// PDF のファイルを直接読んで 3D データを探す。pdfium は 3D を扱わないため。
/// ストリームは圧縮オブジェクト (ObjStm) に入らない規則なので、ストリームの辞書は必ず平文で見つかる。
/// </summary>
public static class Pdf3DService
{
	/// <summary>これより大きい PDF は調べない。</summary>
	private const long MaxScanBytes = 512L * 1024 * 1024;

	/// <summary>展開後の大きさの上限（小さな圧縮データが巨大に膨らむ壊れた PDF でメモリーを使い切らないように）。</summary>
	private const long MaxExtractBytes = 1024L * 1024 * 1024;

	public static Pdf3DScanResult Scan(string path)
	{
		Pdf3DScanResult result = new Pdf3DScanResult();
		FileInfo fi = new FileInfo(path);
		if (!fi.Exists || fi.Length > MaxScanBytes)
		{
			return result;
		}
		byte[] data = File.ReadAllBytes(path);
		result.Encrypted = IndexOf(data, "/Encrypt", 0) >= 0;
		Dictionary<int, Pdf3DStreamInfo> byObject = new Dictionary<int, Pdf3DStreamInfo>();
		foreach (string format in new[] { "U3D", "PRC" })
		{
			byte[] needle = Encoding.ASCII.GetBytes("/" + format);
			int pos = 0;
			while ((pos = IndexOf(data, needle, pos)) >= 0)
			{
				int at = pos;
				pos += needle.Length;
				// "/U3DPath" などの別の名前を除く
				if (pos < data.Length && !IsDelimiter(data[pos]))
				{
					continue;
				}
				// 直前のトークンが /Subtype であること
				if (!PrecededBy(data, at, "/Subtype"))
				{
					continue;
				}
				Pdf3DStreamInfo? info = ReadStreamAround(data, at, format, result.Encrypted);
				if (info != null)
				{
					// 追記保存で同じ番号のオブジェクトが複数あるときは後のものが有効
					byObject[info.ObjectNumber] = info;
				}
			}
		}
		foreach (Pdf3DStreamInfo s in byObject.Values)
		{
			result.Streams.Add(s);
		}
		result.Streams.Sort((Pdf3DStreamInfo a, Pdf3DStreamInfo b) => a.DataOffset.CompareTo(b.DataOffset));
		return result;
	}

	/// <summary>3D データを取り出して展開する。取り出せなければ null。</summary>
	public static byte[]? Extract(string path, Pdf3DStreamInfo info)
	{
		if (!info.CanExtract)
		{
			return null;
		}
		byte[] raw = new byte[info.RawLength];
		using (FileStream fs = File.OpenRead(path))
		{
			fs.Position = info.DataOffset;
			fs.ReadExactly(raw, 0, raw.Length);
		}
		byte[] current = raw;
		foreach (string filter in info.Filters)
		{
			if (filter is "FlateDecode" or "Fl")
			{
				using MemoryStream input = new MemoryStream(current);
				using ZLibStream z = new ZLibStream(input, CompressionMode.Decompress);
				using MemoryStream output = new MemoryStream();
				byte[] buf = new byte[81920];
				int n;
				while ((n = z.Read(buf, 0, buf.Length)) > 0)
				{
					if (output.Length + n > MaxExtractBytes)
					{
						throw new InvalidDataException("3D データが大きすぎます（展開後 1 GB 超）");
					}
					output.Write(buf, 0, n);
				}
				current = output.ToArray();
			}
			else
			{
				return null;
			}
		}
		return current;
	}

	private static Pdf3DStreamInfo? ReadStreamAround(byte[] data, int at, string format, bool encrypted)
	{
		// 後ろへ戻って "N G obj" を探す
		int searchFrom = Math.Max(0, at - 65536);
		int objKw = LastIndexOf(data, "obj", at, searchFrom);
		while (objKw >= 0 && !IsObjHeader(data, objKw, out _))
		{
			objKw = LastIndexOf(data, "obj", objKw - 1, searchFrom);
		}
		if (objKw < 0 || !IsObjHeader(data, objKw, out int objNum))
		{
			return null;
		}
		int dictStart = IndexOf(data, "<<", objKw);
		if (dictStart < 0 || dictStart > at)
		{
			return null;
		}
		int dictEnd = FindDictEnd(data, dictStart);
		if (dictEnd < 0 || dictEnd < at)
		{
			return null;
		}
		string dict = Encoding.Latin1.GetString(data, dictStart, dictEnd - dictStart);
		int p = SkipWhitespace(data, dictEnd);
		if (!Matches(data, p, "stream"))
		{
			return null;
		}
		p += 6;
		if (p < data.Length && data[p] == '\r')
		{
			p++;
		}
		if (p < data.Length && data[p] == '\n')
		{
			p++;
		}
		long length = ResolveLength(data, dict);
		if (length < 0 || p + length > data.Length || !LooksLikeEndStream(data, (int)(p + length)))
		{
			int end = IndexOf(data, "endstream", p);
			if (end < 0)
			{
				return null;
			}
			int e = end;
			if (e > p && data[e - 1] == '\n')
			{
				e--;
			}
			if (e > p && data[e - 1] == '\r')
			{
				e--;
			}
			length = e - p;
		}
		List<string> filters = ParseFilters(dict);
		bool supported = filters.TrueForAll((string f) => f is "FlateDecode" or "Fl");
		return new Pdf3DStreamInfo
		{
			Format = format,
			ObjectNumber = objNum,
			DataOffset = p,
			RawLength = length,
			Filters = filters,
			CanExtract = supported && !encrypted
		};
	}

	private static bool LooksLikeEndStream(byte[] data, int p)
	{
		p = SkipWhitespace(data, p);
		return Matches(data, p, "endstream");
	}

	private static long ResolveLength(byte[] data, string dict)
	{
		int i = dict.IndexOf("/Length", StringComparison.Ordinal);
		while (i >= 0)
		{
			int after = i + 7;
			// /Length1 などを除く
			if (after < dict.Length && !IsDelimiter((byte)dict[after]))
			{
				i = dict.IndexOf("/Length", after, StringComparison.Ordinal);
				continue;
			}
			string[] tokens = dict.Substring(after).TrimStart().Split(new[] { ' ', '\r', '\n', '\t', '/', '>' }, 4, StringSplitOptions.RemoveEmptyEntries);
			if (tokens.Length >= 3 && tokens[2].StartsWith("R", StringComparison.Ordinal) && int.TryParse(tokens[0], out int refNum))
			{
				return ReadIndirectInt(data, refNum);
			}
			if (tokens.Length >= 1 && long.TryParse(tokens[0], out long direct))
			{
				return direct;
			}
			return -1;
		}
		return -1;
	}

	private static long ReadIndirectInt(byte[] data, int objNum)
	{
		byte[] needle = Encoding.ASCII.GetBytes(objNum + " 0 obj");
		long found = -1;
		int pos = 0;
		while ((pos = IndexOf(data, needle, pos)) >= 0)
		{
			if (pos == 0 || IsDelimiter(data[pos - 1]))
			{
				int p = SkipWhitespace(data, pos + needle.Length);
				int start = p;
				while (p < data.Length && data[p] >= '0' && data[p] <= '9')
				{
					p++;
				}
				if (p > start && long.TryParse(Encoding.ASCII.GetString(data, start, p - start), out long v))
				{
					found = v;
				}
			}
			pos += needle.Length;
		}
		return found;
	}

	private static List<string> ParseFilters(string dict)
	{
		List<string> list = new List<string>();
		int i = dict.IndexOf("/Filter", StringComparison.Ordinal);
		if (i < 0)
		{
			return list;
		}
		int p = i + 7;
		while (p < dict.Length && char.IsWhiteSpace(dict[p]))
		{
			p++;
		}
		bool array = p < dict.Length && dict[p] == '[';
		int end = array ? dict.IndexOf(']', p) : dict.Length;
		if (end < 0)
		{
			end = dict.Length;
		}
		int q = array ? p + 1 : p;
		while (q < end)
		{
			while (q < end && char.IsWhiteSpace(dict[q]))
			{
				q++;
			}
			if (q >= end || dict[q] != '/')
			{
				break;
			}
			int s = ++q;
			while (q < end && !IsDelimiter((byte)dict[q]))
			{
				q++;
			}
			list.Add(dict.Substring(s, q - s));
			if (!array)
			{
				break;
			}
		}
		return list;
	}

	private static bool IsObjHeader(byte[] data, int objKw, out int objNum)
	{
		objNum = 0;
		if (objKw + 3 < data.Length && !IsDelimiter(data[objKw + 3]))
		{
			return false;
		}
		// "N G obj"
		int p = objKw - 1;
		p = SkipWhitespaceBack(data, p);
		int genEnd = p;
		while (p >= 0 && data[p] >= '0' && data[p] <= '9')
		{
			p--;
		}
		if (p == genEnd)
		{
			return false;
		}
		p = SkipWhitespaceBack(data, p);
		int numEnd = p;
		while (p >= 0 && data[p] >= '0' && data[p] <= '9')
		{
			p--;
		}
		if (p == numEnd)
		{
			return false;
		}
		return int.TryParse(Encoding.ASCII.GetString(data, p + 1, numEnd - p), out objNum);
	}

	private static int FindDictEnd(byte[] data, int start)
	{
		int depth = 0;
		int i = start;
		while (i + 1 < data.Length)
		{
			byte c = data[i];
			if (c == '(')
			{
				i = SkipLiteralString(data, i);
				continue;
			}
			if (c == '<' && data[i + 1] == '<')
			{
				depth++;
				i += 2;
				continue;
			}
			if (c == '>' && data[i + 1] == '>')
			{
				depth--;
				i += 2;
				if (depth == 0)
				{
					return i;
				}
				continue;
			}
			i++;
		}
		return -1;
	}

	private static int SkipLiteralString(byte[] data, int i)
	{
		int depth = 0;
		for (; i < data.Length; i++)
		{
			byte c = data[i];
			if (c == '\\')
			{
				i++;
			}
			else if (c == '(')
			{
				depth++;
			}
			else if (c == ')' && --depth == 0)
			{
				return i + 1;
			}
		}
		return data.Length;
	}

	private static bool PrecededBy(byte[] data, int at, string token)
	{
		int p = SkipWhitespaceBack(data, at - 1);
		int start = p - token.Length + 1;
		return start >= 0 && Matches(data, start, token);
	}

	private static bool IsDelimiter(byte c)
	{
		return c is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t' or (byte)'\f' or 0 or (byte)'/' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'(' or (byte)')' or (byte)'{' or (byte)'}' or (byte)'%';
	}

	private static bool IsWhite(byte c) => c is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t' or (byte)'\f' or 0;

	private static int SkipWhitespace(byte[] data, int p)
	{
		while (p < data.Length && IsWhite(data[p]))
		{
			p++;
		}
		return p;
	}

	private static int SkipWhitespaceBack(byte[] data, int p)
	{
		while (p >= 0 && IsWhite(data[p]))
		{
			p--;
		}
		return p;
	}

	private static bool Matches(byte[] data, int p, string s)
	{
		if (p < 0 || p + s.Length > data.Length)
		{
			return false;
		}
		for (int i = 0; i < s.Length; i++)
		{
			if (data[p + i] != (byte)s[i])
			{
				return false;
			}
		}
		return true;
	}

	private static int IndexOf(byte[] data, string s, int from) => IndexOf(data, Encoding.ASCII.GetBytes(s), from);

	private static int IndexOf(byte[] data, byte[] needle, int from)
	{
		if (from < 0 || from >= data.Length)
		{
			return -1;
		}
		int i = data.AsSpan(from).IndexOf(needle);
		return i < 0 ? -1 : from + i;
	}

	private static int LastIndexOf(byte[] data, string s, int before, int limit)
	{
		if (before <= limit)
		{
			return -1;
		}
		int i = data.AsSpan(limit, before - limit).LastIndexOf(Encoding.ASCII.GetBytes(s));
		return i < 0 ? -1 : limit + i;
	}
}
