using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using SharpCompress.Archives;
using SharpCompress.Readers;

namespace PortableView.Services;

/// <summary>
/// 圧縮ファイルを「フォルダーのように」開いたときの 1 件分。中身は一時フォルダー（TempRoot）に取り出してある。
/// </summary>
public sealed class ArchiveMount
{
	public ArchiveMount(string archivePath, string tempRoot)
	{
		ArchivePath = archivePath;
		TempRoot = tempRoot;
	}

	/// <summary>圧縮ファイルの場所。圧縮ファイルの中の圧縮ファイルなら、外側の一時フォルダーの中の場所。</summary>
	public string ArchivePath { get; }

	/// <summary>中身を取り出した一時フォルダー（圧縮ファイルの一番上の階層）。</summary>
	public string TempRoot { get; }
}

/// <summary>
/// 圧縮ファイルの中身を一時フォルダーに取り出す。表示のしかた・サムネイルを普通のフォルダーと同じにするため、
/// 表示側はファイルの場所を使う今の作りのまま、取り出したフォルダーを読む。
/// </summary>
public static class ArchiveFolderService
{
	/// <summary>1 ファイルの上限（画像の表示と同じ 512 MB）</summary>
	private const long MaxEntryBytes = 536870912L;

	/// <summary>取り出したあとも一時フォルダーのドライブに残しておく空き（1 GB）</summary>
	private const long FreeSpaceMargin = 1073741824L;

	/// <summary>表示の種類ではないが、表示に必要なもの（OBJ の色・材質の定義）</summary>
	private static readonly string[] CompanionExts = new string[1] { ".mtl" };

	public static string BaseDir => Path.Combine(Path.GetTempPath(), "PortableView");

	public sealed class Result
	{
		public ArchiveMount? Mount;

		public string? Error;

		/// <summary>取り出したファイルの数（表示に必要な付属ファイルを含む）</summary>
		public int Extracted;

		/// <summary>大きすぎる・名前が使えないなどで取り出さなかったファイルの数</summary>
		public int Skipped;

		public bool Canceled;
	}

	private static bool ShouldExtract(string key)
	{
		string ext = Path.GetExtension(key).ToLowerInvariant();
		return ImageLoaderService.IsSupported(ext) || CompanionExts.Contains(ext);
	}

	/// <summary>
	/// 中身を取り出す。progress には (済んだ数, 全体の数) を渡す。
	/// </summary>
	public static Result Extract(string archivePath, IProgress<(int done, int total)>? progress, CancellationToken ct)
	{
		Result result = new Result();
		string root = Path.Combine(BaseDir, $"{Environment.ProcessId}_{Guid.NewGuid():N}");
		try
		{
			using IArchive archive = ArchiveFactory.Open(archivePath);
			List<IArchiveEntry> targets = archive.Entries.Where((IArchiveEntry e) => !e.IsDirectory && ShouldExtract(e.Key ?? "")).ToList();
			if (targets.Count == 0)
			{
				result.Error = "この圧縮ファイルには、表示できるファイルがありません";
				return result;
			}
			// パスワード付きのファイルは取り出せないので飛ばす（全部がそうなら開けない）
			int encrypted = targets.Count((IArchiveEntry e) => e.IsEncrypted);
			if (encrypted == targets.Count)
			{
				result.Error = "パスワード付きアーカイブです（未対応）";
				return result;
			}
			long known = targets.Where((IArchiveEntry e) => !e.IsEncrypted && e.Size > 0 && e.Size <= MaxEntryBytes).Sum((IArchiveEntry e) => e.Size);
			try
			{
				Directory.CreateDirectory(BaseDir);
				string? drive = Path.GetPathRoot(Path.GetFullPath(BaseDir));
				if (!string.IsNullOrEmpty(drive))
				{
					long free = new DriveInfo(drive).AvailableFreeSpace;
					if (known + FreeSpaceMargin > free)
					{
						result.Error = $"一時フォルダーのドライブの空きが足りません（必要 {known / 1048576:N0} MB、空き {free / 1048576:N0} MB）";
						return result;
					}
				}
			}
			catch
			{
			}
			Directory.CreateDirectory(root);
			Namer namer = new Namer(root);
			int total = targets.Count;
			// パスワード付きのものは、先に「取り出さなかった」に数える。
			// 7z では印が一覧（archive.Entries）にしか付かず、頭から順に読む側では分からないため、一覧で見分ける
			List<IArchiveEntry> plain = targets.Where((IArchiveEntry e) => !e.IsEncrypted).ToList();
			result.Skipped += encrypted;
			int done = encrypted;
			progress?.Report((done, total));
			if (archive.IsSolid)
			{
				// 続けて圧縮した形式（7z・RAR の solid）は、1 件ずつ開くと毎回先頭から展開し直して遅いので、頭から順に読む
				Dictionary<string, int> wanted = new Dictionary<string, int>(StringComparer.Ordinal);
				foreach (IArchiveEntry e in plain)
				{
					string k = e.Key ?? "";
					wanted[k] = wanted.TryGetValue(k, out int c) ? (c + 1) : 1;
				}
				int remaining = plain.Count;
				try
				{
					using IReader reader = archive.ExtractAllEntries();
					while (remaining > 0 && reader.MoveToNextEntry())
					{
						ct.ThrowIfCancellationRequested();
						string key = reader.Entry.Key ?? "";
						if (reader.Entry.IsDirectory || !wanted.TryGetValue(key, out int left) || left <= 0)
						{
							continue;
						}
						wanted[key] = left - 1;
						remaining--;
						if (reader.Entry.Size > MaxEntryBytes)
						{
							result.Skipped++;
						}
						else
						{
							using Stream s = reader.OpenEntryStream();
							WriteEntry(s, key, reader.Entry.LastModifiedTime, namer, result, ct);
						}
						progress?.Report((++done, total));
					}
				}
				catch (Exception) when (!ct.IsCancellationRequested && result.Extracted > 0)
				{
					// パスワード付きの部分を読み飛ばせない・途中が壊れているなどで止まったときは、それまでに取り出せた物で開く
					result.Skipped += remaining;
				}
			}
			else
			{
				foreach (IArchiveEntry entry in plain)
				{
					ct.ThrowIfCancellationRequested();
					if (entry.Size > MaxEntryBytes)
					{
						result.Skipped++;
					}
					else
					{
						using Stream s = entry.OpenEntryStream();
						WriteEntry(s, entry.Key ?? "", entry.LastModifiedTime, namer, result, ct);
					}
					progress?.Report((++done, total));
				}
			}
			if (result.Extracted == 0 || !Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any((string f) => ImageLoaderService.IsSupported(Path.GetExtension(f))))
			{
				result.Error = (result.Skipped > 0) ? "表示できるファイルを取り出せませんでした（パスワード付き・壊れている・大きすぎる など）" : "この圧縮ファイルには、表示できるファイルがありません";
				Delete(root);
				return result;
			}
			result.Mount = new ArchiveMount(Path.GetFullPath(archivePath), root);
			return result;
		}
		catch (OperationCanceledException)
		{
			result.Canceled = true;
			Delete(root);
			return result;
		}
		catch (CryptographicException)
		{
			result.Error = "パスワード付きアーカイブです（未対応）";
			Delete(root);
			return result;
		}
		catch (Exception ex)
		{
			result.Error = ErrorMessages.Describe(ex, "圧縮ファイルを展開");
			Delete(root);
			return result;
		}
	}

	private static void WriteEntry(Stream source, string key, DateTime? modified, Namer namer, Result result, CancellationToken ct)
	{
		string? path = namer.Allocate(key);
		if (path == null)
		{
			result.Skipped++;
			return;
		}
		bool ok = false;
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			using (FileStream fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
			{
				// 大きさが書かれていない（または偽りの）ものもあるので、書きながら上限を数える
				byte[] buffer = new byte[81920];
				long written = 0L;
				int n;
				while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
				{
					ct.ThrowIfCancellationRequested();
					written += n;
					if (written > MaxEntryBytes)
					{
						break;
					}
					fs.Write(buffer, 0, n);
				}
				ok = written <= MaxEntryBytes;
			}
			if (!ok)
			{
				File.Delete(path);
				result.Skipped++;
				return;
			}
			if (modified.HasValue)
			{
				try
				{
					File.SetLastWriteTime(path, modified.Value);
				}
				catch
				{
				}
			}
			result.Extracted++;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
		{
			try
			{
				if (File.Exists(path))
				{
					File.Delete(path);
				}
			}
			catch
			{
			}
			result.Skipped++;
		}
	}

	/// <summary>圧縮ファイルの中の名前を、一時フォルダーの中で安全に使える場所に直す。</summary>
	private sealed class Namer
	{
		private readonly string _root;

		private readonly HashSet<string> _used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		public Namer(string root)
		{
			_root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
		}

		public string? Allocate(string key)
		{
			// 「..」や絶対パスで一時フォルダーの外に書かせない
			List<string> parts = new List<string>();
			foreach (string raw in key.Split('/', '\\'))
			{
				string p = Clean(raw);
				if (p.Length > 0 && p != "." && p != "..")
				{
					parts.Add(p);
				}
			}
			if (parts.Count == 0)
			{
				return null;
			}
			string path;
			try
			{
				path = Path.GetFullPath(Path.Combine(_root, Path.Combine(parts.ToArray())));
			}
			catch
			{
				return null;
			}
			if (!path.StartsWith(_root, StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}
			// 大文字小文字だけ違う名前・重複した名前は、上書きせずに番号を付ける
			if (_used.Contains(path) || File.Exists(path) || Directory.Exists(path))
			{
				string dir = Path.GetDirectoryName(path)!;
				string name = Path.GetFileNameWithoutExtension(path);
				string ext = Path.GetExtension(path);
				string? alt = null;
				for (int i = 2; i < 10000; i++)
				{
					string c = Path.Combine(dir, $"{name} ({i}){ext}");
					if (!_used.Contains(c) && !File.Exists(c) && !Directory.Exists(c))
					{
						alt = c;
						break;
					}
				}
				if (alt == null)
				{
					return null;
				}
				path = alt;
			}
			_used.Add(path);
			return path;
		}

		private static string Clean(string part)
		{
			char[] invalid = Path.GetInvalidFileNameChars();
			char[] chars = part.Select((char c) => (Array.IndexOf(invalid, c) >= 0) ? '_' : c).ToArray();
			// Windows は末尾の点・空白を使えない
			return new string(chars).Trim().TrimEnd('.');
		}
	}

	/// <summary>一時フォルダーを消す。開いたままのファイル（再生中の動画など）があれば、少し待って何度か試す。</summary>
	public static void DeleteLater(string root)
	{
		ThreadPool.QueueUserWorkItem(delegate
		{
			for (int i = 0; i < 10; i++)
			{
				if (Delete(root))
				{
					return;
				}
				Thread.Sleep(1000);
			}
		});
	}

	public static bool Delete(string root)
	{
		try
		{
			// 一時フォルダーの置き場所の外は、絶対に消さない
			string full = Path.GetFullPath(root);
			string baseDir = Path.GetFullPath(BaseDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
			if (!full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase) || full.Length <= baseDir.Length)
			{
				return true;
			}
			if (Directory.Exists(full))
			{
				Directory.Delete(full, recursive: true);
			}
			return true;
		}
		catch
		{
			return false;
		}
	}

	/// <summary>
	/// 前回の異常終了などで残った一時フォルダーを消す。動いている PortableView が使っているものは残す
	/// （フォルダー名の先頭がそのプロセスの番号）。
	/// </summary>
	public static void CleanupStale()
	{
		ThreadPool.QueueUserWorkItem(delegate
		{
			try
			{
				if (!Directory.Exists(BaseDir))
				{
					return;
				}
				foreach (string dir in Directory.EnumerateDirectories(BaseDir))
				{
					// PortableView が作った形（プロセス番号_英数字 32 文字）のものだけを扱う。ほかの物は触らない
					Match m = OwnDirName.Match(Path.GetFileName(dir));
					if (!m.Success || !int.TryParse(m.Groups[1].Value, out int pid) || IsPortableViewRunning(pid))
					{
						continue;
					}
					Delete(dir);
				}
			}
			catch
			{
			}
		});
	}

	private static readonly Regex OwnDirName = new Regex("^([0-9]{1,10})_[0-9a-f]{32}$", RegexOptions.CultureInvariant);

	private static bool IsPortableViewRunning(int pid)
	{
		if (pid == Environment.ProcessId)
		{
			return true;
		}
		try
		{
			using Process p = Process.GetProcessById(pid);
			return string.Equals(p.ProcessName, Process.GetCurrentProcess().ProcessName, StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}
}
