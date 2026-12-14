using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;

namespace PortableView.Services;

public class PluginManager
{
	private readonly string _appDir;

	private static readonly Dictionary<string, PluginInfo> RequiredPlugins = new Dictionary<string, PluginInfo>();

	public string AppDirectory => _appDir;

	public PluginManager()
	{
		_appDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppDomain.CurrentDomain.BaseDirectory;
	}

	public bool IsDllPresent(string dllName)
	{
		if (!File.Exists(Path.Combine(_appDir, dllName)))
		{
			return File.Exists(Path.Combine(_appDir, "lib", dllName));
		}
		return true;
	}

	public PluginInfo? GetRequiredPlugin(string extension)
	{
		string key = extension.ToLowerInvariant();
		if (!RequiredPlugins.TryGetValue(key, out PluginInfo value))
		{
			return null;
		}
		return value;
	}

	public (bool needsPlugin, PluginInfo? plugin) CheckFile(string filePath)
	{
		string extension = Path.GetExtension(filePath).ToLowerInvariant();
		PluginInfo requiredPlugin = GetRequiredPlugin(extension);
		if (requiredPlugin == null)
		{
			return (needsPlugin: false, plugin: null);
		}
		return (needsPlugin: !requiredPlugin.DllNames.Any(IsDllPresent), plugin: requiredPlugin);
	}

	public void OpenDownloadPage(string url)
	{
		Process.Start(new ProcessStartInfo(url)
		{
			UseShellExecute = true
		});
	}

	public bool IsBundledDllPresent(string dllName)
	{
		return IsDllPresent(dllName);
	}
}
