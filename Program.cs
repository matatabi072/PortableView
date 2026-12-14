using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace PortableView;

public static class Program
{
	public static string[] StartupArgs { get; private set; } = Array.Empty<string>();

	[STAThread]
	public static void Main(string[] args)
	{
		StartupArgs = args;
		string baseDirectory = AppContext.BaseDirectory;
		string libDir = Path.Combine(baseDirectory, "lib");
		AssemblyLoadContext.Default.Resolving += delegate(AssemblyLoadContext ctx, AssemblyName name)
		{
			string text2 = Path.Combine(libDir, name.Name + ".dll");
			return (!File.Exists(text2)) ? null : ctx.LoadFromAssemblyPath(text2);
		};
		string[] array = new string[3]
		{
			Path.Combine(libDir, "pdfium.dll"),
			Path.Combine(baseDirectory, "pdfium.dll"),
			Path.Combine(baseDirectory, "runtimes", "win-x64", "native", "pdfium.dll")
		};
		foreach (string text in array)
		{
			if (File.Exists(text) && NativeLibrary.TryLoad(text, out var _))
			{
				break;
			}
		}
		RunApp();
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private static void RunApp()
	{
		PortableView.Services.Model3D.ModelRegistry.Initialize();
		App app = new App();
		app.InitializeComponent();
		app.Run();
	}
}
