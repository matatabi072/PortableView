using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace PortableView.Services;

public static class ArchiveService
{
	private sealed class NaturalComparer : IComparer<string>
	{
		[DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
		private static extern int StrCmpLogicalW(string a, string b);

		public int Compare(string? a, string? b)
		{
			try
			{
				return StrCmpLogicalW(a ?? "", b ?? "");
			}
			catch
			{
				return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
			}
		}
	}

	public static readonly IComparer<string> Natural = new NaturalComparer();

	/// <summary>アーカイブ内の 1 ファイルを読み込む上限（512 MB）</summary>
	private const long MaxEntryBytes = 536870912L;

	private static readonly string[] ImageExts = new string[8] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff" };

	public static List<string>? GetEntries(string path, out string? error)
	{
		error = null;
		try
		{
			List<string> list = new List<string>();
			using IArchive archive = ArchiveFactory.Open(path);
			foreach (IArchiveEntry entry in archive.Entries)
			{
				string text = entry.Key ?? "";
				list.Add(entry.IsDirectory ? (text.TrimEnd('/', '\\') + "\\") : text);
			}
			list.Sort(Natural);
			return list;
		}
		catch (CryptographicException)
		{
			error = "パスワード付きアーカイブです（未対応）";
			return null;
		}
		catch (InvalidOperationException ex2)
		{
			error = "アーカイブを開けません: " + ex2.Message;
			return null;
		}
		catch (Exception ex3)
		{
			error = "読み込みエラー: " + ex3.Message;
			return null;
		}
	}

	public static byte[]? ReadEntry(string path, string entryKey, out string? error)
	{
		error = null;
		try
		{
			using IArchive archive = ArchiveFactory.Open(path);
			IArchiveEntry archiveEntry = archive.Entries.FirstOrDefault((IArchiveEntry e) => !e.IsDirectory && (e.Key ?? "") == entryKey);
			if (archiveEntry == null)
			{
				error = "エントリが見つかりません: " + entryKey;
				return null;
			}
			// 異常に大きいもの（壊れた・悪意のあるアーカイブなど）でメモリーを使い果たさないよう、上限を設ける
			if (archiveEntry.Size > MaxEntryBytes)
			{
				error = $"大きすぎるため表示できません（{archiveEntry.Size / 1048576} MB）: {entryKey}";
				return null;
			}
			using Stream stream = archiveEntry.OpenEntryStream();
			using MemoryStream memoryStream = new MemoryStream();
			stream.CopyTo(memoryStream);
			return memoryStream.ToArray();
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return null;
		}
	}

	public static List<string> FilterImageEntries(IEnumerable<string> entries)
	{
		return entries.Where((string e) => !e.EndsWith("\\") && ImageExts.Contains(Path.GetExtension(e).ToLowerInvariant())).ToList();
	}

	public static byte[]? ReadFirstImageEntry(string path)
	{
		try
		{
			using IArchive archive = ArchiveFactory.Open(path);
			List<string> list = (from e in archive.Entries
				where !e.IsDirectory && ImageExts.Contains(Path.GetExtension(e.Key ?? "").ToLowerInvariant())
				select e.Key ?? "").ToList();
			if (list.Count == 0)
			{
				return null;
			}
			list.Sort(Natural);
			string first = list[0];
			IArchiveEntry archiveEntry = archive.Entries.First((IArchiveEntry e) => (e.Key ?? "") == first);
			if (archiveEntry.Size > 80000000)
			{
				return null;
			}
			using Stream stream = archiveEntry.OpenEntryStream();
			using MemoryStream memoryStream = new MemoryStream();
			stream.CopyTo(memoryStream);
			return memoryStream.ToArray();
		}
		catch
		{
			return null;
		}
	}
}
