using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using PortableView.Plugins;

namespace SampleOffReader;

/// <summary>プラグインの入口。引数なしの public コンストラクターで作られる。</summary>
public sealed class Plugin : IPortableViewPlugin
{
	public string Name => "OFF 読み込み（見本）";

	public string Version => "1.0";

	public int ApiVersion => PluginApi.Version;

	public void Register(IPluginRegistry registry)
	{
		registry.AddModelReader(new OffReader());
	}
}

/// <summary>Object File Format (.off)。"OFF" の次の行に頂点数・面数、続いて頂点、面（頂点数 番号...）。</summary>
public sealed class OffReader : IModelReader
{
	public string Name => "OFF（見本）";

	public int Priority => 0;

	public IReadOnlyCollection<string> Extensions { get; } = new[] { ".off" };

	public ModelData Read(ModelSource source)
	{
		using Stream stream = source.Open();
		using StreamReader reader = new StreamReader(stream);
		Queue<string> tokens = new Queue<string>();
		string Next()
		{
			while (tokens.Count == 0)
			{
				string line = reader.ReadLine() ?? throw new InvalidDataException("ファイルが途中で終わっています");
				int hash = line.IndexOf('#');
				if (hash >= 0)
				{
					line = line.Substring(0, hash);
				}
				foreach (string t in line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
				{
					tokens.Enqueue(t);
				}
			}
			return tokens.Dequeue();
		}
		if (Next() != "OFF")
		{
			throw new InvalidDataException("OFF ファイルではありません");
		}
		int nv = int.Parse(Next(), CultureInfo.InvariantCulture);
		int nf = int.Parse(Next(), CultureInfo.InvariantCulture);
		Next();
		float[] positions = new float[nv * 3];
		for (int i = 0; i < positions.Length; i++)
		{
			positions[i] = float.Parse(Next(), CultureInfo.InvariantCulture);
		}
		List<int> indices = new List<int>();
		for (int f = 0; f < nf; f++)
		{
			source.Cancellation.ThrowIfCancellationRequested();
			int n = int.Parse(Next(), CultureInfo.InvariantCulture);
			int[] face = new int[n];
			for (int k = 0; k < n; k++)
			{
				face[k] = int.Parse(Next(), CultureInfo.InvariantCulture);
			}
			for (int k = 2; k < n; k++)
			{
				indices.Add(face[0]);
				indices.Add(face[k - 1]);
				indices.Add(face[k]);
			}
		}
		ModelData data = new ModelData
		{
			Format = "OFF",
			UpAxis = ModelUpAxis.Y
		};
		data.Parts.Add(new ModelPart
		{
			Name = Path.GetFileNameWithoutExtension(source.FileName),
			Positions = positions,
			Indices = indices.ToArray(),
			Color = 0xFFE0A050
		});
		return data;
	}
}
