using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using PortableView.Models;

namespace PortableView.Services;

public class SettingsService
{
	private readonly string _settingsPath;

	private AppSettings _settings = new AppSettings();

	public string AppDirectory => Path.GetDirectoryName(_settingsPath);

	public string CacheDirectory
	{
		get
		{
			string text = Path.Combine(AppDirectory, "cache", "thumbnails");
			Directory.CreateDirectory(text);
			return text;
		}
	}

	public SettingsService()
	{
		string path = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppDomain.CurrentDomain.BaseDirectory;
		_settingsPath = Path.Combine(path, "PortableView.settings.json");
	}

	public AppSettings Load()
	{
		try
		{
			if (File.Exists(_settingsPath))
			{
				string json = File.ReadAllText(_settingsPath);
				_settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
			}
		}
		catch
		{
			_settings = new AppSettings();
		}
		return _settings;
	}

	public void Save(AppSettings settings)
	{
		try
		{
			string contents = JsonSerializer.Serialize(settings, new JsonSerializerOptions
			{
				WriteIndented = true
			});
			File.WriteAllText(_settingsPath, contents);
			_settings = settings;
		}
		catch
		{
		}
	}
}
