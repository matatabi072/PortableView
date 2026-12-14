using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using PortableView.Plugins;

namespace PortableView.Services.Model3D;

/// <summary>STL（バイナリ / ASCII）。面ごとに頂点を持たせ、面の法線でフラットに陰影を付ける。</summary>
public sealed class StlReader : IModelReader
{
	public string Name => "内蔵 STL";

	public int Priority => 0;

	public IReadOnlyCollection<string> Extensions { get; } = new[] { ".stl" };

	public ModelData Read(ModelSource source)
	{
		using Stream raw = source.Open();
		Stream stream = raw.CanSeek ? raw : CopyToMemory(raw);
		ModelData data = new ModelData
		{
			Format = "STL",
			UpAxis = ModelUpAxis.Z
		};
		ModelPart part = IsBinary(stream) ? ReadBinary(stream, source, data.Warnings) : ReadAscii(stream, source, data.Warnings);
		part.Name = Path.GetFileNameWithoutExtension(source.FileName);
		data.Parts.Add(part);
		return data;
	}

	private static MemoryStream CopyToMemory(Stream s)
	{
		MemoryStream ms = new MemoryStream();
		s.CopyTo(ms);
		ms.Position = 0;
		return ms;
	}

	// 「solid」で始まるバイナリ STL があるので、先頭の文字だけでなくサイズと中身で判定する
	private static bool IsBinary(Stream s)
	{
		long len = s.Length;
		if (len < 84)
		{
			return false;
		}
		byte[] head = new byte[(int)Math.Min(len, 1024)];
		s.Position = 0;
		s.ReadExactly(head, 0, head.Length);
		s.Position = 0;
		uint count = BitConverter.ToUInt32(head, 80);
		if (84 + (long)count * 50 == len)
		{
			return true;
		}
		string text = Encoding.ASCII.GetString(head, 0, 5);
		if (!text.Equals("solid", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		// テキストの STL に NUL は無い。見出しが「solid」でも、末尾に余分なバイトが付いた
		// バイナリ STL（三角形の数とファイルの大きさが合わない）はこれで見分ける
		return Array.IndexOf(head, (byte)0, 0, head.Length) >= 0;
	}

	private static ModelPart ReadBinary(Stream s, ModelSource source, List<string> warnings)
	{
		using BinaryReader br = new BinaryReader(s, Encoding.ASCII, leaveOpen: true);
		s.Position = 80;
		long count = br.ReadUInt32();
		long fits = (s.Length - 84) / 50;
		if (count > fits)
		{
			warnings.Add($"ファイルが途中で切れています（三角形 {count:N0} 個のうち {fits:N0} 個を表示）");
			count = fits;
		}
		else if (count == 0 && fits > 0)
		{
			// 三角形の数を 0 のまま書き出すソフトがあるので、ファイルの大きさから求める
			count = fits;
		}
		if (count * 9 > int.MaxValue)
		{
			throw new InvalidDataException("三角形が多すぎて読み込めません");
		}
		float[] pos = new float[count * 9];
		float[] nrm = new float[count * 9];
		int[] idx = new int[count * 3];
		byte[] buf = new byte[50 * 4096];
		long done = 0;
		while (done < count)
		{
			source.Cancellation.ThrowIfCancellationRequested();
			int batch = (int)Math.Min(4096, count - done);
			s.ReadExactly(buf, 0, batch * 50);
			for (int t = 0; t < batch; t++)
			{
				int o = t * 50;
				long tri = done + t;
				long p = tri * 9;
				float nx = BitConverter.ToSingle(buf, o);
				float ny = BitConverter.ToSingle(buf, o + 4);
				float nz = BitConverter.ToSingle(buf, o + 8);
				for (int k = 0; k < 9; k++)
				{
					pos[p + k] = BitConverter.ToSingle(buf, o + 12 + k * 4);
				}
				SetFacetNormal(pos, nrm, p, nx, ny, nz);
				idx[tri * 3] = (int)(tri * 3);
				idx[tri * 3 + 1] = (int)(tri * 3 + 1);
				idx[tri * 3 + 2] = (int)(tri * 3 + 2);
			}
			done += batch;
		}
		return new ModelPart
		{
			Positions = pos,
			Normals = nrm,
			Indices = idx
		};
	}

	private static ModelPart ReadAscii(Stream s, ModelSource source, List<string> warnings)
	{
		int dropped = 0;
		List<float> pos = new List<float>();
		List<float> facetNormals = new List<float>();
		float nx = 0f, ny = 0f, nz = 0f;
		int facetStart = 0;
		using StreamReader sr = new StreamReader(s, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, 65536, leaveOpen: true);
		string? line;
		int lineNo = 0;
		Span<float> v = stackalloc float[3];
		while ((line = sr.ReadLine()) != null)
		{
			if ((++lineNo & 0xFFFF) == 0)
			{
				source.Cancellation.ThrowIfCancellationRequested();
			}
			ReadOnlySpan<char> span = line.AsSpan().Trim();
			if (span.StartsWith("facet", StringComparison.OrdinalIgnoreCase))
			{
				// facet normal nx ny nz
				nx = ny = nz = 0f;
				if (ParseFloats(span, 2, v) == 3)
				{
					nx = v[0];
					ny = v[1];
					nz = v[2];
				}
				facetStart = pos.Count;
			}
			else if (span.StartsWith("vertex", StringComparison.OrdinalIgnoreCase))
			{
				if (ParseFloats(span, 1, v) == 3)
				{
					pos.Add(v[0]);
					pos.Add(v[1]);
					pos.Add(v[2]);
				}
			}
			else if (span.StartsWith("endfacet", StringComparison.OrdinalIgnoreCase))
			{
				// 3 頂点でない面は STL の規格外。4 つ以上は先頭 3 つ、足りなければ捨てる
				int verts = (pos.Count - facetStart) / 3;
				if (verts < 3)
				{
					dropped++;
				}
				int keep = verts >= 3 ? facetStart + 9 : facetStart;
				pos.RemoveRange(keep, pos.Count - keep);
				if (verts >= 3)
				{
					facetNormals.Add(nx);
					facetNormals.Add(ny);
					facetNormals.Add(nz);
				}
				facetStart = pos.Count;
			}
		}
		if (dropped > 0)
		{
			warnings.Add($"読めない面 {dropped:N0} 個を飛ばしました");
		}
		int triCount = Math.Min(pos.Count / 9, facetNormals.Count / 3);
		float[] p = pos.GetRange(0, triCount * 9).ToArray();
		float[] nrm = new float[p.Length];
		int[] idx = new int[triCount * 3];
		for (int t = 0; t < triCount; t++)
		{
			SetFacetNormal(p, nrm, t * 9L, facetNormals[t * 3], facetNormals[t * 3 + 1], facetNormals[t * 3 + 2]);
			idx[t * 3] = t * 3;
			idx[t * 3 + 1] = t * 3 + 1;
			idx[t * 3 + 2] = t * 3 + 2;
		}
		return new ModelPart
		{
			Positions = p,
			Normals = nrm,
			Indices = idx
		};
	}

	private static int ParseFloats(ReadOnlySpan<char> line, int skipTokens, Span<float> output)
	{
		int found = 0;
		int token = 0;
		foreach (ReadOnlySpan<char> tok in new SpanTokens(line))
		{
			if (token++ < skipTokens)
			{
				continue;
			}
			if (found < output.Length && float.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out float f))
			{
				output[found++] = f;
			}
		}
		return found;
	}

	// ファイルの法線は 0 や向きの誤りが多いので、頂点の巻き順から求めた法線を基本にする
	private static void SetFacetNormal(float[] pos, float[] nrm, long p, float fx, float fy, float fz)
	{
		float ax = pos[p + 3] - pos[p], ay = pos[p + 4] - pos[p + 1], az = pos[p + 5] - pos[p + 2];
		float bx = pos[p + 6] - pos[p], by = pos[p + 7] - pos[p + 1], bz = pos[p + 8] - pos[p + 2];
		float nx = ay * bz - az * by;
		float ny = az * bx - ax * bz;
		float nz = ax * by - ay * bx;
		float len = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
		if (len > 0f && float.IsFinite(len))
		{
			nx /= len;
			ny /= len;
			nz /= len;
		}
		else
		{
			nx = fx;
			ny = fy;
			nz = fz;
		}
		for (int k = 0; k < 3; k++)
		{
			nrm[p + k * 3] = nx;
			nrm[p + k * 3 + 1] = ny;
			nrm[p + k * 3 + 2] = nz;
		}
	}
}
