using System;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace PortableView.Services;

public class ThemeService
{
	public static bool CurrentIsDark { get; private set; }

	public bool IsDarkMode(string themeSetting)
	{
		if (themeSetting == "Dark")
		{
			return true;
		}
		if (themeSetting == "Light")
		{
			return false;
		}
		return DetectSystemDarkMode();
	}

	private static bool DetectSystemDarkMode()
	{
		try
		{
			using RegistryKey registryKey = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize");
			return registryKey?.GetValue("AppsUseLightTheme") is int num && num == 0;
		}
		catch
		{
			return false;
		}
	}

	public void Apply(bool isDark)
	{
		CurrentIsDark = isDark;
		Collection<ResourceDictionary> mergedDictionaries = Application.Current.Resources.MergedDictionaries;
		mergedDictionaries.Clear();
		string text = (isDark ? "Dark" : "Light");
		mergedDictionaries.Add(new ResourceDictionary
		{
			Source = new Uri("Themes/" + text + ".xaml", UriKind.Relative)
		});
		mergedDictionaries.Add(new ResourceDictionary
		{
			Source = new Uri("Themes/Controls.xaml", UriKind.Relative)
		});
	}

	[DllImport("dwmapi.dll")]
	private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

	public static void ApplyTitleBar(Window window)
	{
		if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
		{
			Set();
			return;
		}
		window.SourceInitialized += delegate
		{
			Set();
		};
		void Set()
		{
			try
			{
				nint handle = new WindowInteropHelper(window).Handle;
				if (handle != IntPtr.Zero)
				{
					int attrValue = (CurrentIsDark ? 1 : 0);
					if (DwmSetWindowAttribute(handle, 20, ref attrValue, 4) != 0)
					{
						DwmSetWindowAttribute(handle, 19, ref attrValue, 4);
					}
				}
			}
			catch
			{
			}
		}
	}
}
