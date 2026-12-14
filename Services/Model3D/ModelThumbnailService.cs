using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PortableView.Plugins;

namespace PortableView.Services.Model3D;

/// <summary>
/// 内蔵のサムネイル描画。三角形を CPU で塗る（Z バッファー、頂点ごとの陰影、2 倍の大きさで描いて縮小）。
/// RenderTargetBitmap で 3D を描くと内部で Direct3D 9 を使い、WPF の描画スレッドが窓用の装置を作るのと重なると
/// d3d9.dll 内のロックの取り合いで双方が止まる（起動時に窓が出ない）。そのため Direct3D を一切使わない。
/// カメラ・光・色・三角形の減らし方はビューアーと同じもの（OrbitCamera・WpfModelBuilder）を使う。
/// </summary>
public sealed class SoftwareThumbnailRenderer : IModelThumbnailRenderer
{
	private static readonly BlockingCollection<Action> Queue = new BlockingCollection<Action>();

	// WPF のオブジェクト（メッシュ・カメラ）を作るので、使い捨てのスレッドでなく専用スレッド 1 本で順に描く
	private static readonly Lazy<Thread> Worker = new Lazy<Thread>(delegate
	{
		Thread t = new Thread((ThreadStart)delegate
		{
			foreach (Action a in Queue.GetConsumingEnumerable())
			{
				a();
			}
		})
		{
			IsBackground = true,
			Name = "3D thumbnail"
		};
		t.Start();
		return t;
	});

	/// <summary>サムネイルでは三角形をここまで減らす。</summary>
	private const long MaxThumbnailTriangles = 150000;

	/// <summary>縁をなめらかにするため、縦横この倍率で描いてから縮める。</summary>
	private const int Supersample = 2;

	/// <summary>倍率をかけた描画の一辺の上限（大きなサムネイルでメモリーを使いすぎない）。</summary>
	private const int MaxRenderSize = 1024;

	/// <summary>光の色。ビューアーと同じ値。</summary>
	private const double AmbientLevel = 0x48 / 255.0;

	private const double DirectionalLevel = 0xC8 / 255.0;

	public string Name => "内蔵（ソフトウェア描画）";

	public int Priority => 0;

	public BitmapSource? RenderThumbnail(ModelData model, int size)
	{
		_ = Worker.Value;
		TaskCompletionSource<BitmapSource?> tcs = new TaskCompletionSource<BitmapSource?>();
		Queue.Add(delegate
		{
			try
			{
				tcs.SetResult(Render(model, size));
			}
			catch (Exception ex)
			{
				tcs.SetException(ex);
			}
		});
		return tcs.Task.GetAwaiter().GetResult();
	}

	private static BitmapSource? Render(ModelData model, int size)
	{
		if (size <= 0)
		{
			return null;
		}
		Model3DGroup group = WpfModelBuilder.Build(model, MaxThumbnailTriangles);
		var (center, radius) = WpfModelBuilder.GetSphere(model);
		OrbitCamera orbit = new OrbitCamera();
		orbit.Reset(center, radius, model.UpAxis);
		PerspectiveCamera cam = orbit.Camera;
		Vector3D look = cam.LookDirection;
		look.Normalize();
		Vector3D right = Vector3D.CrossProduct(look, cam.UpDirection);
		right.Normalize();
		Vector3D up = Vector3D.CrossProduct(right, look);
		// 光の向き（光が進む方向）はビューアーと同じ。陰影には「面から光源へ」の向きを使う
		Vector3D toLight = -(look + right * 0.35 - up * 0.45);
		toLight.Normalize();

		int ss = (size * Supersample <= MaxRenderSize) ? Supersample : 1;
		int w = size * ss;
		Raster raster = new Raster(w, cam.Position, look, right, up, Math.Tan(OrbitCamera.FieldOfView / 2.0 * Math.PI / 180.0), cam.NearPlaneDistance);
		foreach (System.Windows.Media.Media3D.Model3D child in group.Children)
		{
			if (child is GeometryModel3D gm && gm.Geometry is MeshGeometry3D mesh)
			{
				raster.DrawMesh(mesh, MaterialColor(gm.Material), MaterialColor(gm.BackMaterial), toLight);
			}
		}
		return raster.ToBitmap(size, ss);
	}

	private static Color MaterialColor(Material? material)
	{
		if (material is DiffuseMaterial { Brush: SolidColorBrush brush })
		{
			return brush.Color;
		}
		return WpfModelBuilder.DefaultColor;
	}

	/// <summary>Z バッファー付きの塗りつぶし。色は不透明の BGRA で持つ（背景は透明）。</summary>
	private sealed class Raster
	{
		private readonly int _w;

		private readonly uint[] _color;

		private readonly float[] _depth;

		private readonly Point3D _eye;

		private readonly Vector3D _forward;

		private readonly Vector3D _right;

		private readonly Vector3D _up;

		private readonly double _scale;

		private readonly double _near;

		public Raster(int w, Point3D eye, Vector3D forward, Vector3D right, Vector3D up, double tanHalfFov, double near)
		{
			_w = w;
			_color = new uint[w * w];
			_depth = new float[w * w];
			_eye = eye;
			_forward = forward;
			_right = right;
			_up = up;
			// 画角は横（正方形なので縦も同じ）
			_scale = w / 2.0 / tanHalfFov;
			_near = near;
		}

		public void DrawMesh(MeshGeometry3D mesh, Color front, Color back, Vector3D toLight)
		{
			Point3DCollection pos = mesh.Positions;
			Int32Collection idx = mesh.TriangleIndices;
			int n = pos.Count;
			if (n == 0 || idx.Count < 3)
			{
				return;
			}
			double[] sx = new double[n];
			double[] sy = new double[n];
			float[] iz = new float[n];
			bool[] ok = new bool[n];
			double half = _w / 2.0;
			for (int i = 0; i < n; i++)
			{
				Vector3D v = pos[i] - _eye;
				double z = Vector3D.DotProduct(v, _forward);
				if (z <= _near * 0.5 || double.IsNaN(z))
				{
					continue;
				}
				sx[i] = half + Vector3D.DotProduct(v, _right) / z * _scale;
				sy[i] = half - Vector3D.DotProduct(v, _up) / z * _scale;
				iz[i] = (float)(1.0 / z);
				ok[i] = true;
			}
			Vector3D[] normals = VertexNormals(mesh, pos, idx);
			// 頂点ごとの明るさ（表と裏）。WPF と同じく 材質の色 ×（環境光 + 平行光 × 光の当たり具合）
			float[] litFront = new float[n];
			float[] litBack = new float[n];
			for (int i = 0; i < n; i++)
			{
				double d = Vector3D.DotProduct(normals[i], toLight);
				// 長さ 0 などで向きが求まらない法線は、WPF と同じく平行光が当たらない（環境光だけ）扱いにする
				if (!double.IsFinite(d))
				{
					d = 0.0;
				}
				litFront[i] = (float)(AmbientLevel + DirectionalLevel * Math.Max(0.0, d));
				litBack[i] = (float)(AmbientLevel + DirectionalLevel * Math.Max(0.0, -d));
			}
			for (int t = 0; t + 2 < idx.Count; t += 3)
			{
				int a = idx[t], b = idx[t + 1], c = idx[t + 2];
				if ((uint)a >= (uint)n || (uint)b >= (uint)n || (uint)c >= (uint)n || !ok[a] || !ok[b] || !ok[c])
				{
					continue;
				}
				double area = (sx[b] - sx[a]) * (sy[c] - sy[a]) - (sx[c] - sx[a]) * (sy[b] - sy[a]);
				if (area == 0.0 || double.IsNaN(area))
				{
					continue;
				}
				// 画面は y が下向きなので、見る側から反時計回り（WPF の表）は面積が負になる
				bool isFront = area < 0.0;
				Color m = isFront ? front : back;
				float[] lit = isFront ? litFront : litBack;
				FillTriangle(sx[a], sy[a], iz[a], lit[a], sx[b], sy[b], iz[b], lit[b], sx[c], sy[c], iz[c], lit[c], area, m);
			}
		}

		/// <summary>メッシュの法線。無ければ共有頂点の面法線（面積の重み付き）を足して作る（WPF と同じ考え方）。</summary>
		private static Vector3D[] VertexNormals(MeshGeometry3D mesh, Point3DCollection pos, Int32Collection idx)
		{
			int n = pos.Count;
			Vector3D[] result = new Vector3D[n];
			Vector3DCollection? given = mesh.Normals;
			if (given != null && given.Count == n)
			{
				for (int i = 0; i < n; i++)
				{
					Vector3D v = given[i];
					v.Normalize();
					result[i] = v;
				}
				return result;
			}
			for (int t = 0; t + 2 < idx.Count; t += 3)
			{
				int a = idx[t], b = idx[t + 1], c = idx[t + 2];
				if ((uint)a >= (uint)n || (uint)b >= (uint)n || (uint)c >= (uint)n)
				{
					continue;
				}
				Vector3D f = Vector3D.CrossProduct(pos[b] - pos[a], pos[c] - pos[a]);
				result[a] += f;
				result[b] += f;
				result[c] += f;
			}
			for (int i = 0; i < n; i++)
			{
				if (result[i].LengthSquared > 0.0)
				{
					result[i].Normalize();
				}
			}
			return result;
		}

		private void FillTriangle(double x0, double y0, float z0, float l0, double x1, double y1, float z1, float l1, double x2, double y2, float z2, float l2, double area, Color m)
		{
			int minX = Math.Max(0, (int)Math.Floor(Math.Min(x0, Math.Min(x1, x2))));
			int maxX = Math.Min(_w - 1, (int)Math.Ceiling(Math.Max(x0, Math.Max(x1, x2))));
			int minY = Math.Max(0, (int)Math.Floor(Math.Min(y0, Math.Min(y1, y2))));
			int maxY = Math.Min(_w - 1, (int)Math.Ceiling(Math.Max(y0, Math.Max(y1, y2))));
			if (minX > maxX || minY > maxY)
			{
				return;
			}
			double inv = 1.0 / area;
			for (int py = minY; py <= maxY; py++)
			{
				double cy = py + 0.5;
				int row = py * _w;
				for (int px = minX; px <= maxX; px++)
				{
					double cx = px + 0.5;
					// 重心座標（各頂点の向かいの辺に対する面積の割合）。3 つとも 0 以上なら三角形の内側
					double b0 = ((x1 - cx) * (y2 - cy) - (x2 - cx) * (y1 - cy)) * inv;
					double b1 = ((x2 - cx) * (y0 - cy) - (x0 - cx) * (y2 - cy)) * inv;
					double b2 = 1.0 - b0 - b1;
					if (b0 < 0.0 || b1 < 0.0 || b2 < 0.0)
					{
						continue;
					}
					float z = (float)(b0 * z0 + b1 * z1 + b2 * z2);
					int i = row + px;
					// 奥行きは 1/距離 で持つ（大きいほど手前）。背景は 0
					if (z <= _depth[i])
					{
						continue;
					}
					_depth[i] = z;
					double l = b0 * l0 + b1 * l1 + b2 * l2;
					_color[i] = 0xFF000000u | ((uint)Channel(m.R, l) << 16) | ((uint)Channel(m.G, l) << 8) | Channel(m.B, l);
				}
			}
		}

		private static uint Channel(byte material, double light)
		{
			double v = material * light;
			return v >= 255.0 ? 255u : (uint)(v + 0.5);
		}

		/// <summary>ss × ss の画素を平均して縮める。背景は透明なので、色はアルファ乗算済みで平均する。</summary>
		public BitmapSource ToBitmap(int size, int ss)
		{
			byte[] pixels = new byte[size * size * 4];
			int count = ss * ss;
			for (int y = 0; y < size; y++)
			{
				for (int x = 0; x < size; x++)
				{
					int sb = 0, sg = 0, sr = 0, sa = 0;
					for (int dy = 0; dy < ss; dy++)
					{
						int row = (y * ss + dy) * _w + x * ss;
						for (int dx = 0; dx < ss; dx++)
						{
							uint c = _color[row + dx];
							if ((c >> 24) == 0)
							{
								continue;
							}
							sb += (int)(c & 0xFF);
							sg += (int)((c >> 8) & 0xFF);
							sr += (int)((c >> 16) & 0xFF);
							sa += 255;
						}
					}
					int o = (y * size + x) * 4;
					pixels[o] = (byte)((sb + count / 2) / count);
					pixels[o + 1] = (byte)((sg + count / 2) / count);
					pixels[o + 2] = (byte)((sr + count / 2) / count);
					pixels[o + 3] = (byte)((sa + count / 2) / count);
				}
			}
			BitmapSource bmp = BitmapSource.Create(size, size, 96.0, 96.0, PixelFormats.Pbgra32, null, pixels, size * 4);
			bmp.Freeze();
			return bmp;
		}
	}
}

/// <summary>3D ファイルのサムネイル。読み込み → 描画（プラグインがあればそちらを優先）。</summary>
public static class ModelThumbnailService
{
	/// <summary>これより大きいファイルはサムネイルを作らない（読み込みに時間がかかりすぎる）。</summary>
	private const long MaxFileBytes = 200L * 1024 * 1024;

	public static BitmapSource? Load(string path, int size)
	{
		bool is3mf = path.EndsWith(".3mf", StringComparison.OrdinalIgnoreCase);
		// 3MF は中のプレビュー画像を優先する（描くより速い）。プレートが複数あるときは開いたときの表示と
		// 合わせるため 3D で描き、描けなければ（スライス済みで形が無いなど）プレビュー画像に戻る
		if (is3mf)
		{
			BitmapSource? embedded = TryEmbedded(path, size, allowMultiPlate: false);
			if (embedded != null)
			{
				return embedded;
			}
		}
		BitmapSource? rendered = null;
		try
		{
			rendered = Render(path, size);
		}
		catch when (is3mf)
		{
		}
		return rendered ?? (is3mf ? TryEmbedded(path, size, allowMultiPlate: true) : null);
	}

	private static BitmapSource? TryEmbedded(string path, int size, bool allowMultiPlate)
	{
		try
		{
			return ThreeMfReader.LoadEmbeddedThumbnail(path, size, allowMultiPlate);
		}
		catch
		{
			return null;
		}
	}

	private static BitmapSource? Render(string path, int size)
	{
		if (new FileInfo(path).Length > MaxFileBytes)
		{
			return null;
		}
		ModelData model = ModelRegistry.Read(ModelSource.FromFile(path));
		if (model.TriangleCount == 0)
		{
			return null;
		}
		foreach (IModelThumbnailRenderer renderer in ModelRegistry.ThumbnailRenderersByPriority)
		{
			try
			{
				BitmapSource? bmp = renderer.RenderThumbnail(model, size);
				if (bmp != null)
				{
					if (!bmp.IsFrozen && bmp.CanFreeze)
					{
						bmp.Freeze();
					}
					return bmp;
				}
			}
			catch
			{
			}
		}
		return null;
	}
}
