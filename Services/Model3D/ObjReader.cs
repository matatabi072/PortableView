using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using PortableView.Plugins;

namespace PortableView.Services.Model3D;

/// <summary>
/// Wavefront OBJ。v / vn / f と、mtllib・usemtl の色（Kd と透明度 d / Tr）に対応。
/// テクスチャ画像は使わない（色だけ）。多角形の面は扇形に三角形へ分割する。
/// </summary>
public sealed class ObjReader : IModelReader
{
	private sealed class PartBuilder
	{
		public string Material = "";

		public readonly List<float> Positions = new List<float>();

		public readonly List<float> Normals = new List<float>();

		public readonly List<int> Indices = new List<int>();

		public readonly Dictionary<long, int> VertexMap = new Dictionary<long, int>();

		public bool AllHaveNormals = true;
	}

	public string Name => "内蔵 OBJ";

	public int Priority => 0;

	public IReadOnlyCollection<string> Extensions { get; } = new[] { ".obj" };

	public ModelData Read(ModelSource source)
	{
		List<float> v = new List<float>();
		List<float> vn = new List<float>();
		Dictionary<string, uint> materials = new Dictionary<string, uint>(StringComparer.Ordinal);
		Dictionary<string, PartBuilder> parts = new Dictionary<string, PartBuilder>(StringComparer.Ordinal);
		List<string> partOrder = new List<string>();
		PartBuilder current = GetPart(parts, partOrder, "");
		ModelData data = new ModelData
		{
			Format = "OBJ",
			UpAxis = ModelUpAxis.Y
		};
		int skippedFaces = 0;
		List<string> missingMtl = new List<string>();
		List<(int v, int n)> face = new List<(int, int)>(8);
		using Stream stream = source.Open();
		// コンパイラーが出力する .obj（バイナリ）は Wavefront OBJ ではない。先頭に NUL があれば読まずに断る
		if (stream.CanSeek)
		{
			byte[] head = new byte[4096];
			int n = stream.Read(head, 0, head.Length);
			// UTF-16 のテキスト（BOM 付き）は NUL を含むが OBJ として読める
			bool utf16 = n >= 2 && ((head[0] == 0xFF && head[1] == 0xFE) || (head[0] == 0xFE && head[1] == 0xFF));
			if (!utf16 && Array.IndexOf(head, (byte)0, 0, n) >= 0)
			{
				throw new InvalidDataException("Wavefront OBJ（3D）ではありません（プログラムの .obj ファイルの可能性があります）");
			}
			stream.Position = 0;
		}
		using StreamReader sr = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, 65536);
		string? line;
		int lineNo = 0;
		string pending = "";
		while ((line = sr.ReadLine()) != null)
		{
			if ((++lineNo & 0xFFFF) == 0)
			{
				source.Cancellation.ThrowIfCancellationRequested();
			}
			// 行末の \ は次の行へ続く
			if (line.EndsWith('\\'))
			{
				pending += line.Substring(0, line.Length - 1) + " ";
				continue;
			}
			if (pending.Length > 0)
			{
				line = pending + line;
				pending = "";
			}
			ReadOnlySpan<char> span = line.AsSpan().Trim();
			if (span.IsEmpty || span[0] == '#')
			{
				continue;
			}
			int sp = span.IndexOfAny(' ', '\t');
			ReadOnlySpan<char> key = sp < 0 ? span : span.Slice(0, sp);
			ReadOnlySpan<char> rest = sp < 0 ? ReadOnlySpan<char>.Empty : span.Slice(sp + 1).Trim();
			if (key.SequenceEqual("v"))
			{
				AddFloats(rest, v, 3);
			}
			else if (key.SequenceEqual("vn"))
			{
				AddFloats(rest, vn, 3);
			}
			else if (key.SequenceEqual("f"))
			{
				face.Clear();
				bool ok = true;
				foreach (ReadOnlySpan<char> tok in new SpanTokens(rest))
				{
					if (!ParseFaceVertex(tok, v.Count / 3, vn.Count / 3, out int vi, out int ni))
					{
						ok = false;
						break;
					}
					face.Add((vi, ni));
				}
				if (!ok || face.Count < 3)
				{
					skippedFaces++;
					continue;
				}
				int first = AddVertex(current, face[0], v, vn);
				int prev = AddVertex(current, face[1], v, vn);
				for (int i = 2; i < face.Count; i++)
				{
					int cur = AddVertex(current, face[i], v, vn);
					current.Indices.Add(first);
					current.Indices.Add(prev);
					current.Indices.Add(cur);
					prev = cur;
				}
			}
			else if (key.SequenceEqual("usemtl"))
			{
				current = GetPart(parts, partOrder, rest.ToString());
			}
			else if (key.SequenceEqual("mtllib"))
			{
				// ファイル名に空白を含むことがあるので、まず全体で開き、だめなら空白区切りで開く
				string all = rest.ToString();
				if (!LoadMtl(source, all, materials))
				{
					foreach (string name in all.Split(' ', StringSplitOptions.RemoveEmptyEntries))
					{
						if (!LoadMtl(source, name, materials))
						{
							missingMtl.Add(name);
						}
					}
				}
			}
		}
		foreach (string name in partOrder)
		{
			PartBuilder pb = parts[name];
			if (pb.Indices.Count == 0)
			{
				continue;
			}
			ModelPart part = pb.AllHaveNormals ? new ModelPart
			{
				Name = pb.Material,
				Positions = pb.Positions.ToArray(),
				Normals = pb.Normals.ToArray(),
				Indices = pb.Indices.ToArray()
			} : Flatten(pb);
			if (materials.TryGetValue(pb.Material, out uint color))
			{
				part.Color = color;
			}
			data.Parts.Add(part);
		}
		if (skippedFaces > 0)
		{
			data.Warnings.Add($"読めない面 {skippedFaces:N0} 個を飛ばしました");
		}
		if (missingMtl.Count > 0 && source.FilePath != null)
		{
			data.Warnings.Add("材質ファイルが見つかりません: " + string.Join(", ", missingMtl));
		}
		return data;
	}

	/// <summary>
	/// 法線の無い面は面ごとの法線でフラットに塗る。共有頂点のまま表示側に任せると、
	/// 箱の角のような折れ目までなめらかにぼかされ、形が分かりにくくなるため。
	/// </summary>
	private static ModelPart Flatten(PartBuilder pb)
	{
		List<int> idx = pb.Indices;
		List<float> src = pb.Positions;
		float[] pos = new float[idx.Count * 3];
		float[] nrm = new float[idx.Count * 3];
		int[] outIdx = new int[idx.Count];
		for (int t = 0; t + 2 < idx.Count; t += 3)
		{
			for (int k = 0; k < 3; k++)
			{
				int v = idx[t + k];
				pos[(t + k) * 3] = src[v * 3];
				pos[(t + k) * 3 + 1] = src[v * 3 + 1];
				pos[(t + k) * 3 + 2] = src[v * 3 + 2];
				outIdx[t + k] = t + k;
			}
			int p = t * 3;
			float ax = pos[p + 3] - pos[p], ay = pos[p + 4] - pos[p + 1], az = pos[p + 5] - pos[p + 2];
			float bx = pos[p + 6] - pos[p], by = pos[p + 7] - pos[p + 1], bz = pos[p + 8] - pos[p + 2];
			float nx = ay * bz - az * by, ny = az * bx - ax * bz, nz = ax * by - ay * bx;
			float len = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
			if (len > 0f)
			{
				nx /= len;
				ny /= len;
				nz /= len;
			}
			for (int k = 0; k < 3; k++)
			{
				nrm[p + k * 3] = nx;
				nrm[p + k * 3 + 1] = ny;
				nrm[p + k * 3 + 2] = nz;
			}
		}
		return new ModelPart
		{
			Name = pb.Material,
			Positions = pos,
			Normals = nrm,
			Indices = outIdx
		};
	}

	private static PartBuilder GetPart(Dictionary<string, PartBuilder> parts, List<string> order, string material)
	{
		if (!parts.TryGetValue(material, out PartBuilder pb))
		{
			pb = new PartBuilder
			{
				Material = material
			};
			parts[material] = pb;
			order.Add(material);
		}
		return pb;
	}

	private static int AddVertex(PartBuilder part, (int v, int n) fv, List<float> v, List<float> vn)
	{
		long key = ((long)fv.v << 32) | (uint)(fv.n + 1);
		if (part.VertexMap.TryGetValue(key, out int index))
		{
			return index;
		}
		index = part.Positions.Count / 3;
		part.Positions.Add(v[fv.v * 3]);
		part.Positions.Add(v[fv.v * 3 + 1]);
		part.Positions.Add(v[fv.v * 3 + 2]);
		// 長さ 0 の法線（vn 0 0 0）は陰影が付かず真っ黒になるので、無いものとして面の法線を使う
		if (fv.n >= 0 && (vn[fv.n * 3] != 0f || vn[fv.n * 3 + 1] != 0f || vn[fv.n * 3 + 2] != 0f))
		{
			part.Normals.Add(vn[fv.n * 3]);
			part.Normals.Add(vn[fv.n * 3 + 1]);
			part.Normals.Add(vn[fv.n * 3 + 2]);
		}
		else
		{
			part.AllHaveNormals = false;
		}
		part.VertexMap[key] = index;
		return index;
	}

	// "v", "v/vt", "v//vn", "v/vt/vn"。負の番号は末尾からの位置
	private static bool ParseFaceVertex(ReadOnlySpan<char> tok, int vCount, int nCount, out int vi, out int ni)
	{
		vi = -1;
		ni = -1;
		int s1 = tok.IndexOf('/');
		ReadOnlySpan<char> vPart = s1 < 0 ? tok : tok.Slice(0, s1);
		if (!int.TryParse(vPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int raw) || !Resolve(raw, vCount, out vi))
		{
			return false;
		}
		if (s1 >= 0)
		{
			ReadOnlySpan<char> after = tok.Slice(s1 + 1);
			int s2 = after.IndexOf('/');
			if (s2 >= 0)
			{
				ReadOnlySpan<char> nPart = after.Slice(s2 + 1);
				if (!nPart.IsEmpty && int.TryParse(nPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rawN) && Resolve(rawN, nCount, out int n))
				{
					ni = n;
				}
			}
		}
		return true;
	}

	private static bool Resolve(int raw, int count, out int index)
	{
		index = raw > 0 ? raw - 1 : count + raw;
		return raw != 0 && index >= 0 && index < count;
	}

	private static void AddFloats(ReadOnlySpan<char> rest, List<float> target, int n)
	{
		int added = 0;
		foreach (ReadOnlySpan<char> tok in new SpanTokens(rest))
		{
			if (added >= n)
			{
				break;
			}
			float.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out float f);
			target.Add(f);
			added++;
		}
		for (; added < n; added++)
		{
			target.Add(0f);
		}
	}

	private static bool LoadMtl(ModelSource source, string name, Dictionary<string, uint> materials)
	{
		Stream? s = source.OpenRelated(name.Trim());
		if (s == null)
		{
			return false;
		}
		using (s)
		{
			using StreamReader sr = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
			string current = "";
			float r = 0.8f, g = 0.8f, b = 0.8f, a = 1f;
			bool has = false;
			void Commit()
			{
				if (has)
				{
					materials[current] = ToArgb(r, g, b, a);
				}
			}
			string? line;
			while ((line = sr.ReadLine()) != null)
			{
				string[] t = line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
				if (t.Length == 0)
				{
					continue;
				}
				switch (t[0])
				{
				case "newmtl":
					Commit();
					current = line.Trim().Substring(6).Trim();
					r = g = b = 0.8f;
					a = 1f;
					has = true;
					break;
				case "Kd":
					if (t.Length >= 4)
					{
						r = F(t[1]);
						g = F(t[2]);
						b = F(t[3]);
					}
					break;
				case "d":
					if (t.Length >= 2)
					{
						a = F(t[1]);
					}
					break;
				case "Tr":
					if (t.Length >= 2)
					{
						a = 1f - F(t[1]);
					}
					break;
				}
			}
			Commit();
		}
		return true;
	}

	private static float F(string s)
	{
		float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float f);
		return f;
	}

	private static uint ToArgb(float r, float g, float b, float a)
	{
		static uint C(float x) => (uint)Math.Clamp((int)MathF.Round(x * 255f), 0, 255);
		// 透明度 0 の材質は見えなくなるだけなので、少しは見えるようにする
		uint alpha = Math.Max(C(a), 40u);
		return (alpha << 24) | (C(r) << 16) | (C(g) << 8) | C(b);
	}
}
