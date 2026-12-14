using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;

// 3D 表示まわりの拡張ポイント。プラグイン DLL は PortableView.dll を参照し、
// IPortableViewPlugin を実装した public クラスを 1 つ以上持つ。
// 詳しくは docs/plugins.md を参照。
namespace PortableView.Plugins;

public static class PluginApi
{
	/// <summary>この API の版。互換性のない変更をしたときだけ上げる。</summary>
	public const int Version = 1;
}

/// <summary>プラグインの入口。引数なしの public コンストラクターが必要。</summary>
public interface IPortableViewPlugin
{
	string Name { get; }

	string Version { get; }

	/// <summary>作ったときの <see cref="PluginApi.Version"/>。本体より新しいと読み込まない。</summary>
	int ApiVersion { get; }

	void Register(IPluginRegistry registry);
}

public interface IPluginRegistry
{
	/// <summary>PortableView.exe のあるフォルダー。</summary>
	string AppDirectory { get; }

	/// <summary>このプラグインの DLL があるフォルダー。</summary>
	string PluginDirectory { get; }

	/// <summary>3D ファイルの読み込みを追加する。同じ拡張子は Priority の大きい方を使う。</summary>
	void AddModelReader(IModelReader reader);

	/// <summary>3D ビューアーを追加する。Priority が最も大きいものを使う（内蔵は 0）。</summary>
	void AddModelViewer(IModelViewerFactory factory);

	/// <summary>3D サムネイルの描画を追加する。Priority が最も大きいものを使う（内蔵は 0）。</summary>
	void AddThumbnailRenderer(IModelThumbnailRenderer renderer);
}

/// <summary>
/// 3D データの読み込み。拡張子は ".stl" のように小文字・ドット付き。
/// 3D PDF に埋め込まれたデータは ".u3d" / ".prc" として渡す。
/// Read はワーカースレッドから呼ばれる。
/// </summary>
public interface IModelReader
{
	string Name { get; }

	int Priority { get; }

	IReadOnlyCollection<string> Extensions { get; }

	ModelData Read(ModelSource source);
}

/// <summary>読み込み対象。ファイルでも、PDF から取り出したバイト列でも同じ形で渡す。</summary>
public sealed class ModelSource
{
	private readonly Func<Stream> _open;

	private readonly Func<string, Stream?> _openRelated;

	/// <summary>表示用の名前（拡張子付き）。</summary>
	public string FileName { get; }

	/// <summary>".stl" など。</summary>
	public string Extension { get; }

	/// <summary>元ファイルのフルパス。PDF から取り出したデータでは PDF のパス。</summary>
	public string? FilePath { get; }

	public CancellationToken Cancellation { get; }

	public ModelSource(string fileName, string extension, string? filePath, Func<Stream> open, Func<string, Stream?>? openRelated = null, CancellationToken cancellation = default)
	{
		FileName = fileName;
		Extension = extension.ToLowerInvariant();
		FilePath = filePath;
		_open = open;
		_openRelated = openRelated ?? (_ => null);
		Cancellation = cancellation;
	}

	public Stream Open() => _open();

	/// <summary>同じ場所にある関連ファイル（OBJ の .mtl など）を開く。無ければ null。</summary>
	public Stream? OpenRelated(string relativePath) => _openRelated(relativePath);

	public static ModelSource FromFile(string path, CancellationToken cancellation = default)
	{
		string dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
		return new ModelSource(Path.GetFileName(path), Path.GetExtension(path), path, () => File.OpenRead(path), delegate(string rel)
		{
			try
			{
				string full = Path.GetFullPath(Path.Combine(dir, rel));
				return File.Exists(full) ? File.OpenRead(full) : null;
			}
			catch
			{
				return null;
			}
		}, cancellation);
	}

	public static ModelSource FromBytes(string fileName, string extension, string? filePath, byte[] data, CancellationToken cancellation = default)
	{
		return new ModelSource(fileName, extension, filePath, () => new MemoryStream(data, writable: false), null, cancellation);
	}
}

public enum ModelUpAxis
{
	Y,
	Z
}

/// <summary>
/// 表示ライブラリに依存しない 3D データ。座標は float の連続配列（x, y, z, x, y, z, ...）。
/// </summary>
public sealed class ModelData
{
	public List<ModelPart> Parts { get; } = new List<ModelPart>();

	public ModelUpAxis UpAxis { get; set; } = ModelUpAxis.Y;

	/// <summary>"STL" など、画面に出す形式名。</summary>
	public string Format { get; set; } = "";

	/// <summary>読み込み時の注意（一部を読み飛ばした等）。画面に出す。</summary>
	public List<string> Warnings { get; } = new List<string>();

	public long TriangleCount
	{
		get
		{
			long n = 0;
			foreach (ModelPart part in Parts)
			{
				n += part.Indices.Length / 3;
			}
			return n;
		}
	}

	public long VertexCount
	{
		get
		{
			long n = 0;
			foreach (ModelPart part in Parts)
			{
				n += part.Positions.Length / 3;
			}
			return n;
		}
	}

	/// <summary>全頂点の外接箱。頂点が無ければ null。</summary>
	public (double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ)? GetBounds()
	{
		double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
		double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
		bool any = false;
		foreach (ModelPart part in Parts)
		{
			float[] p = part.Positions;
			for (int i = 0; i + 2 < p.Length; i += 3)
			{
				float x = p[i], y = p[i + 1], z = p[i + 2];
				if (float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z))
				{
					any = true;
					if (x < minX) minX = x;
					if (x > maxX) maxX = x;
					if (y < minY) minY = y;
					if (y > maxY) maxY = y;
					if (z < minZ) minZ = z;
					if (z > maxZ) maxZ = z;
				}
			}
		}
		return any ? (minX, minY, minZ, maxX, maxY, maxZ) : null;
	}
}

public sealed class ModelPart
{
	public string Name { get; set; } = "";

	/// <summary>頂点座標 (x, y, z) の並び。</summary>
	public float[] Positions { get; set; } = Array.Empty<float>();

	/// <summary>頂点法線。null なら表示側で求める。</summary>
	public float[]? Normals { get; set; }

	/// <summary>三角形の頂点番号（3 つで 1 面）。</summary>
	public int[] Indices { get; set; } = Array.Empty<int>();

	/// <summary>色 (0xAARRGGBB)。null なら既定色。</summary>
	public uint? Color { get; set; }
}

/// <summary>3D ビューアーを作る。CreateViewer は UI スレッドで呼ばれる。</summary>
public interface IModelViewerFactory
{
	string Name { get; }

	int Priority { get; }

	IModelViewer CreateViewer();
}

/// <summary>
/// 画面に置く 3D ビューアー。メソッドはすべて UI スレッドから呼ばれる。
/// 背景は透明にしておくと、本体の背景色設定（黒/白/市松）がそのまま見える。
/// </summary>
public interface IModelViewer : IDisposable
{
	FrameworkElement View { get; }

	/// <summary>表示するデータを差し替える。null で消す。</summary>
	void SetModel(ModelData? model);

	/// <summary>全体が収まる向きと距離に戻す。</summary>
	void ResetView();

	/// <summary>拡大縮小（1 より大きいと拡大）。</summary>
	void Zoom(double factor);
}

/// <summary>3D サムネイルの描画。ワーカースレッドから呼ばれる。Freeze した画像を返す。失敗は null。</summary>
public interface IModelThumbnailRenderer
{
	string Name { get; }

	int Priority { get; }

	BitmapSource? RenderThumbnail(ModelData model, int size);
}
