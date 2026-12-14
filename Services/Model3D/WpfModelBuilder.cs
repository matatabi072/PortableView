using System.Collections.Generic;
using System;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using PortableView.Plugins;

namespace PortableView.Services.Model3D;

/// <summary>ModelData を WPF の 3D モデルにする。どのスレッドからでも呼べ、結果は Freeze 済み。</summary>
public static class WpfModelBuilder
{
	public static readonly Color DefaultColor = Color.FromRgb(0xB4, 0xBE, 0xCC);

	/// <summary>頂点をまとめるときの格子の分割数（一番長い辺をこの数に分ける）。</summary>
	private const int ClusterGrid = 160;

	/// <param name="maxTriangles">これを超えると頂点をまとめて三角形を減らす（サムネイル用）。0 で減らさない。</param>
	public static Model3DGroup Build(ModelData data, long maxTriangles = 0)
	{
		Model3DGroup group = new Model3DGroup();
		// 三角形が多すぎるときは近い頂点をまとめて減らす（一定間隔で間引くと穴だらけになる）
		double cell = 0.0;
		var bounds = data.GetBounds();
		if (maxTriangles > 0 && data.TriangleCount > maxTriangles && bounds.HasValue)
		{
			var b = bounds.Value;
			double extent = Math.Max(b.MaxX - b.MinX, Math.Max(b.MaxY - b.MinY, b.MaxZ - b.MinZ));
			cell = extent / ClusterGrid;
		}
		foreach (ModelPart part in data.Parts)
		{
			MeshGeometry3D? mesh = (cell > 0.0) ? BuildClusteredMesh(part, bounds!.Value.MinX, bounds.Value.MinY, bounds.Value.MinZ, cell) : BuildMesh(part);
			if (mesh == null)
			{
				continue;
			}
			Color color = DefaultColor;
			if (part.Color.HasValue)
			{
				uint c = part.Color.Value;
				color = Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);
			}
			GeometryModel3D model = new GeometryModel3D(mesh, MakeMaterial(color, 1.0))
			{
				// 開いた形状（裏面が見える）も描くため、裏も少し暗い色で塗る
				BackMaterial = MakeMaterial(color, 0.6)
			};
			model.Freeze();
			group.Children.Add(model);
		}
		group.Freeze();
		return group;
	}

	private static Material MakeMaterial(Color color, double shade)
	{
		Color c = Color.FromArgb(color.A, (byte)(color.R * shade), (byte)(color.G * shade), (byte)(color.B * shade));
		SolidColorBrush brush = new SolidColorBrush(c);
		brush.Freeze();
		// 鏡面反射は描画が 1 回増えて重くなるので使わない
		DiffuseMaterial material = new DiffuseMaterial(brush);
		material.Freeze();
		return material;
	}

	private static MeshGeometry3D? BuildMesh(ModelPart part)
	{
		float[] p = part.Positions;
		int[] idx = part.Indices;
		int vertexCount = p.Length / 3;
		if (vertexCount == 0 || idx.Length < 3)
		{
			return null;
		}
		MeshGeometry3D mesh = new MeshGeometry3D();
		Point3DCollection positions = new Point3DCollection(vertexCount);
		for (int i = 0; i < vertexCount; i++)
		{
			positions.Add(new Point3D(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]));
		}
		mesh.Positions = positions;
		float[]? n = part.Normals;
		if (n != null && n.Length == p.Length)
		{
			Vector3DCollection normals = new Vector3DCollection(vertexCount);
			for (int i = 0; i < vertexCount; i++)
			{
				normals.Add(new Vector3D(n[i * 3], n[i * 3 + 1], n[i * 3 + 2]));
			}
			mesh.Normals = normals;
		}
		Int32Collection indices = new Int32Collection(idx.Length - idx.Length % 3);
		for (int i = 0; i + 2 < idx.Length; i += 3)
		{
			int a = idx[i], b = idx[i + 1], c = idx[i + 2];
			if ((uint)a < (uint)vertexCount && (uint)b < (uint)vertexCount && (uint)c < (uint)vertexCount)
			{
				indices.Add(a);
				indices.Add(b);
				indices.Add(c);
			}
		}
		mesh.TriangleIndices = indices;
		mesh.Freeze();
		return mesh;
	}

	/// <summary>
	/// 格子の同じ升に入る頂点を 1 つ（平均位置）にまとめ、つぶれた三角形と重複を捨てる。
	/// 法線は WPF に共有頂点から求めさせる（なめらかな陰影になる）。
	/// </summary>
	private static MeshGeometry3D? BuildClusteredMesh(ModelPart part, double minX, double minY, double minZ, double cell)
	{
		float[] p = part.Positions;
		int[] idx = part.Indices;
		int vertexCount = p.Length / 3;
		if (vertexCount == 0 || idx.Length < 3)
		{
			return null;
		}
		Dictionary<long, int> cellToCluster = new Dictionary<long, int>();
		int[] clusterOf = new int[vertexCount];
		List<double> sum = new List<double>();
		List<int> count = new List<int>();
		for (int i = 0; i < vertexCount; i++)
		{
			long ix = (long)Math.Floor((p[i * 3] - minX) / cell);
			long iy = (long)Math.Floor((p[i * 3 + 1] - minY) / cell);
			long iz = (long)Math.Floor((p[i * 3 + 2] - minZ) / cell);
			long key = (ix & 0x1FFFFF) | ((iy & 0x1FFFFF) << 21) | ((iz & 0x1FFFFF) << 42);
			if (!cellToCluster.TryGetValue(key, out int c))
			{
				c = count.Count;
				cellToCluster[key] = c;
				sum.Add(0.0);
				sum.Add(0.0);
				sum.Add(0.0);
				count.Add(0);
			}
			clusterOf[i] = c;
			sum[c * 3] += p[i * 3];
			sum[c * 3 + 1] += p[i * 3 + 1];
			sum[c * 3 + 2] += p[i * 3 + 2];
			count[c]++;
		}
		Point3DCollection positions = new Point3DCollection(count.Count);
		for (int c = 0; c < count.Count; c++)
		{
			positions.Add(new Point3D(sum[c * 3] / count[c], sum[c * 3 + 1] / count[c], sum[c * 3 + 2] / count[c]));
		}
		HashSet<(int, int, int)> seen = new HashSet<(int, int, int)>();
		Int32Collection indices = new Int32Collection();
		for (int i = 0; i + 2 < idx.Length; i += 3)
		{
			int a = idx[i], b = idx[i + 1], c = idx[i + 2];
			if ((uint)a >= (uint)vertexCount || (uint)b >= (uint)vertexCount || (uint)c >= (uint)vertexCount)
			{
				continue;
			}
			a = clusterOf[a];
			b = clusterOf[b];
			c = clusterOf[c];
			if (a == b || b == c || a == c)
			{
				continue;
			}
			// 巻き順を保ったまま、一番小さい番号を先頭にそろえて重複を見分ける
			(int, int, int) k = (a < b && a < c) ? (a, b, c) : ((b < c) ? (b, c, a) : (c, a, b));
			if (seen.Add(k))
			{
				indices.Add(a);
				indices.Add(b);
				indices.Add(c);
			}
		}
		if (indices.Count == 0)
		{
			return null;
		}
		MeshGeometry3D mesh = new MeshGeometry3D
		{
			Positions = positions,
			TriangleIndices = indices
		};
		mesh.Freeze();
		return mesh;
	}

	/// <summary>外接球（中心と半径）。空なら原点と半径 1。</summary>
	public static (Point3D Center, double Radius) GetSphere(ModelData data)
	{
		var b = data.GetBounds();
		if (!b.HasValue)
		{
			return (new Point3D(0.0, 0.0, 0.0), 1.0);
		}
		var v = b.Value;
		Point3D center = new Point3D((v.MinX + v.MaxX) / 2.0, (v.MinY + v.MaxY) / 2.0, (v.MinZ + v.MaxZ) / 2.0);
		double r = Math.Sqrt(Math.Pow(v.MaxX - v.MinX, 2.0) + Math.Pow(v.MaxY - v.MinY, 2.0) + Math.Pow(v.MaxZ - v.MinZ, 2.0)) / 2.0;
		if (r <= 0.0 || double.IsNaN(r) || double.IsInfinity(r))
		{
			r = 1.0;
		}
		return (center, r);
	}
}
