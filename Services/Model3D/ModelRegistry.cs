using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using PortableView.Plugins;

namespace PortableView.Services.Model3D;

/// <summary>プラグインを含めた 3D の読み込み・表示・サムネイル描画の一覧。</summary>
public static class ModelRegistry
{
	public sealed class LoadedPlugin
	{
		public string Name { get; init; } = "";

		public string Version { get; init; } = "";

		public string Path { get; init; } = "";

		public List<string> Provides { get; } = new List<string>();
	}

	private sealed class Registry : IPluginRegistry
	{
		private readonly LoadedPlugin _info;

		public string AppDirectory { get; }

		public string PluginDirectory { get; }

		public Registry(LoadedPlugin info, string appDir, string pluginDir)
		{
			_info = info;
			AppDirectory = appDir;
			PluginDirectory = pluginDir;
		}

		public void AddModelReader(IModelReader reader)
		{
			Readers.Add(reader);
			_info.Provides.Add($"読み込み: {reader.Name} ({string.Join(" ", reader.Extensions)})");
		}

		public void AddModelViewer(IModelViewerFactory factory)
		{
			ViewerFactories.Add(factory);
			_info.Provides.Add("ビューアー: " + factory.Name);
		}

		public void AddThumbnailRenderer(IModelThumbnailRenderer renderer)
		{
			ThumbnailRenderers.Add(renderer);
			_info.Provides.Add("サムネイル: " + renderer.Name);
		}
	}

	private sealed class PluginLoadContext : AssemblyLoadContext
	{
		private readonly string _dir;

		private readonly AssemblyDependencyResolver? _resolver;

		public PluginLoadContext(string mainPath)
			: base("Plugin:" + System.IO.Path.GetFileNameWithoutExtension(mainPath))
		{
			_dir = System.IO.Path.GetDirectoryName(mainPath) ?? "";
			try
			{
				_resolver = new AssemblyDependencyResolver(mainPath);
			}
			catch
			{
				_resolver = null;
			}
		}

		protected override Assembly? Load(AssemblyName name)
		{
			// 契約 (PortableView.Plugins) は本体と同じ型でないと渡せないので、本体側を使わせる
			if (string.Equals(name.Name, "PortableView", StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}
			string? path = null;
			try
			{
				path = _resolver?.ResolveAssemblyToPath(name);
			}
			catch
			{
			}
			if (path == null)
			{
				string candidate = System.IO.Path.Combine(_dir, name.Name + ".dll");
				if (File.Exists(candidate))
				{
					path = candidate;
				}
			}
			return path != null ? LoadFromAssemblyPath(path) : null;
		}

		protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
		{
			string? path = null;
			try
			{
				path = _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName);
			}
			catch
			{
			}
			if (path == null)
			{
				string file = unmanagedDllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? unmanagedDllName : unmanagedDllName + ".dll";
				string candidate = System.IO.Path.Combine(_dir, file);
				if (File.Exists(candidate))
				{
					path = candidate;
				}
			}
			return path != null ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
		}
	}

	public const string PluginFolderName = "plugins";

	private static readonly List<IModelReader> Readers = new List<IModelReader>();

	private static readonly List<IModelViewerFactory> ViewerFactories = new List<IModelViewerFactory>();

	private static readonly List<IModelThumbnailRenderer> ThumbnailRenderers = new List<IModelThumbnailRenderer>();

	private static bool _initialized;

	public static List<LoadedPlugin> Plugins { get; } = new List<LoadedPlugin>();

	public static List<string> LoadErrors { get; } = new List<string>();

	/// <summary>起動時に 1 回だけ呼ぶ。内蔵の読み込みを登録し、plugins フォルダーの DLL を読む。</summary>
	public static void Initialize()
	{
		if (_initialized)
		{
			return;
		}
		_initialized = true;
		Readers.Add(new StlReader());
		Readers.Add(new ObjReader());
		Readers.Add(new ThreeMfReader());
		ViewerFactories.Add(new WpfModelViewerFactory());
		ThumbnailRenderers.Add(new SoftwareThumbnailRenderer());
		LoadPlugins(System.IO.Path.Combine(AppContext.BaseDirectory, PluginFolderName));
	}

	/// <summary>
	/// plugins\*.dll と plugins\&lt;名前&gt;\&lt;名前&gt;.dll を読む。
	/// サブフォルダーは依存 DLL を一緒に置くため。入口の DLL 名はフォルダー名と同じにする。
	/// </summary>
	private static void LoadPlugins(string root)
	{
		if (!Directory.Exists(root))
		{
			return;
		}
		List<string> candidates = new List<string>();
		try
		{
			candidates.AddRange(Directory.GetFiles(root, "*.dll"));
			foreach (string dir in Directory.GetDirectories(root))
			{
				string main = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(dir) + ".dll");
				if (File.Exists(main))
				{
					candidates.Add(main);
				}
			}
		}
		catch (Exception ex)
		{
			LoadErrors.Add(root + ": " + ex.Message);
			return;
		}
		foreach (string dll in candidates.OrderBy((string p) => p, StringComparer.OrdinalIgnoreCase))
		{
			LoadPlugin(dll);
		}
	}

	private static void LoadPlugin(string dll)
	{
		string shortName = System.IO.Path.GetRelativePath(AppContext.BaseDirectory, dll);
		try
		{
			Assembly asm = new PluginLoadContext(dll).LoadFromAssemblyPath(dll);
			Type[] types;
			try
			{
				types = asm.GetExportedTypes();
			}
			catch (ReflectionTypeLoadException ex)
			{
				types = ex.Types.Where((Type t) => t != null).ToArray()!;
			}
			int found = 0;
			foreach (Type t in types)
			{
				if (t.IsAbstract || !typeof(IPortableViewPlugin).IsAssignableFrom(t))
				{
					continue;
				}
				found++;
				IPortableViewPlugin plugin = (IPortableViewPlugin)Activator.CreateInstance(t)!;
				if (plugin.ApiVersion > PluginApi.Version)
				{
					LoadErrors.Add($"{shortName}: {plugin.Name} は新しい版の PortableView 用です（API {plugin.ApiVersion}、本体は {PluginApi.Version}）");
					continue;
				}
				LoadedPlugin info = new LoadedPlugin
				{
					Name = plugin.Name,
					Version = plugin.Version,
					Path = shortName
				};
				plugin.Register(new Registry(info, AppContext.BaseDirectory, System.IO.Path.GetDirectoryName(dll) ?? ""));
				Plugins.Add(info);
			}
			if (found == 0)
			{
				LoadErrors.Add(shortName + ": プラグインの入口 (IPortableViewPlugin) がありません");
			}
		}
		catch (Exception ex2)
		{
			Exception inner = (ex2 as TargetInvocationException)?.InnerException ?? ex2;
			LoadErrors.Add(shortName + ": " + inner.GetType().Name + " — " + inner.Message);
		}
	}

	public static bool IsModelExtension(string ext)
	{
		return FindReader(ext) != null;
	}

	public static IModelReader? FindReader(string ext)
	{
		string e = ext.ToLowerInvariant();
		IModelReader? best = null;
		foreach (IModelReader r in Readers)
		{
			if (r.Extensions.Any((string x) => string.Equals(x, e, StringComparison.OrdinalIgnoreCase)) && (best == null || r.Priority > best.Priority))
			{
				best = r;
			}
		}
		return best;
	}

	/// <summary>プラグインが足した拡張子（内蔵の .stl / .obj / .3mf 以外）。</summary>
	public static IEnumerable<string> ExtraExtensions => Readers.SelectMany((IModelReader r) => r.Extensions).Select((string x) => x.ToLowerInvariant()).Where((string x) => x != ".stl" && x != ".obj" && x != ".3mf").Distinct();

	public static IModelViewerFactory? BestViewerFactory => ViewerFactories.OrderByDescending((IModelViewerFactory f) => f.Priority).FirstOrDefault();

	public static IReadOnlyList<IModelThumbnailRenderer> ThumbnailRenderersByPriority => ThumbnailRenderers.OrderByDescending((IModelThumbnailRenderer r) => r.Priority).ToList();

	public static ModelData Read(ModelSource source)
	{
		IModelReader reader = FindReader(source.Extension) ?? throw new NotSupportedException(source.Extension + " を読み込める機能がありません");
		ModelData data = reader.Read(source);
		if (string.IsNullOrEmpty(data.Format))
		{
			data.Format = source.Extension.TrimStart('.').ToUpperInvariant();
		}
		return data;
	}
}
