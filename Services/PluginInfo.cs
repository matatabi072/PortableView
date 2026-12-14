using System;

namespace PortableView.Services;

public class PluginInfo
{
	public string DllName { get; init; } = "";

	public string[] DllNames { get; init; } = Array.Empty<string>();

	public string Description { get; init; } = "";

	public string DownloadUrl { get; init; } = "";

	public string[] Extensions { get; init; } = Array.Empty<string>();
}
