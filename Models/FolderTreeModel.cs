using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using PortableView.Services;

namespace PortableView.Models;

/// <summary>One folder of the folder tree. Shown as one row of a virtualized list.</summary>
public sealed class FolderNode : INotifyPropertyChanged
{
	/// <summary>Width of one indent level (same as the expander column of the old TreeViewItem template).</summary>
	public const double IndentWidth = 17.0;

	private string _name;

	private bool _isExpanded;

	private bool _hasChildren;

	private bool _isBlinking;

	public FolderNode(string path, string name, FolderNode? parent, bool isPlaceholder = false, bool isArchive = false)
	{
		Path = path;
		_name = name;
		Parent = parent;
		Depth = (parent == null) ? 0 : (parent.Depth + 1);
		IsPlaceholder = isPlaceholder;
		IsArchive = isArchive;
		// 圧縮ファイルの行は、中身を取り出した一時フォルダーを開くが、並びは圧縮ファイルの名前で決める
		SortKey = isArchive && parent != null ? System.IO.Path.Combine(parent.Path, name) : path;
	}

	public string Path { get; }

	public FolderNode? Parent { get; }

	public int Depth { get; }

	public bool IsPlaceholder { get; }

	/// <summary>フォルダーのように開いた圧縮ファイル（Path は中身を取り出した一時フォルダー）。</summary>
	public bool IsArchive { get; }

	/// <summary>同じ階層での並び順に使う名前。</summary>
	public string SortKey { get; }

	public string Name
	{
		get => _name;
		internal set
		{
			if (_name != value)
			{
				_name = value;
				OnChanged(nameof(Name));
				OnChanged(nameof(Display));
			}
		}
	}

	public string Display => IsPlaceholder ? "読み込み中…" : ((IsArchive ? "🗜 " : "📁 ") + _name);

	public Thickness IndentMargin => new Thickness(Depth * IndentWidth, 0.0, 0.0, 0.0);

	public bool IsExpanded
	{
		get => _isExpanded;
		internal set
		{
			if (_isExpanded != value)
			{
				_isExpanded = value;
				OnChanged(nameof(IsExpanded));
			}
		}
	}

	/// <summary>True when the expander arrow is shown. False until the background check finds a subfolder.</summary>
	public bool HasChildren
	{
		get => _hasChildren;
		internal set
		{
			if (_hasChildren != value)
			{
				_hasChildren = value;
				OnChanged(nameof(HasChildren));
			}
		}
	}

	public bool IsBlinking
	{
		get => _isBlinking;
		internal set
		{
			if (_isBlinking != value)
			{
				_isBlinking = value;
				OnChanged(nameof(IsBlinking));
			}
		}
	}

	/// <summary>Known subfolders. Null = never listed.</summary>
	internal List<FolderNode>? Children;

	/// <summary>True once the real listing from disk has been applied. False while only the path child is known.</summary>
	internal bool ChildrenComplete;

	internal bool Loading;

	internal FolderNode? PlaceholderRow;

	/// <summary>Shown only because it is on the current path although the listing skips it (hidden/system). Removed once off the path.</summary>
	internal bool IsExtra;

	/// <summary>The subfolder check (arrow) has been queued.</summary>
	internal bool CheckQueued;

	public event PropertyChangedEventHandler? PropertyChanged;

	private void OnChanged(string name)
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
	}

	public override string ToString() => Path;
}

/// <summary>Observable list whose content is replaced in one step (one Reset instead of thousands of Add events).</summary>
public sealed class FolderRowCollection : ObservableCollection<FolderNode>
{
	public void ReplaceAll(List<FolderNode> rows)
	{
		CheckReentrancy();
		Items.Clear();
		foreach (FolderNode row in rows)
		{
			Items.Add(row);
		}
		OnPropertyChanged(new PropertyChangedEventArgs("Count"));
		OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
		OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
	}
}

/// <summary>
/// Folder tree data. Rows holds only the rows that are currently visible (expanded parents);
/// the list control virtualizes them, so only the rows on screen get UI elements.
/// Folder listing and subfolder checks run on a background thread; results are applied on the UI thread.
/// </summary>
public sealed class FolderTreeModel
{
	private static readonly char Sep = System.IO.Path.DirectorySeparatorChar;

	private readonly Dispatcher _ui;

	private readonly List<FolderNode> _roots = new List<FolderNode>();

	private readonly object _queueLock = new object();

	/// <summary>
	/// Pending disk work of one drive or network share, done by its own worker. A slow location
	/// (network share, sleeping disk) then only delays folders inside it, not the other drives;
	/// within one drive the work stays one at a time, so a hard disk is not read from two places at once.
	/// </summary>
	private sealed class LocationQueue
	{
		// Listing requests: last in, first out. The deepest folder of a path and the folder the user just opened go first.
		public readonly List<FolderNode> List = new List<FolderNode>();

		// Subfolder checks for listed children: done after all pending listings.
		public readonly Queue<List<FolderNode>> Check = new Queue<List<FolderNode>>();

		public bool Running;
	}

	// Keyed by the root path (drive or \\server\share). Guarded by _queueLock.
	private readonly Dictionary<string, LocationQueue> _queues = new Dictionary<string, LocationQueue>(StringComparer.OrdinalIgnoreCase);

	private bool _drivesRequested;

	private readonly List<FolderNode> _extras = new List<FolderNode>();

	public FolderTreeModel(Dispatcher ui)
	{
		_ui = ui;
	}

	public FolderRowCollection Rows { get; } = new FolderRowCollection();

	/// <summary>Raised just before Rows is replaced (the window records its scroll anchor).</summary>
	public event Action? RowsChanging;

	/// <summary>Raised just after Rows is replaced (the window restores scroll and the current-folder mark).</summary>
	public event Action? RowsChanged;

	/// <summary>Starts listing the drives in the background (once).</summary>
	public void RequestDrives()
	{
		if (_drivesRequested)
		{
			return;
		}
		_drivesRequested = true;
		Task.Run(delegate
		{
			List<(string root, string name, bool hasSub)> drives = new List<(string, string, bool)>();
			try
			{
				foreach (DriveInfo d in DriveInfo.GetDrives())
				{
					bool ready;
					try
					{
						ready = d.IsReady;
					}
					catch
					{
						ready = false;
					}
					if (ready)
					{
						string root = d.RootDirectory.FullName;
						drives.Add((root, d.Name.TrimEnd('\\'), HasSubDirectories(root)));
					}
				}
			}
			catch
			{
			}
			Post(delegate
			{
				MergeDrives(drives);
			});
		});
	}

	private void MergeDrives(List<(string root, string name, bool hasSub)> drives)
	{
		foreach (var (root, name, hasSub) in drives)
		{
			FolderNode? node = FindRoot(root);
			if (node == null)
			{
				node = new FolderNode(root, name, null);
				_roots.Add(node);
			}
			if (!node.ChildrenComplete && (node.Children == null || node.Children.Count == 0))
			{
				node.HasChildren = hasSub;
			}
		}
		_roots.Sort((FolderNode a, FolderNode b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
		RebuildRows();
	}

	private FolderNode? FindRoot(string root)
	{
		string key = root.TrimEnd(Sep);
		return _roots.FirstOrDefault((FolderNode r) => string.Equals(r.Path.TrimEnd(Sep), key, StringComparison.OrdinalIgnoreCase));
	}

	private FolderNode GetOrAddRoot(string root)
	{
		FolderNode? node = FindRoot(root);
		if (node != null)
		{
			return node;
		}
		node = new FolderNode(root, root.TrimEnd(Sep), null);
		node.HasChildren = true;
		if (root.StartsWith(@"\\", StringComparison.Ordinal))
		{
			// A network location (\\server\share) is not a drive: shown only while the current folder is in it.
			MarkExtra(node);
		}
		_roots.Add(node);
		_roots.Sort((FolderNode a, FolderNode b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
		return node;
	}

	private static bool SplitPath(string folder, out string root, out string[] segments)
	{
		root = "";
		segments = Array.Empty<string>();
		if (string.IsNullOrEmpty(folder))
		{
			return false;
		}
		try
		{
			string full = System.IO.Path.GetFullPath(folder).TrimEnd(Sep);
			string? r = System.IO.Path.GetPathRoot(full);
			if (string.IsNullOrEmpty(r))
			{
				return false;
			}
			root = r;
			string rest = (full.Length > r.TrimEnd(Sep).Length) ? full.Substring(r.TrimEnd(Sep).Length).Trim(Sep) : "";
			segments = (rest.Length > 0) ? rest.Split(Sep) : Array.Empty<string>();
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static FolderNode? FindChild(FolderNode parent, string name)
	{
		return parent.Children?.FirstOrDefault((FolderNode c) => !c.IsArchive && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>
	/// Makes the rows from the drive down to <paramref name="folder"/> exist and expands its ancestors
	/// (the folder itself is not expanded). Only the path is added now; the other folders of each level
	/// are listed in the background and added later.
	/// </summary>
	public FolderNode? EnsurePath(string folder, IReadOnlyList<ArchiveMount>? mounts = null)
	{
		mounts ??= Array.Empty<ArchiveMount>();
		// 圧縮ファイルの中なら、ドライブから圧縮ファイルのあるフォルダーまでは本物の場所、その先は圧縮ファイルの行と中のフォルダー
		string start = (mounts.Count > 0) ? (System.IO.Path.GetDirectoryName(mounts[0].ArchivePath) ?? "") : folder;
		if (!SplitPath(start, out string root, out string[] segments))
		{
			return null;
		}
		// Rows are rebuilt only when something changed: this runs on every file switch.
		bool changed = PruneExtrasCore(KeepPaths(folder, mounts));
		int rootCount = _roots.Count;
		FolderNode node = GetOrAddRoot(root);
		changed |= _roots.Count != rootCount;
		node = Descend(node, segments, ref changed);
		for (int i = 0; i < mounts.Count; i++)
		{
			ArchiveMount m = mounts[i];
			FolderNode? arch = FindArchiveChild(node, m);
			if (arch == null)
			{
				arch = new FolderNode(m.TempRoot, System.IO.Path.GetFileName(m.ArchivePath), node, isPlaceholder: false, isArchive: true);
				// 開いている間だけ出す（離れたら消す）
				MarkExtra(arch);
				node.Children ??= new List<FolderNode>();
				InsertSorted(node.Children, arch);
				changed = true;
			}
			ExpandOnPath(node, ref changed);
			node = arch;
			string target = (i + 1 < mounts.Count) ? (System.IO.Path.GetDirectoryName(mounts[i + 1].ArchivePath) ?? "") : folder;
			node = Descend(node, RelativeSegments(m.TempRoot, target), ref changed);
		}
		if (node.Children == null && !node.HasChildren && !node.CheckQueued)
		{
			// The folder itself: find out whether it gets an arrow.
			node.CheckQueued = true;
			EnqueueCheck(new List<FolderNode> { node });
		}
		if (changed)
		{
			RebuildRows();
		}
		return node;
	}

	// Adds the path below node (only the path), expanding each folder on the way.
	private FolderNode Descend(FolderNode node, string[] segments, ref bool changed)
	{
		foreach (string seg in segments)
		{
			FolderNode? child = FindChild(node, seg);
			if (child == null)
			{
				// Not listed yet (or hidden): add just this one, keeping the list sorted.
				child = new FolderNode(System.IO.Path.Combine(node.Path, seg), seg, node);
				if (node.ChildrenComplete && IsHiddenOrSystem(child.Path))
				{
					MarkExtra(child);
				}
				node.Children ??= new List<FolderNode>();
				InsertSorted(node.Children, child);
				changed = true;
			}
			ExpandOnPath(node, ref changed);
			node = child;
		}
		return node;
	}

	private void ExpandOnPath(FolderNode node, ref bool changed)
	{
		node.HasChildren = true;
		if (!node.IsExpanded)
		{
			node.IsExpanded = true;
			changed = true;
		}
		RequestList(node);
	}

	private static FolderNode? FindArchiveChild(FolderNode parent, ArchiveMount m)
	{
		string key = m.TempRoot.TrimEnd(Sep);
		return parent.Children?.FirstOrDefault((FolderNode c) => c.IsArchive && string.Equals(c.Path.TrimEnd(Sep), key, StringComparison.OrdinalIgnoreCase));
	}

	// Folder names from root down to target (empty when target is root or not inside it).
	private static string[] RelativeSegments(string root, string target)
	{
		try
		{
			string r = System.IO.Path.GetFullPath(root).TrimEnd(Sep);
			string t = System.IO.Path.GetFullPath(target).TrimEnd(Sep);
			if (t.StartsWith(r + Sep, StringComparison.OrdinalIgnoreCase))
			{
				return t.Substring(r.Length + 1).Split(Sep, StringSplitOptions.RemoveEmptyEntries);
			}
		}
		catch
		{
		}
		return Array.Empty<string>();
	}

	// The places that keep their extra rows: the current folder and each opened archive (it sits in the folder above).
	private static List<string> KeepPaths(string folder, IReadOnlyList<ArchiveMount>? mounts)
	{
		List<string> list = new List<string> { folder };
		if (mounts != null)
		{
			list.AddRange(mounts.Select((ArchiveMount m) => m.ArchivePath));
		}
		return list;
	}

	/// <summary>
	/// 「開いたフォルダーまで自動で展開」を切っているとき用: 開いている圧縮ファイルの行を、そのある場所が
	/// ツリーで開いて見えているときだけ足す（ほかのフォルダーは開かない）。
	/// </summary>
	public void EnsureArchiveRows(string folder, IReadOnlyList<ArchiveMount>? mounts)
	{
		if (mounts == null || mounts.Count == 0)
		{
			return;
		}
		if (!SplitPath(System.IO.Path.GetDirectoryName(mounts[0].ArchivePath) ?? "", out string root, out string[] segments))
		{
			return;
		}
		FolderNode? node = FindRoot(root);
		foreach (string seg in segments)
		{
			if (node == null)
			{
				return;
			}
			node = FindChild(node, seg);
		}
		bool changed = false;
		for (int i = 0; i < mounts.Count && node != null; i++)
		{
			if (!node.IsExpanded || !IsShown(node))
			{
				break;
			}
			ArchiveMount m = mounts[i];
			FolderNode? arch = FindArchiveChild(node, m);
			if (arch == null)
			{
				arch = new FolderNode(m.TempRoot, System.IO.Path.GetFileName(m.ArchivePath), node, isPlaceholder: false, isArchive: true);
				MarkExtra(arch);
				node.Children ??= new List<FolderNode>();
				InsertSorted(node.Children, arch);
				// 中にフォルダーがあれば ▶ を出す
				arch.CheckQueued = true;
				EnqueueCheck(new List<FolderNode> { arch });
				changed = true;
			}
			node = arch;
			if (i + 1 < mounts.Count)
			{
				foreach (string seg in RelativeSegments(m.TempRoot, System.IO.Path.GetDirectoryName(mounts[i + 1].ArchivePath) ?? ""))
				{
					node = (node == null) ? null : FindChild(node, seg);
				}
			}
		}
		if (changed)
		{
			RebuildRows();
		}
	}

	// The row is on screen: every folder above it is expanded.
	private static bool IsShown(FolderNode node)
	{
		for (FolderNode? p = node.Parent; p != null; p = p.Parent)
		{
			if (!p.IsExpanded)
			{
				return false;
			}
		}
		return true;
	}

	/// <summary>Removes hidden/system folders that were shown only for an earlier path.</summary>
	public void PruneExtras(string currentFolder, IReadOnlyList<ArchiveMount>? mounts = null)
	{
		if (PruneExtrasCore(KeepPaths(currentFolder, mounts)))
		{
			RebuildRows();
		}
	}

	private bool PruneExtrasCore(List<string> currentPaths)
	{
		if (_extras.Count == 0)
		{
			return false;
		}
		List<string> curs = new List<string>();
		foreach (string c in currentPaths)
		{
			try
			{
				if (!string.IsNullOrEmpty(c))
				{
					curs.Add(System.IO.Path.GetFullPath(c).TrimEnd(Sep));
				}
			}
			catch
			{
			}
		}
		bool removed = false;
		for (int i = _extras.Count - 1; i >= 0; i--)
		{
			FolderNode e = _extras[i];
			string p = e.Path.TrimEnd(Sep);
			bool onPath = curs.Any((string cur) => cur.Equals(p, StringComparison.OrdinalIgnoreCase) || cur.StartsWith(p + Sep, StringComparison.OrdinalIgnoreCase));
			if (!onPath)
			{
				FolderNode? parent = e.Parent;
				if (parent == null)
				{
					_roots.Remove(e);
				}
				parent?.Children?.Remove(e);
				if (parent != null && parent.ChildrenComplete && parent.Children != null && parent.Children.Count == 0)
				{
					// It was the only subfolder shown: no arrow any more.
					parent.HasChildren = false;
					parent.IsExpanded = false;
				}
				_extras.RemoveAt(i);
				removed = true;
			}
		}
		if (removed)
		{
			// Extras inside a removed extra are gone with it.
			_extras.RemoveAll((FolderNode x) => !IsAttached(x));
		}
		return removed;
	}

	private bool IsAttached(FolderNode node)
	{
		for (FolderNode n = node; ; n = n.Parent)
		{
			if (n.Parent == null)
			{
				return _roots.Contains(n);
			}
			if (n.Parent.Children == null || !n.Parent.Children.Contains(n))
			{
				return false;
			}
		}
	}

	private void MarkExtra(FolderNode node)
	{
		if (!node.IsExtra)
		{
			node.IsExtra = true;
			_extras.Add(node);
		}
	}

	private static bool IsHiddenOrSystem(string path)
	{
		try
		{
			return (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0;
		}
		catch
		{
			return false;
		}
	}

	/// <summary>The deepest already-known folder on the path, and whether it is the folder itself.</summary>
	public (FolderNode? node, bool exact) FindDeepest(string folder, IReadOnlyList<ArchiveMount>? mounts = null)
	{
		mounts ??= Array.Empty<ArchiveMount>();
		string start = (mounts.Count > 0) ? (System.IO.Path.GetDirectoryName(mounts[0].ArchivePath) ?? "") : folder;
		if (!SplitPath(start, out string root, out string[] segments))
		{
			return (null, false);
		}
		FolderNode? node = FindRoot(root);
		if (node == null)
		{
			return (null, false);
		}
		foreach (string seg in segments)
		{
			FolderNode? child = FindChild(node, seg);
			if (child == null)
			{
				return (node, false);
			}
			node = child;
		}
		for (int i = 0; i < mounts.Count; i++)
		{
			FolderNode? arch = FindArchiveChild(node, mounts[i]);
			if (arch == null)
			{
				return (node, false);
			}
			node = arch;
			string target = (i + 1 < mounts.Count) ? (System.IO.Path.GetDirectoryName(mounts[i + 1].ArchivePath) ?? "") : folder;
			foreach (string seg in RelativeSegments(mounts[i].TempRoot, target))
			{
				FolderNode? child = FindChild(node, seg);
				if (child == null)
				{
					return (node, false);
				}
				node = child;
			}
		}
		return (node, true);
	}

	public static FolderNode? OutermostCollapsedAncestor(FolderNode node)
	{
		FolderNode? result = null;
		for (FolderNode? p = node.Parent; p != null; p = p.Parent)
		{
			if (!p.IsExpanded)
			{
				result = p;
			}
		}
		return result;
	}

	public void Toggle(FolderNode node)
	{
		if (node.IsExpanded)
		{
			Collapse(node);
		}
		else
		{
			Expand(node);
		}
	}

	public void Expand(FolderNode node)
	{
		if (node.IsPlaceholder || node.IsExpanded)
		{
			return;
		}
		if (node.ChildrenComplete && (node.Children == null || node.Children.Count == 0))
		{
			return;
		}
		node.IsExpanded = true;
		RequestList(node);
		RebuildRows();
	}

	public void Collapse(FolderNode node)
	{
		if (node.IsPlaceholder || !node.IsExpanded)
		{
			return;
		}
		node.IsExpanded = false;
		RebuildRows();
	}

	private static void InsertSorted(List<FolderNode> list, FolderNode node)
	{
		int i = 0;
		while (i < list.Count && PortableView.Services.ArchiveService.Natural.Compare(list[i].SortKey, node.SortKey) < 0)
		{
			i++;
		}
		list.Insert(i, node);
	}

	private void RebuildRows()
	{
		List<FolderNode> rows = new List<FolderNode>();
		AddVisible(rows, _roots);
		RowsChanging?.Invoke();
		Rows.ReplaceAll(rows);
		RowsChanged?.Invoke();
	}

	private static void AddVisible(List<FolderNode> rows, List<FolderNode> nodes)
	{
		foreach (FolderNode node in nodes)
		{
			rows.Add(node);
			if (!node.IsExpanded)
			{
				continue;
			}
			if (node.Children != null && node.Children.Count > 0)
			{
				AddVisible(rows, node.Children);
			}
			else if (node.Loading)
			{
				node.PlaceholderRow ??= new FolderNode(node.Path, "", node, isPlaceholder: true);
				rows.Add(node.PlaceholderRow);
			}
		}
	}

	private void RequestList(FolderNode node)
	{
		if (node.ChildrenComplete || node.Loading)
		{
			return;
		}
		node.Loading = true;
		lock (_queueLock)
		{
			LocationQueue q = QueueOf(node);
			q.List.Add(node);
			StartWorker(q);
		}
	}

	private void EnqueueCheck(List<FolderNode> nodes)
	{
		lock (_queueLock)
		{
			LocationQueue q = QueueOf(nodes[0]);
			q.Check.Enqueue(nodes);
			StartWorker(q);
		}
	}

	// Called with _queueLock held.
	private LocationQueue QueueOf(FolderNode node)
	{
		FolderNode root = node;
		while (root.Parent != null)
		{
			root = root.Parent;
		}
		string key = root.Path.TrimEnd(Sep);
		if (!_queues.TryGetValue(key, out LocationQueue? q))
		{
			q = new LocationQueue();
			_queues[key] = q;
		}
		return q;
	}

	// Called with _queueLock held.
	private void StartWorker(LocationQueue q)
	{
		if (q.Running)
		{
			return;
		}
		q.Running = true;
		Task.Run(delegate
		{
			Worker(q);
		});
	}

	private void Worker(LocationQueue q)
	{
		while (true)
		{
			FolderNode? listNode = null;
			List<FolderNode>? checkList = null;
			lock (_queueLock)
			{
				if (q.List.Count > 0)
				{
					listNode = q.List[q.List.Count - 1];
					q.List.RemoveAt(q.List.Count - 1);
				}
				else if (q.Check.Count > 0)
				{
					checkList = q.Check.Dequeue();
				}
				else
				{
					q.Running = false;
					return;
				}
			}
			if (listNode != null)
			{
				List<FolderNode> listed = ListChildren(listNode);
				Post(delegate
				{
					ApplyChildren(listNode, listed);
				});
			}
			else if (checkList != null)
			{
				CheckChildren(q, checkList);
			}
		}
	}

	private static List<FolderNode> ListChildren(FolderNode parent)
	{
		List<FolderNode> list = new List<FolderNode>();
		try
		{
			foreach (DirectoryInfo d in new DirectoryInfo(parent.Path).EnumerateDirectories())
			{
				try
				{
					if ((d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
					{
						continue;
					}
				}
				catch
				{
					continue;
				}
				list.Add(new FolderNode(d.FullName, d.Name, parent));
			}
		}
		catch
		{
		}
		// エクスプローラーと同じ並び（フォルダー2 がフォルダー10 より前）
		list.Sort((FolderNode a, FolderNode b) => PortableView.Services.ArchiveService.Natural.Compare(a.Path, b.Path));
		return list;
	}

	// Checks in small batches so the arrows appear progressively and listing requests are not held up long.
	private void CheckChildren(LocationQueue q, List<FolderNode> nodes)
	{
		const int batch = 64;
		for (int start = 0; start < nodes.Count; start += batch)
		{
			int end = Math.Min(nodes.Count, start + batch);
			bool[] results = new bool[end - start];
			for (int i = start; i < end; i++)
			{
				results[i - start] = HasSubDirectories(nodes[i].Path);
			}
			int s = start;
			Post(delegate
			{
				for (int j = 0; j < results.Length; j++)
				{
					FolderNode n = nodes[s + j];
					if (n.Children == null)
					{
						n.HasChildren = results[j];
					}
				}
			});
			lock (_queueLock)
			{
				if (q.List.Count > 0)
				{
					// A folder of this drive was opened meanwhile: list it first, finish these checks afterwards.
					List<FolderNode> rest = nodes.GetRange(end, nodes.Count - end);
					if (rest.Count > 0)
					{
						List<FolderNode>[] old = q.Check.ToArray();
						q.Check.Clear();
						q.Check.Enqueue(rest);
						foreach (List<FolderNode> l in old)
						{
							q.Check.Enqueue(l);
						}
					}
					return;
				}
			}
		}
	}

	private void ApplyChildren(FolderNode parent, List<FolderNode> listed)
	{
		// Keep the node objects already shown (the path), so their expanded state and selection survive.
		List<FolderNode> merged = new List<FolderNode>(listed.Count);
		List<FolderNode> existing = parent.Children ?? new List<FolderNode>();
		foreach (FolderNode n in listed)
		{
			FolderNode? old = existing.FirstOrDefault((FolderNode e) => !e.IsArchive && string.Equals(e.Name, n.Name, StringComparison.OrdinalIgnoreCase));
			if (old != null)
			{
				old.Name = n.Name;
				merged.Add(old);
			}
			else
			{
				merged.Add(n);
			}
		}
		// Folders on the shown path that the listing skipped (hidden) stay, so the file's location remains visible.
		foreach (FolderNode e in existing)
		{
			if (!merged.Contains(e))
			{
				MarkExtra(e);
				InsertSorted(merged, e);
			}
		}
		parent.Children = merged;
		parent.ChildrenComplete = true;
		parent.Loading = false;
		parent.PlaceholderRow = null;
		parent.HasChildren = merged.Count > 0;
		if (merged.Count == 0)
		{
			parent.IsExpanded = false;
		}
		// Check which of them have subfolders (for the arrow). A copy, because the worker reads it on its own thread.
		List<FolderNode> toCheck = merged.Where((FolderNode n) => n.Children == null && !n.CheckQueued).ToList();
		foreach (FolderNode n in toCheck)
		{
			n.CheckQueued = true;
		}
		if (toCheck.Count > 0)
		{
			EnqueueCheck(toCheck);
		}
		RebuildRows();
	}

	private static bool HasSubDirectories(string path)
	{
		try
		{
			return Directory.EnumerateDirectories(path).Any();
		}
		catch
		{
			return false;
		}
	}

	private void Post(Action action)
	{
		_ui.BeginInvoke(action, DispatcherPriority.Background);
	}
}
