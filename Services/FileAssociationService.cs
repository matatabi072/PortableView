using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PortableView.Services;

public static class FileAssociationService
{
	private const string ProgId = "PortableView.AssocFile";

	public static readonly string[] AssociableExts = new string[21]
	{
		".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tiff", ".tif", ".svg", ".pdf",
		".nef", ".cr2", ".arw", ".dng", ".heic", ".zip", ".rar", ".7z", ".stl", ".obj", ".3mf"
	};

	private static string ExePath => Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule.FileName;

	private static string OpenCommand => "\"" + ExePath + "\" \"%1\"";

	private static void EnsureProgId()
	{
		using (RegistryKey registryKey = Registry.CurrentUser.CreateSubKey("Software\\Classes\\PortableView.AssocFile"))
		{
			registryKey.SetValue("", "PortableView 対応ファイル");
		}
		using (RegistryKey registryKey2 = Registry.CurrentUser.CreateSubKey("Software\\Classes\\PortableView.AssocFile\\DefaultIcon"))
		{
			registryKey2.SetValue("", "\"" + ExePath + "\",0");
		}
		using RegistryKey registryKey3 = Registry.CurrentUser.CreateSubKey("Software\\Classes\\PortableView.AssocFile\\shell\\open\\command");
		registryKey3.SetValue("", OpenCommand);
	}

	public static void RepairIfMoved()
	{
		try
		{
			string text;
			using (RegistryKey registryKey = Registry.CurrentUser.OpenSubKey("Software\\Classes\\PortableView.AssocFile\\shell\\open\\command"))
			{
				text = registryKey?.GetValue("") as string;
			}
			if (!string.IsNullOrEmpty(text) && !string.Equals(text, OpenCommand, StringComparison.OrdinalIgnoreCase))
			{
				EnsureProgId();
				NotifyShellChanged();
			}
		}
		catch
		{
		}
	}

	public static bool IsAssociated(string ext)
	{
		try
		{
			ext = Normalize(ext);
			using (RegistryKey registryKey = Registry.CurrentUser.OpenSubKey("Software\\Classes\\" + ext + "\\OpenWithProgids"))
			{
				if (registryKey != null)
				{
					string[] valueNames = registryKey.GetValueNames();
					for (int i = 0; i < valueNames.Length; i++)
					{
						if (ProgIdRunsThisExe(valueNames[i]))
						{
							return true;
						}
					}
				}
			}
			using (RegistryKey registryKey2 = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\FileExts\\" + ext + "\\UserChoice"))
			{
				if (registryKey2?.GetValue("ProgId") is string progId && ProgIdRunsThisExe(progId))
				{
					return true;
				}
			}
			using (RegistryKey registryKey3 = Registry.CurrentUser.OpenSubKey("Software\\Classes\\" + ext))
			{
				if (registryKey3?.GetValue("") is string progId2 && ProgIdRunsThisExe(progId2))
				{
					return true;
				}
			}
			return false;
		}
		catch
		{
			return false;
		}
	}

	private static bool ProgIdRunsThisExe(string progId)
	{
		if (string.IsNullOrEmpty(progId))
		{
			return false;
		}
		if (string.Equals(progId, "PortableView.AssocFile", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		string progIdOpenCommand = GetProgIdOpenCommand(progId);
		if (progIdOpenCommand != null)
		{
			return CommandPathEquals(progIdOpenCommand, ExePath);
		}
		return false;
	}

	private static string? GetProgIdOpenCommand(string progId)
	{
		(RegistryKey, string)[] array = new(RegistryKey, string)[2]
		{
			(Registry.CurrentUser, "Software\\Classes\\" + progId + "\\shell\\open\\command"),
			(Registry.ClassesRoot, progId + "\\shell\\open\\command")
		};
		for (int i = 0; i < array.Length; i++)
		{
			var (registryKey, name) = array[i];
			try
			{
				using RegistryKey registryKey2 = registryKey.OpenSubKey(name);
				if (registryKey2?.GetValue("") is string text && !string.IsNullOrWhiteSpace(text))
				{
					return text;
				}
			}
			catch
			{
			}
		}
		return null;
	}

	private static bool CommandPathEquals(string command, string exePath)
	{
		try
		{
			string text = ExtractExePath(command);
			if (string.IsNullOrEmpty(text))
			{
				return false;
			}
			return string.Equals(Path.GetFullPath(text), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	private static string? ExtractExePath(string command)
	{
		command = command.Trim();
		if (command.StartsWith('"'))
		{
			int num = command.IndexOf('"', 1);
			if (num <= 1)
			{
				return null;
			}
			return command.Substring(1, num - 1);
		}
		int num2 = command.IndexOf(' ');
		if (num2 <= 0)
		{
			return command;
		}
		return command.Substring(0, num2);
	}

	public static void Associate(string ext)
	{
		ext = Normalize(ext);
		EnsureProgId();
		using (RegistryKey registryKey = Registry.CurrentUser.CreateSubKey("Software\\Classes\\" + ext + "\\OpenWithProgids"))
		{
			registryKey.SetValue("PortableView.AssocFile", Array.Empty<byte>(), RegistryValueKind.None);
		}
		try
		{
			bool flag;
			using (RegistryKey registryKey2 = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\FileExts\\" + ext + "\\UserChoice"))
			{
				flag = registryKey2 != null;
			}
			if (flag)
			{
				return;
			}
			using RegistryKey registryKey3 = Registry.CurrentUser.OpenSubKey("Software\\Classes\\" + ext, writable: true) ?? Registry.CurrentUser.CreateSubKey("Software\\Classes\\" + ext);
			if (string.IsNullOrEmpty(registryKey3.GetValue("") as string))
			{
				registryKey3.SetValue("", "PortableView.AssocFile");
			}
		}
		catch
		{
		}
	}

	public static void Unassociate(string ext)
	{
		ext = Normalize(ext);
		try
		{
			using RegistryKey registryKey = Registry.CurrentUser.OpenSubKey("Software\\Classes\\" + ext + "\\OpenWithProgids", writable: true);
			registryKey?.DeleteValue("PortableView.AssocFile", throwOnMissingValue: false);
		}
		catch
		{
		}
		try
		{
			using RegistryKey registryKey2 = Registry.CurrentUser.OpenSubKey("Software\\Classes\\" + ext, writable: true);
			if (registryKey2?.GetValue("") as string == "PortableView.AssocFile")
			{
				registryKey2.SetValue("", "");
			}
		}
		catch
		{
		}
	}

	public static void NotifyShellChanged()
	{
		SHChangeNotify(134217728, 0u, IntPtr.Zero, IntPtr.Zero);
	}

	[DllImport("shell32.dll")]
	private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);

	public static void OpenDefaultAppsSettings()
	{
		try
		{
			Process.Start(new ProcessStartInfo("ms-settings:defaultapps")
			{
				UseShellExecute = true
			});
		}
		catch
		{
		}
	}

	private static string Normalize(string ext)
	{
		ext = ext.Trim().ToLowerInvariant();
		if (!ext.StartsWith('.'))
		{
			ext = "." + ext;
		}
		return ext;
	}
}
