using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows.Media.Imaging;
using System.Xml;
using PortableView.Plugins;

namespace PortableView.Services.Model3D;

/// <summary>
/// 3MF（Bambu Studio・PrusaSlicer などの 3D プリント用）。ZIP の中の XML から形だけを読む。
/// Bambu Studio は本体の 3D/3dmodel.model に部品の参照（component の p:path）と配置だけを書き、
/// 形そのものは 3D/Objects/object_N.model に置くので、参照をたどって配置の行列を掛け合わせる。
/// 色・塗り分け・スライス設定は読まない。
/// </summary>
public sealed class ThreeMfReader : IModelReader
{
	private sealed class ObjectDef
	{
		public string Name = "";

		/// <summary>3MF の object の type（model / support / solidsupport / other）。</summary>
		public string Type = "model";

		public float[]? Vertices;

		public int[]? Triangles;

		public readonly List<(string? Path, int Id, double[] Transform)> Components = new List<(string?, int, double[])>();
	}

	private sealed class ModelFile
	{
		public readonly Dictionary<int, ObjectDef> Objects = new Dictionary<int, ObjectDef>();

		public readonly List<(string? Path, int Id, double[] Transform)> Items = new List<(string?, int, double[])>();

		public string Unit = "millimeter";
	}

	private const string ProductionNs = "http://schemas.microsoft.com/3dmanufacturing/production/2015/06";

	private const string ModelRelType = "http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel";

	private const string ThumbnailRelType = "http://schemas.openxmlformats.org/package/2006/relationships/metadata/thumbnail";

	/// <summary>部品の参照の深さの上限。</summary>
	private const int MaxDepth = 16;

	/// <summary>部品をたどる回数の上限（同じ部品を何重にも並べる壊れたファイルで止まらないように）。</summary>
	private const int MaxVisits = 1000000;

	/// <summary>表示する部品の数の上限（部品ごとに描画の手間がかかるため）。</summary>
	private const int MaxParts = 100000;

	/// <summary>読み込む三角形の上限（これを超えるとメモリーが足りなくなる）。</summary>
	private const long MaxTriangles = 20000000;

	/// <summary>1 回の読み込みで共有する状態。</summary>
	private sealed class Context
	{
		public required ZipArchive Zip;

		public required ModelSource Source;

		public required ModelData Data;

		public required string RootPath;

		public readonly Dictionary<string, ModelFile> Files = new Dictionary<string, ModelFile>(StringComparer.OrdinalIgnoreCase);

		public readonly List<string> Missing = new List<string>();

		/// <summary>表示しない部品（Bambu Studio のモディファイア・負のパーツなど）。(本体の object id, 部品の object id)。</summary>
		public readonly HashSet<(int, int)> ExcludedParts = new HashSet<(int, int)>();

		/// <summary>表示しない三角形の範囲（PrusaSlicer のモディファイアなど）。本体の object id ごと。</summary>
		public readonly Dictionary<int, List<(int First, int Last)>> ExcludedRanges = new Dictionary<int, List<(int, int)>>();

		/// <summary>いまたどっている部品（循環参照を見つけるため）。</summary>
		public readonly HashSet<(string, int)> Ancestors = new HashSet<(string, int)>();

		public long Triangles;

		public int Visits;

		public bool Truncated;

		public bool Cyclic;

		public int SkippedHelpers;
	}

	private static readonly double[] Identity = { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 };

	public string Name => "内蔵 3MF";

	public int Priority => 0;

	public IReadOnlyCollection<string> Extensions { get; } = new[] { ".3mf" };

	public ModelData Read(ModelSource source)
	{
		using Stream raw = source.Open();
		Stream stream = raw.CanSeek ? raw : CopyToMemory(raw);
		ZipArchive zip;
		try
		{
			zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
		}
		catch (InvalidDataException)
		{
			throw new InvalidDataException("3MF（ZIP 形式）として開けません。ファイルが壊れている可能性があります");
		}
		using (zip)
		{
			try
			{
				return ReadPackage(zip, source);
			}
			catch (XmlException ex)
			{
				string where = ex.LineNumber > 0 ? $"（{ex.LineNumber} 行目）" : "";
				throw new InvalidDataException("3MF の中の XML を読めません" + where + "。ファイルが壊れている可能性があります");
			}
			catch (InvalidDataException ex) when (ex.Source == "System.IO.Compression")
			{
				throw new InvalidDataException("3MF の中のデータを展開できません。ファイルが壊れている可能性があります");
			}
		}
	}

	private static ModelData ReadPackage(ZipArchive zip, ModelSource source)
	{
		string rootPath = FindRootModel(zip) ?? throw new InvalidDataException("3MF の中に 3D モデル（.model）がありません");
		Context ctx = new Context
		{
			Zip = zip,
			Source = source,
			RootPath = NormalizePath(rootPath),
			Data = new ModelData
			{
				Format = "3MF",
				UpAxis = ModelUpAxis.Z
			}
		};
		ModelFile root = LoadModelFile(ctx, rootPath) ?? throw new InvalidDataException(rootPath + " を開けません");
		ReadBambuSettings(ctx);
		ReadPrusaSettings(ctx);
		List<(string?, int, double[])> items = root.Items;
		if (items.Count == 0)
		{
			// build が無いファイルは、形を持つ部品をそのまま並べる
			items = root.Objects.Keys.Select((int id) => ((string?)null, id, Identity)).ToList();
		}
		foreach (var (path, id, transform) in items)
		{
			string p = path != null ? NormalizePath(path) : ctx.RootPath;
			// type="other" は印刷しない物（規格上 build から参照しない）なので出さない
			if (LoadModelFile(ctx, p) is ModelFile f && f.Objects.TryGetValue(id, out ObjectDef? o) && o.Type == "other")
			{
				continue;
			}
			Emit(ctx, p, id, transform, 0, id);
		}
		ModelData data = ctx.Data;
		if (data.TriangleCount == 0)
		{
			bool sliced = zip.Entries.Any((ZipArchiveEntry e) => e.FullName.EndsWith(".gcode", StringComparison.OrdinalIgnoreCase));
			throw new InvalidDataException(sliced ? "形状データがありません（スライス済みの G-code だけを含む 3MF です）" : (ctx.Truncated ? "部品の入れ子が深すぎるため表示できません" : "形状データ（メッシュ）がありません"));
		}
		if (ctx.Truncated)
		{
			data.Warnings.Add("部品や三角形が多すぎるため、途中までを表示しています");
		}
		if (ctx.Cyclic)
		{
			data.Warnings.Add("自分自身を参照する部品を飛ばしました（ファイルが壊れている可能性があります）");
		}
		if (ctx.Missing.Count > 0)
		{
			data.Warnings.Add("見つからない部品: " + string.Join(", ", ctx.Missing.Distinct().Take(5)));
		}
		if (ctx.SkippedHelpers > 0)
		{
			data.Warnings.Add($"モディファイア・負のパーツなど {ctx.SkippedHelpers:N0} 個は表示していません");
		}
		if (!string.Equals(root.Unit, "millimeter", StringComparison.OrdinalIgnoreCase))
		{
			data.Warnings.Add("単位: " + root.Unit);
		}
		return data;
	}

	/// <summary>
	/// Bambu Studio / OrcaSlicer の Metadata/model_settings.config。
	/// 本体の object の下の part ごとに subtype があり、normal_part 以外（modifier_part・negative_part・
	/// support_blocker・support_enforcer）は印刷される形ではないので出さない。part の id は
	/// 本体の object の component が参照する objectid と同じ。
	/// </summary>
	private static void ReadBambuSettings(Context ctx)
	{
		ZipArchiveEntry? entry = FindEntry(ctx.Zip, "Metadata/model_settings.config");
		if (entry == null)
		{
			return;
		}
		try
		{
			using Stream s = entry.Open();
			using XmlReader xr = XmlReader.Create(s, SafeXml());
			int objectId = -1;
			while (xr.Read())
			{
				if (xr.NodeType != XmlNodeType.Element)
				{
					continue;
				}
				if (xr.LocalName == "object")
				{
					objectId = ParseInt(xr.GetAttribute("id"));
				}
				else if (xr.LocalName == "part" && objectId >= 0)
				{
					string? subtype = xr.GetAttribute("subtype");
					if (subtype != null && subtype != "normal_part")
					{
						ctx.ExcludedParts.Add((objectId, ParseInt(xr.GetAttribute("id"))));
					}
				}
			}
		}
		catch (Exception ex) when (ex is XmlException || ex is InvalidDataException)
		{
			// 設定が読めなくても形は出す
		}
	}

	/// <summary>
	/// PrusaSlicer の Metadata/Slic3r_PE_model.config。1 つのメッシュの中で三角形の範囲（firstid〜lastid）ごとに
	/// volume があり、modifier=1 や volume_type が ModelPart 以外のものは印刷される形ではないので出さない。
	/// </summary>
	private static void ReadPrusaSettings(Context ctx)
	{
		ZipArchiveEntry? entry = FindEntry(ctx.Zip, "Metadata/Slic3r_PE_model.config");
		if (entry == null)
		{
			return;
		}
		try
		{
			using Stream s = entry.Open();
			using XmlReader xr = XmlReader.Create(s, SafeXml());
			int objectId = -1;
			(int First, int Last) range = (-1, -1);
			bool exclude = false;
			while (xr.Read())
			{
				if (xr.NodeType == XmlNodeType.EndElement && xr.LocalName == "volume")
				{
					AddRange();
					continue;
				}
				if (xr.NodeType != XmlNodeType.Element)
				{
					continue;
				}
				if (xr.LocalName == "object")
				{
					objectId = ParseInt(xr.GetAttribute("id"));
				}
				else if (xr.LocalName == "volume")
				{
					range = (ParseInt(xr.GetAttribute("firstid")), ParseInt(xr.GetAttribute("lastid")));
					exclude = false;
					if (xr.IsEmptyElement)
					{
						AddRange();
					}
				}
				else if (xr.LocalName == "metadata" && xr.GetAttribute("type") == "volume")
				{
					string? key = xr.GetAttribute("key");
					string? value = xr.GetAttribute("value");
					if ((key == "modifier" && value == "1") || (key == "volume_type" && value != null && value != "ModelPart"))
					{
						exclude = true;
					}
				}
			}

			void AddRange()
			{
				if (exclude && objectId >= 0 && range.First >= 0 && range.Last >= range.First)
				{
					if (!ctx.ExcludedRanges.TryGetValue(objectId, out List<(int, int)>? list))
					{
						list = new List<(int, int)>();
						ctx.ExcludedRanges[objectId] = list;
					}
					list.Add(range);
				}
				exclude = false;
				range = (-1, -1);
			}
		}
		catch (Exception ex) when (ex is XmlException || ex is InvalidDataException)
		{
		}
	}

	private static XmlReaderSettings SafeXml()
	{
		return new XmlReaderSettings
		{
			DtdProcessing = DtdProcessing.Prohibit,
			XmlResolver = null,
			IgnoreComments = true,
			IgnoreWhitespace = true
		};
	}

	private static MemoryStream CopyToMemory(Stream s)
	{
		MemoryStream ms = new MemoryStream();
		s.CopyTo(ms);
		ms.Position = 0;
		return ms;
	}

	/// <param name="rootId">build の item が指す本体の object id（モディファイアを見分けるため）。</param>
	private static void Emit(Context ctx, string path, int id, double[] transform, int depth, int rootId)
	{
		ctx.Source.Cancellation.ThrowIfCancellationRequested();
		if (depth > MaxDepth || ++ctx.Visits > MaxVisits || ctx.Triangles >= MaxTriangles || ctx.Data.Parts.Count >= MaxParts)
		{
			ctx.Truncated = true;
			return;
		}
		if (!ctx.Ancestors.Add((path, id)))
		{
			ctx.Cyclic = true;
			return;
		}
		try
		{
			ModelFile? file = LoadModelFile(ctx, path);
			if (file == null || !file.Objects.TryGetValue(id, out ObjectDef? obj))
			{
				ctx.Missing.Add($"{path}#{id}");
				return;
			}
			if (obj.Vertices != null && obj.Triangles != null && obj.Triangles.Length >= 3)
			{
				List<(int, int)>? excluded = null;
				if (depth == 0 && string.Equals(path, ctx.RootPath, StringComparison.OrdinalIgnoreCase))
				{
					ctx.ExcludedRanges.TryGetValue(id, out excluded);
				}
				ModelPart part = BuildPart(obj, transform, excluded, MaxTriangles - ctx.Triangles, out bool cut);
				if (excluded != null)
				{
					ctx.SkippedHelpers += excluded.Count;
				}
				ctx.Truncated |= cut;
				ctx.Triangles += part.Indices.Length / 3;
				if (part.Indices.Length > 0)
				{
					ctx.Data.Parts.Add(part);
				}
			}
			foreach (var (childPath, childId, childTransform) in obj.Components)
			{
				if (depth == 0 && ctx.ExcludedParts.Contains((rootId, childId)))
				{
					ctx.SkippedHelpers++;
					continue;
				}
				Emit(ctx, childPath != null ? NormalizePath(childPath) : path, childId, Compose(childTransform, transform), depth + 1, rootId);
			}
		}
		finally
		{
			ctx.Ancestors.Remove((path, id));
		}
	}

	/// <summary>配置の行列を掛けて、STL と同じく面ごとの法線でフラットに塗れる形にする。</summary>
	/// <param name="excluded">出さない三角形の番号の範囲（両端を含む）。</param>
	/// <param name="limit">出す三角形の上限。</param>
	private static ModelPart BuildPart(ObjectDef obj, double[] m, List<(int First, int Last)>? excluded, long limit, out bool cut)
	{
		float[] v = obj.Vertices!;
		int[] tri = obj.Triangles!;
		int vertexCount = v.Length / 3;
		// 鏡像（行列式が負）では裏表が入れ替わるので、巻き順を戻す
		double det = m[0] * (m[4] * m[8] - m[5] * m[7]) - m[1] * (m[3] * m[8] - m[5] * m[6]) + m[2] * (m[3] * m[7] - m[4] * m[6]);
		bool flip = det < 0.0;
		bool[] use = new bool[tri.Length / 3];
		int triCount = 0;
		cut = false;
		for (int t = 0; t < use.Length; t++)
		{
			int i = t * 3;
			int a = tri[i], b = tri[i + 1], c = tri[i + 2];
			if ((uint)a >= (uint)vertexCount || (uint)b >= (uint)vertexCount || (uint)c >= (uint)vertexCount)
			{
				continue;
			}
			// 座標が読めなかった頂点（NaN）を含む面は出さない
			if (!IsFinite(v, a) || !IsFinite(v, b) || !IsFinite(v, c))
			{
				continue;
			}
			if (excluded != null && excluded.Any(((int First, int Last) r) => t >= r.First && t <= r.Last))
			{
				continue;
			}
			if (triCount >= limit)
			{
				cut = true;
				break;
			}
			use[t] = true;
			triCount++;
		}
		float[] pos = new float[triCount * 9];
		float[] nrm = new float[triCount * 9];
		int[] idx = new int[triCount * 3];
		int o = 0;
		for (int t = 0; t < use.Length; t++)
		{
			if (!use[t])
			{
				continue;
			}
			int i = t * 3;
			int a = tri[i], b = tri[i + 1], c = tri[i + 2];
			if (flip)
			{
				(b, c) = (c, b);
			}
			int p = o * 9;
			Transform(v, a, m, pos, p);
			Transform(v, b, m, pos, p + 3);
			Transform(v, c, m, pos, p + 6);
			float ax = pos[p + 3] - pos[p], ay = pos[p + 4] - pos[p + 1], az = pos[p + 5] - pos[p + 2];
			float bx = pos[p + 6] - pos[p], by = pos[p + 7] - pos[p + 1], bz = pos[p + 8] - pos[p + 2];
			float nx = ay * bz - az * by, ny = az * bx - ax * bz, nz = ax * by - ay * bx;
			float len = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
			if (len > 0f && float.IsFinite(len))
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
				idx[o * 3 + k] = o * 3 + k;
			}
			o++;
		}
		return new ModelPart
		{
			Name = obj.Name,
			Positions = pos,
			Normals = nrm,
			Indices = idx
		};
	}

	private static bool IsFinite(float[] v, int i)
	{
		return float.IsFinite(v[i * 3]) && float.IsFinite(v[i * 3 + 1]) && float.IsFinite(v[i * 3 + 2]);
	}

	// 3MF の行列は行ベクトル式: x' = x*m00 + y*m10 + z*m20 + m30（m は m00 m01 m02 m10 ... m32 の順）
	private static void Transform(float[] v, int i, double[] m, float[] dst, int d)
	{
		double x = v[i * 3], y = v[i * 3 + 1], z = v[i * 3 + 2];
		dst[d] = (float)(x * m[0] + y * m[3] + z * m[6] + m[9]);
		dst[d + 1] = (float)(x * m[1] + y * m[4] + z * m[7] + m[10]);
		dst[d + 2] = (float)(x * m[2] + y * m[5] + z * m[8] + m[11]);
	}

	/// <summary>先に a、次に b を掛けた行列。</summary>
	private static double[] Compose(double[] a, double[] b)
	{
		double[] r = new double[12];
		for (int i = 0; i < 3; i++)
		{
			for (int j = 0; j < 3; j++)
			{
				r[i * 3 + j] = a[i * 3] * b[j] + a[i * 3 + 1] * b[3 + j] + a[i * 3 + 2] * b[6 + j];
			}
		}
		for (int j = 0; j < 3; j++)
		{
			r[9 + j] = a[9] * b[j] + a[10] * b[3 + j] + a[11] * b[6 + j] + b[9 + j];
		}
		return r;
	}

	private static double[] ParseTransform(string? s)
	{
		if (string.IsNullOrWhiteSpace(s))
		{
			return Identity;
		}
		string[] parts = s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
		if (parts.Length != 12)
		{
			return Identity;
		}
		double[] m = new double[12];
		for (int i = 0; i < 12; i++)
		{
			if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out m[i]) || !double.IsFinite(m[i]))
			{
				return Identity;
			}
		}
		return m;
	}

	private static string NormalizePath(string path)
	{
		string p = path.Replace('\\', '/').TrimStart('/');
		try
		{
			p = Uri.UnescapeDataString(p);
		}
		catch
		{
		}
		return p;
	}

	private static ZipArchiveEntry? FindEntry(ZipArchive zip, string path)
	{
		string p = NormalizePath(path);
		return zip.GetEntry(p) ?? zip.Entries.FirstOrDefault((ZipArchiveEntry e) => string.Equals(e.FullName, p, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>_rels/.rels が指す本体の .model。無ければ 3D/ の下の .model。</summary>
	private static string? FindRootModel(ZipArchive zip)
	{
		string? target = FindRelationship(zip, ModelRelType);
		if (target != null && FindEntry(zip, target) != null)
		{
			return NormalizePath(target);
		}
		ZipArchiveEntry? e = FindEntry(zip, "3D/3dmodel.model") ?? zip.Entries.FirstOrDefault((ZipArchiveEntry x) => x.FullName.StartsWith("3D/", StringComparison.OrdinalIgnoreCase) && x.FullName.EndsWith(".model", StringComparison.OrdinalIgnoreCase));
		return e?.FullName;
	}

	private static string? FindRelationship(ZipArchive zip, string type)
	{
		ZipArchiveEntry? rels = FindEntry(zip, "_rels/.rels");
		if (rels == null)
		{
			return null;
		}
		try
		{
			using Stream s = rels.Open();
			using XmlReader xr = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
			while (xr.Read())
			{
				if (xr.NodeType == XmlNodeType.Element && xr.LocalName == "Relationship" && string.Equals(xr.GetAttribute("Type"), type, StringComparison.OrdinalIgnoreCase))
				{
					return xr.GetAttribute("Target");
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private static ModelFile? LoadModelFile(Context ctx, string path)
	{
		string key = NormalizePath(path);
		if (ctx.Files.TryGetValue(key, out ModelFile? cached))
		{
			return cached;
		}
		ZipArchiveEntry? entry = FindEntry(ctx.Zip, key);
		if (entry == null)
		{
			return null;
		}
		ModelFile file = ParseModel(entry, ctx.Source);
		ctx.Files[key] = file;
		return file;
	}

	private static ModelFile ParseModel(ZipArchiveEntry entry, ModelSource source)
	{
		ModelFile file = new ModelFile();
		using Stream s = entry.Open();
		using XmlReader xr = XmlReader.Create(s, SafeXml());
		ObjectDef? current = null;
		int currentId = 0;
		List<float> verts = new List<float>();
		List<int> tris = new List<int>();
		bool inBuild = false;
		int count = 0;
		while (xr.Read())
		{
			if (xr.NodeType == XmlNodeType.EndElement)
			{
				if (xr.LocalName == "object" && current != null)
				{
					file.Objects[currentId] = current;
					current = null;
				}
				else if (xr.LocalName == "mesh" && current != null)
				{
					current.Vertices = verts.ToArray();
					current.Triangles = tris.ToArray();
					verts.Clear();
					tris.Clear();
				}
				else if (xr.LocalName == "build")
				{
					inBuild = false;
				}
				continue;
			}
			if (xr.NodeType != XmlNodeType.Element)
			{
				continue;
			}
			if ((++count & 0xFFFF) == 0)
			{
				source.Cancellation.ThrowIfCancellationRequested();
			}
			switch (xr.LocalName)
			{
			case "vertex":
				if (current != null)
				{
					verts.Add(ParseFloat(xr.GetAttribute("x")));
					verts.Add(ParseFloat(xr.GetAttribute("y")));
					verts.Add(ParseFloat(xr.GetAttribute("z")));
				}
				break;
			case "triangle":
				if (current != null)
				{
					tris.Add(ParseInt(xr.GetAttribute("v1")));
					tris.Add(ParseInt(xr.GetAttribute("v2")));
					tris.Add(ParseInt(xr.GetAttribute("v3")));
				}
				break;
			case "model":
				file.Unit = xr.GetAttribute("unit") ?? "millimeter";
				break;
			case "object":
			{
				currentId = ParseInt(xr.GetAttribute("id"));
				current = new ObjectDef
				{
					Name = xr.GetAttribute("name") ?? "",
					Type = xr.GetAttribute("type") ?? "model"
				};
				if (xr.IsEmptyElement)
				{
					file.Objects[currentId] = current;
					current = null;
				}
				break;
			}
			case "component":
				current?.Components.Add((xr.GetAttribute("path", ProductionNs), ParseInt(xr.GetAttribute("objectid")), ParseTransform(xr.GetAttribute("transform"))));
				break;
			case "build":
				inBuild = !xr.IsEmptyElement;
				break;
			case "item":
				if (inBuild)
				{
					file.Items.Add((xr.GetAttribute("path", ProductionNs), ParseInt(xr.GetAttribute("objectid")), ParseTransform(xr.GetAttribute("transform"))));
				}
				break;
			}
		}
		return file;
	}

	private static float ParseFloat(string? s)
	{
		return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : float.NaN;
	}

	private static int ParseInt(string? s)
	{
		return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) ? i : -1;
	}

	/// <summary>
	/// 3MF に入っているプレビュー画像（Bambu Studio の Metadata/plate_1.png など）。
	/// 3D を描くより速く、スライス済みで形の無いファイルにも使える。無ければ null。
	/// </summary>
	/// <param name="allowMultiPlate">
	/// false なら、プレートが複数あるファイルでは null を返す。plate_1.png は 1 枚目のプレートしか写っておらず
	/// （作者のメモだけのプレートのこともある）、開いたときの全プレートの表示と食い違うため。
	/// </param>
	public static BitmapSource? LoadEmbeddedThumbnail(string path, int size, bool allowMultiPlate = true)
	{
		using FileStream fs = File.OpenRead(path);
		using ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read);
		if (!allowMultiPlate && FindEntry(zip, "Metadata/plate_2.png") != null)
		{
			return null;
		}
		// Bambu Studio の plate_1.png（形のプレビュー）を先に見る。_rels の thumbnail は
		// MakerWorld から落としたファイルだと作者の宣伝写真（カバー画像）のことがあり、形が分からない
		ZipArchiveEntry? entry = FindEntry(zip, "Metadata/plate_1.png");
		if (entry == null)
		{
			string? rel = FindRelationship(zip, ThumbnailRelType);
			if (rel != null)
			{
				entry = FindEntry(zip, rel);
			}
		}
		entry ??= FindEntry(zip, "Metadata/thumbnail.png");
		if (entry == null || entry.Length <= 0 || entry.Length > 32L * 1024 * 1024)
		{
			return null;
		}
		using MemoryStream ms = new MemoryStream();
		using (Stream s = entry.Open())
		{
			s.CopyTo(ms);
		}
		ms.Position = 0;
		BitmapImage bmp = new BitmapImage();
		bmp.BeginInit();
		bmp.CacheOption = BitmapCacheOption.OnLoad;
		bmp.StreamSource = ms;
		bmp.DecodePixelWidth = size;
		bmp.EndInit();
		bmp.Freeze();
		return bmp;
	}
}
