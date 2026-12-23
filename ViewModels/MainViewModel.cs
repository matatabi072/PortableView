using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using PortableView.Models;
using PortableView.Services;
using PortableView.Services.Model3D;
using PortableView.Views;

namespace PortableView.ViewModels;

public partial class MainViewModel : INotifyPropertyChanged
{
	private readonly ImageLoaderService _loader = new ImageLoaderService();

	private readonly ExifService _exifService = new ExifService();

	private readonly PluginManager _pluginManager = new PluginManager();

	private readonly ConversionService _conversionService = new ConversionService();

	private readonly DispatcherTimer _slideShowTimer = new DispatcherTimer();

	private CancellationTokenSource? _thumbCts;

	private FileItem? _selectedFile;

	private BitmapSource? _currentBitmap;

	private BitmapSource? _currentBitmap2;

	private bool _isSpreadMode;

	private bool _isRightBinding;

	private string? _currentSvgPath;

	private List<string>? _archiveEntries;

	private bool _isBitmapMode = true;

	private bool _isSvgMode;

	private bool _isArchiveMode;

	private bool _isMediaMode;

	private bool _isAudioOnly;

	private string? _currentMediaPath;

	private double _mediaVolume = 0.8;

	private int _pdfCurrentPage;

	private string _pdfPageInput = "1";

	private bool _isPdfMode;

	private bool _isPagedMode;

	private List<string>? _archivePages;

	private string _archivePath = "";

	private int _pdfTotalPages;

	private double _zoom = 1.0;

	private string _currentFolder = "";

	/// <summary>フォルダーのように開いている圧縮ファイル（外側から順）。今のフォルダーを含むものだけが残る。</summary>
	private readonly List<ArchiveMount> _mounts = new List<ArchiveMount>();

	private CancellationTokenSource? _extractCts;

	private FileItem? _extractingItem;

	private string _statusText = "準備完了";

	private string? _noticeText;

	private DispatcherTimer? _noticeTimer;

	// 大きい方のファイルを開いたため、同名ファイルの省略を一時的にやめているか
	private bool _showingAllForSelected;

	private bool _isSlideShowRunning;

	private int _slideShowInterval = 3000;

	private bool _exifPanelVisible;

	private bool _adjustPanelVisible;

	private double _adjustBrightness;

	private double _adjustContrast;

	private double _adjustAngle;

	private readonly DispatcherTimer _adjustTimer = new DispatcherTimer
	{
		Interval = TimeSpan.FromMilliseconds(40.0)
	};

	private bool _adjustRunning;

	private bool _adjustDirty;

	private BitmapSource? _adjustedSource;

	private BitmapSource? _adjustedResult;

	private BitmapSource? _adjustedSource2;

	private BitmapSource? _adjustedResult2;

	private bool _leftPanelVisible = true;

	private bool _isFolderMode = true;

	private string _exifTitle = "";

	private string _exifAuthor = "";

	private string _exifKeywords = "";

	private string _exifComment = "";

	private string _exifCopyright = "";

	private string _exifDateTaken = "";

	private bool _canEditExif;

	private bool _expandTreeToFolder = true;

	private bool _hideDuplicateNames = true;

	private string _wheelAction = "Zoom";

	private string _xButtonAction = "File";

	private string _doubleClickAction = "ZoomToggle";

	private string _wheelShiftAction = "File";

	private string _middleClickAction = "None";

	private string _viewerBackground = "Theme";

	private string _startupZoom = "Fit";

	private int _pdfRenderWidth = 1400;

	private int _thumbnailSize = 120;

	private readonly DispatcherTimer _pageSlideTimer = new DispatcherTimer();

	private bool _isPageSlideShowRunning;

	private int _fileLoadSeq;

	private readonly HashSet<string> _promptedPlugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private int _pdfLoadSeq;

	private ExifEditFields _loadedExif = new ExifEditFields();

	public ObservableCollection<FileItem> Thumbnails { get; } = new ObservableCollection<FileItem>();

	public ObservableCollection<ExifEntry> ExifEntries { get; } = new ObservableCollection<ExifEntry>();

	public ObservableCollection<string> Favorites { get; } = new ObservableCollection<string>();

	public bool IsCurrentFolderFavorite
	{
		get
		{
			if (!string.IsNullOrEmpty(CurrentFolder))
			{
				return Favorites.Any((string f) => string.Equals(f, CurrentFolder, StringComparison.OrdinalIgnoreCase));
			}
			return false;
		}
	}

	public FileItem? SelectedFile
	{
		get
		{
			return _selectedFile;
		}
		set
		{
			if (_selectedFile != value)
			{
				if (!ConfirmExifDiscard())
				{
					OnChanged("SelectedFile");
					return;
				}
				_selectedFile = value;
				if (_extractingItem != null && _extractingItem != value)
				{
					// 展開中に別のファイルへ移ったら、あとから圧縮ファイルの中へ飛ばないよう取りやめる
					_extractCts?.Cancel();
					StatusText = "展開を取りやめました";
				}
				OnChanged("SelectedFile");
				ResetAdjustments();
				LoadFileAsync(value);
			}
		}
	}

	public BitmapSource? CurrentBitmap
	{
		get
		{
			return _currentBitmap;
		}
		set
		{
			_currentBitmap = value;
			OnChanged("CurrentBitmap");
			OnChanged("LeftBitmap");
			OnChanged("RightBitmap");
			ScheduleAdjust();
		}
	}

	public BitmapSource? CurrentBitmap2
	{
		get
		{
			return _currentBitmap2;
		}
		set
		{
			_currentBitmap2 = value;
			OnChanged("CurrentBitmap2");
			OnChanged("LeftBitmap");
			OnChanged("RightBitmap");
			ScheduleAdjust();
		}
	}

	public bool IsSpreadMode
	{
		get
		{
			return _isSpreadMode;
		}
		set
		{
			if (_isSpreadMode != value)
			{
				_isSpreadMode = value;
				OnChanged("IsSpreadMode");
				OnChanged("LeftBitmap");
				OnChanged("RightBitmap");
				if (SelectedFile != null)
				{
					LoadFileAsync(SelectedFile);
				}
			}
		}
	}

	public bool IsRightBinding
	{
		get
		{
			return _isRightBinding;
		}
		set
		{
			_isRightBinding = value;
			OnChanged("IsRightBinding");
			OnChanged("LeftBitmap");
			OnChanged("RightBitmap");
		}
	}

	public BitmapSource? LeftBitmap
	{
		get
		{
			if (!IsSpreadMode || CurrentBitmap2 == null || !IsRightBinding)
			{
				return CurrentBitmap;
			}
			return CurrentBitmap2;
		}
	}

	public BitmapSource? RightBitmap
	{
		get
		{
			if (IsSpreadMode && CurrentBitmap2 != null)
			{
				if (!IsRightBinding)
				{
					return CurrentBitmap2;
				}
				return CurrentBitmap;
			}
			return null;
		}
	}

	public BitmapSource? DisplayLeftBitmap => ToDisplayBitmap(LeftBitmap);

	public BitmapSource? DisplayRightBitmap => ToDisplayBitmap(RightBitmap);

	public string? CurrentSvgPath
	{
		get
		{
			return _currentSvgPath;
		}
		set
		{
			_currentSvgPath = value;
			OnChanged("CurrentSvgPath");
		}
	}

	/// <summary>中身の一覧に表示できるファイルがある（「Enter で開く」の案内を出す）。壊れている・表示できる物が無いときは出さない。</summary>
	private string? _openArchiveKeyText = "Enter";

	/// <summary>「中をフォルダーのように開く」に割り当てたキーの表示名（割り当てが無ければ null）。キー設定から渡される。</summary>
	public string? OpenArchiveKeyText
	{
		get
		{
			return _openArchiveKeyText;
		}
		set
		{
			_openArchiveKeyText = value;
			OnChanged("OpenArchiveKeyText");
			OnChanged("ArchiveOpenHint");
		}
	}

	/// <summary>圧縮ファイルの中を開く方法の案内（キーの割り当てが無ければダブルクリックだけ）。</summary>
	public string ArchiveOpenHint => (_openArchiveKeyText != null) ? (_openArchiveKeyText + " キーかダブルクリックで、中をフォルダーのように開きます") : "ダブルクリックで、中をフォルダーのように開きます";

	public bool ArchiveCanOpen => _archiveEntries != null && _archiveEntries.Any((string e) => !e.StartsWith("⚠") && !e.EndsWith("\\") && ImageLoaderService.IsSupported(Path.GetExtension(e)));

	public List<string>? ArchiveEntries
	{
		get
		{
			return _archiveEntries;
		}
		set
		{
			_archiveEntries = value;
			OnChanged("ArchiveEntries");
			OnChanged("ArchiveCanOpen");
		}
	}

	public bool IsBitmapMode
	{
		get
		{
			return _isBitmapMode;
		}
		set
		{
			_isBitmapMode = value;
			OnChanged("IsBitmapMode");
			OnChanged("CanRotate");
		}
	}

	public bool IsSvgMode
	{
		get
		{
			return _isSvgMode;
		}
		set
		{
			_isSvgMode = value;
			OnChanged("IsSvgMode");
			OnChanged("CanRotate");
		}
	}

	public bool IsArchiveMode
	{
		get
		{
			return _isArchiveMode;
		}
		set
		{
			_isArchiveMode = value;
			OnChanged("IsArchiveMode");
		}
	}

	public bool IsMediaMode
	{
		get
		{
			return _isMediaMode;
		}
		set
		{
			_isMediaMode = value;
			OnChanged("IsMediaMode");
		}
	}

	public bool IsAudioOnly
	{
		get
		{
			return _isAudioOnly;
		}
		set
		{
			_isAudioOnly = value;
			OnChanged("IsAudioOnly");
		}
	}

	public string? CurrentMediaPath
	{
		get
		{
			return _currentMediaPath;
		}
		set
		{
			_currentMediaPath = value;
			OnChanged("CurrentMediaPath");
		}
	}

	public double MediaVolume
	{
		get
		{
			return _mediaVolume;
		}
		set
		{
			_mediaVolume = value;
			OnChanged("MediaVolume");
		}
	}

	public int PdfCurrentPage
	{
		get
		{
			return _pdfCurrentPage;
		}
		set
		{
			_pdfCurrentPage = ((PdfTotalPages > 0) ? Math.Clamp(value, 0, PdfTotalPages - 1) : Math.Max(0, value));
			_pdfPageInput = (_pdfCurrentPage + 1).ToString();
			OnChanged("PdfCurrentPage");
			OnChanged("PdfPageDisplay");
			OnChanged("PdfPageInput");
			LoadPdfPageAsync();
		}
	}

	public string PdfPageInput
	{
		get
		{
			return _pdfPageInput;
		}
		set
		{
			_pdfPageInput = value;
			OnChanged("PdfPageInput");
		}
	}

	public bool IsPdfMode
	{
		get
		{
			return _isPdfMode;
		}
		set
		{
			_isPdfMode = value;
			OnChanged("IsPdfMode");
		}
	}

	public bool IsPagedMode
	{
		get
		{
			return _isPagedMode;
		}
		set
		{
			_isPagedMode = value;
			OnChanged("IsPagedMode");
		}
	}

	public int PdfTotalPages
	{
		get
		{
			return _pdfTotalPages;
		}
		set
		{
			_pdfTotalPages = value;
			OnChanged("PdfTotalPages");
			OnChanged("PdfPageDisplay");
		}
	}

	public string PdfPageDisplay
	{
		get
		{
			if (PdfTotalPages <= 0)
			{
				return "";
			}
			return $"{PdfCurrentPage + 1} / {PdfTotalPages}";
		}
	}

	public double Zoom
	{
		get
		{
			return _zoom;
		}
		set
		{
			_zoom = Math.Clamp(value, 0.05, 10.0);
			OnChanged("Zoom");
			OnChanged("ZoomPercent");
		}
	}

	public string ZoomPercent => $"{Zoom * 100.0:F0}%";

	public string CurrentFolder
	{
		get
		{
			return _currentFolder;
		}
		set
		{
			_currentFolder = value;
			OnChanged("CurrentFolder");
			OnChanged("DisplayFolder");
		}
	}

	/// <summary>画面に出す今の場所。圧縮ファイルの中なら「〇〇.zip\中のフォルダー」の形（一時フォルダーの場所は見せない）。</summary>
	public string DisplayFolder => ToDisplayPath(CurrentFolder);

	/// <summary>圧縮ファイルの中を開いているか。</summary>
	public bool IsInArchive => _mounts.Count > 0;

	/// <summary>開いている圧縮ファイル（外側から順）。フォルダー一覧が、圧縮ファイルの行を出すのに使う。</summary>
	public IReadOnlyList<ArchiveMount> ArchiveMounts => _mounts.ToList();

	private static bool IsUnder(string path, string root)
	{
		try
		{
			string p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
			string r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
			return p.Equals(r, StringComparison.OrdinalIgnoreCase) || p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	private static bool SamePath(string a, string b)
	{
		try
		{
			return string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	/// <summary>一時フォルダーの中の場所を、圧縮ファイルの場所に置き換えた表示用の文字列にする。</summary>
	public string ToDisplayPath(string path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return path;
		}
		for (int i = _mounts.Count - 1; i >= 0; i--)
		{
			ArchiveMount m = _mounts[i];
			if (IsUnder(path, m.TempRoot))
			{
				string rel = Path.GetRelativePath(m.TempRoot, path);
				string archive = ToDisplayPath(m.ArchivePath);
				return (rel == ".") ? archive : Path.Combine(archive, rel);
			}
		}
		return path;
	}

	/// <summary>
	/// 終了時に記録する場所。圧縮ファイルの中なら、一時フォルダーではなく一番外側の圧縮ファイルとそのフォルダー。
	/// </summary>
	public (string Folder, string File) GetLocationForSettings()
	{
		if (_mounts.Count > 0)
		{
			string archive = _mounts[0].ArchivePath;
			return (Path.GetDirectoryName(archive) ?? "", archive);
		}
		return (CurrentFolder, SelectedFile?.FullPath ?? "");
	}

	/// <summary>今のフォルダーを含まなくなった圧縮ファイルを閉じ、一時フォルダーを消す。</summary>
	private void PruneMounts(string folder)
	{
		bool changed = false;
		while (_mounts.Count > 0 && !IsUnder(folder, _mounts[_mounts.Count - 1].TempRoot))
		{
			ArchiveMount m = _mounts[_mounts.Count - 1];
			_mounts.RemoveAt(_mounts.Count - 1);
			// 再生中の動画などがまだ開いていることがあるので、少し待って何度か試す
			ArchiveFolderService.DeleteLater(m.TempRoot);
			changed = true;
		}
		if (changed)
		{
			OnChanged("IsInArchive");
			OnChanged("DisplayFolder");
		}
	}

	/// <summary>終了時: 開いている圧縮ファイルの一時フォルダーをすべて消す（消せなかったものは次の起動時に消す）。</summary>
	public void CloseAllArchives()
	{
		_extractCts?.Cancel();
		foreach (ArchiveMount m in _mounts)
		{
			ArchiveFolderService.Delete(m.TempRoot);
		}
		_mounts.Clear();
	}

	/// <summary>圧縮ファイルの中に、フォルダーのように入る（Enter・ダブルクリック）。</summary>
	public async void EnterArchive(FileItem? item = null)
	{
		item ??= SelectedFile;
		if (item == null || (item.Type != FileType.Zip && item.Type != FileType.Rar) || _extractingItem != null)
		{
			return;
		}
		_extractCts?.Cancel();
		CancellationTokenSource cts = (_extractCts = new CancellationTokenSource());
		_extractingItem = item;
		string archivePath = item.FullPath;
		string name = item.FileName;
		StatusText = "展開しています… " + name;
		Progress<(int done, int total)> progress = new Progress<(int done, int total)>(delegate((int done, int total) p)
		{
			if (!cts.IsCancellationRequested)
			{
				StatusText = $"展開しています… {p.done} / {p.total} — {name}";
			}
		});
		ArchiveFolderService.Result r;
		try
		{
			r = await Task.Run(() => ArchiveFolderService.Extract(archivePath, progress, cts.Token));
		}
		finally
		{
			_extractingItem = null;
		}
		if (r.Canceled || cts.IsCancellationRequested)
		{
			if (r.Mount != null)
			{
				ArchiveFolderService.DeleteLater(r.Mount.TempRoot);
			}
			return;
		}
		if (r.Mount == null)
		{
			string msg = r.Error ?? "圧縮ファイルを開けませんでした";
			StatusText = msg + " — " + name;
			ShowNotice(msg);
			return;
		}
		_mounts.Add(r.Mount);
		OnChanged("IsInArchive");
		LoadFolder(r.Mount.TempRoot);
		if (!SamePath(CurrentFolder, r.Mount.TempRoot))
		{
			// EXIF の未保存の確認で取りやめた
			_mounts.Remove(r.Mount);
			ArchiveFolderService.DeleteLater(r.Mount.TempRoot);
			OnChanged("IsInArchive");
			return;
		}
		if (r.Skipped > 0)
		{
			ShowNotice($"パスワード付き・壊れている・大きすぎるなどで、取り出せなかったファイルが {r.Skipped} 件あります");
		}
	}

	/// <summary>表示部に一定時間だけ出す注意書き（null で非表示）</summary>
	public string? NoticeText
	{
		get
		{
			return _noticeText;
		}
		private set
		{
			_noticeText = value;
			OnChanged("NoticeText");
		}
	}

	private void ShowNotice(string text)
	{
		NoticeText = text;
		if (_noticeTimer == null)
		{
			_noticeTimer = new DispatcherTimer
			{
				Interval = TimeSpan.FromSeconds(6.0)
			};
			_noticeTimer.Tick += delegate
			{
				_noticeTimer.Stop();
				NoticeText = null;
			};
		}
		_noticeTimer.Stop();
		_noticeTimer.Start();
	}

	/// <summary>「省略」ボタン。大きい方を開いて一時的に全表示しているときは、小さい方に切り替えて省略に戻す</summary>
	public void HideDuplicatesNow()
	{
		if (HideDuplicateNames && _showingAllForSelected && !string.IsNullOrEmpty(CurrentFolder) && Directory.Exists(CurrentFolder))
		{
			LoadFolder(CurrentFolder, SmallestSameName(SelectedFile?.FullPath));
			return;
		}
		HideDuplicateNames = true;
	}

	/// <summary>一覧の中で、指定のファイルと同名（拡張子違い）のうち容量の一番小さいもの。無ければ指定のまま</summary>
	private string? SmallestSameName(string? path)
	{
		if (path == null)
		{
			return null;
		}
		string name = Path.GetFileNameWithoutExtension(path);
		return Thumbnails.Where((FileItem t) => string.Equals(Path.GetFileNameWithoutExtension(t.FullPath), name, StringComparison.OrdinalIgnoreCase)).Select((FileItem t) => t.FullPath).OrderBy(GetFileSizeSafe)
			.FirstOrDefault() ?? path;
	}

	public string StatusText
	{
		get
		{
			return _statusText;
		}
		set
		{
			_statusText = value;
			OnChanged("StatusText");
		}
	}

	public bool IsDarkTheme { get; set; }

	public bool IsSlideShowRunning
	{
		get
		{
			return _isSlideShowRunning;
		}
		set
		{
			_isSlideShowRunning = value;
			OnChanged("IsSlideShowRunning");
		}
	}

	public int SlideShowInterval
	{
		get
		{
			return _slideShowInterval;
		}
		set
		{
			_slideShowInterval = value;
			OnChanged("SlideShowInterval");
			_slideShowTimer.Interval = TimeSpan.FromMilliseconds(value);
			_pageSlideTimer.Interval = TimeSpan.FromMilliseconds(value);
		}
	}

	public bool ExifPanelVisible
	{
		get
		{
			return _exifPanelVisible;
		}
		set
		{
			_exifPanelVisible = value;
			OnChanged("ExifPanelVisible");
		}
	}

	public bool AdjustPanelVisible
	{
		get
		{
			return _adjustPanelVisible;
		}
		set
		{
			_adjustPanelVisible = value;
			OnChanged("AdjustPanelVisible");
		}
	}

	public double AdjustBrightness
	{
		get
		{
			return _adjustBrightness;
		}
		set
		{
			_adjustBrightness = value;
			OnChanged("AdjustBrightness");
			ScheduleAdjust();
		}
	}

	public double AdjustContrast
	{
		get
		{
			return _adjustContrast;
		}
		set
		{
			_adjustContrast = value;
			OnChanged("AdjustContrast");
			ScheduleAdjust();
		}
	}

	public double AdjustAngle
	{
		get
		{
			return _adjustAngle;
		}
		set
		{
			_adjustAngle = value;
			OnChanged("AdjustAngle");
		}
	}

	public bool CanRotate
	{
		get
		{
			if (!IsBitmapMode)
			{
				return IsSvgMode;
			}
			return true;
		}
	}

	public bool LeftPanelVisible
	{
		get
		{
			return _leftPanelVisible;
		}
		set
		{
			_leftPanelVisible = value;
			OnChanged("LeftPanelVisible");
		}
	}

	public bool IsFolderMode
	{
		get
		{
			return _isFolderMode;
		}
		set
		{
			_isFolderMode = value;
			OnChanged("IsFolderMode");
		}
	}

	public string ExifTitle
	{
		get
		{
			return _exifTitle;
		}
		set
		{
			_exifTitle = value;
			OnChanged("ExifTitle");
		}
	}

	public string ExifAuthor
	{
		get
		{
			return _exifAuthor;
		}
		set
		{
			_exifAuthor = value;
			OnChanged("ExifAuthor");
		}
	}

	public string ExifKeywords
	{
		get
		{
			return _exifKeywords;
		}
		set
		{
			_exifKeywords = value;
			OnChanged("ExifKeywords");
		}
	}

	public string ExifComment
	{
		get
		{
			return _exifComment;
		}
		set
		{
			_exifComment = value;
			OnChanged("ExifComment");
		}
	}

	public string ExifCopyright
	{
		get
		{
			return _exifCopyright;
		}
		set
		{
			_exifCopyright = value;
			OnChanged("ExifCopyright");
		}
	}

	public string ExifDateTaken
	{
		get
		{
			return _exifDateTaken;
		}
		set
		{
			_exifDateTaken = value;
			OnChanged("ExifDateTaken");
		}
	}

	public bool CanEditExif
	{
		get
		{
			return _canEditExif;
		}
		set
		{
			_canEditExif = value;
			OnChanged("CanEditExif");
		}
	}

	public bool ExpandTreeToFolder
	{
		get
		{
			return _expandTreeToFolder;
		}
		set
		{
			_expandTreeToFolder = value;
			OnChanged("ExpandTreeToFolder");
		}
	}

	public bool HideDuplicateNames
	{
		get
		{
			return _hideDuplicateNames;
		}
		set
		{
			if (_hideDuplicateNames != value)
			{
				_hideDuplicateNames = value;
				OnChanged("HideDuplicateNames");
				if (!string.IsNullOrEmpty(CurrentFolder) && Directory.Exists(CurrentFolder))
				{
					// 省略に切り替えたときは、表示中のファイルが隠れる側でも全表示に戻らないよう、同名の小さい方を選ぶ
					LoadFolder(CurrentFolder, value ? SmallestSameName(SelectedFile?.FullPath) : SelectedFile?.FullPath);
				}
			}
		}
	}

	public string WheelAction
	{
		get
		{
			return _wheelAction;
		}
		set
		{
			_wheelAction = value;
			OnChanged("WheelAction");
		}
	}

	public string XButtonAction
	{
		get
		{
			return _xButtonAction;
		}
		set
		{
			_xButtonAction = value;
			OnChanged("XButtonAction");
		}
	}

	public string DoubleClickAction
	{
		get
		{
			return _doubleClickAction;
		}
		set
		{
			_doubleClickAction = value;
			OnChanged("DoubleClickAction");
		}
	}

	public string WheelShiftAction
	{
		get
		{
			return _wheelShiftAction;
		}
		set
		{
			_wheelShiftAction = value;
			OnChanged("WheelShiftAction");
		}
	}

	public string MiddleClickAction
	{
		get
		{
			return _middleClickAction;
		}
		set
		{
			_middleClickAction = value;
			OnChanged("MiddleClickAction");
		}
	}

	public string ViewerBackground
	{
		get
		{
			return _viewerBackground;
		}
		set
		{
			_viewerBackground = value;
			OnChanged("ViewerBackground");
		}
	}

	public string StartupZoom
	{
		get
		{
			return _startupZoom;
		}
		set
		{
			_startupZoom = value;
			OnChanged("StartupZoom");
		}
	}

	public int PdfRenderWidth
	{
		get
		{
			return _pdfRenderWidth;
		}
		set
		{
			if (_pdfRenderWidth != value)
			{
				_pdfRenderWidth = value;
				OnChanged("PdfRenderWidth");
				if (IsPdfMode)
				{
					LoadPdfPageAsync();
				}
			}
		}
	}

	public int ThumbnailSize
	{
		get
		{
			return _thumbnailSize;
		}
		set
		{
			if (_thumbnailSize != value)
			{
				_thumbnailSize = value;
				OnChanged("ThumbnailSize");
				OnChanged("ThumbItemWidth");
				OnChanged("ThumbBoxHeight");
				ReloadThumbnails();
			}
		}
	}

	public int ThumbItemWidth => ThumbnailSize + 10;

	public double ThumbBoxHeight => (double)ThumbnailSize * 0.8;

	public ICommand OpenFileCommand { get; }

	public ICommand OpenFolderCommand { get; }

	public ICommand PreviousCommand { get; }

	public ICommand NextCommand { get; }

	public ICommand PdfPrevPageCommand { get; }

	public ICommand PdfNextPageCommand { get; }

	public ICommand PdfGoToPageCommand { get; }

	public ICommand ZoomInCommand { get; }

	public ICommand ZoomOutCommand { get; }

	public ICommand ZoomFitCommand { get; }

	public ICommand ZoomResetCommand { get; }

	public ICommand ToggleSlideShowCommand { get; }

	public ICommand ConvertCommand { get; }

	public ICommand SaveExifCommand { get; }

	public ICommand ToggleExifPanelCommand { get; }

	public ICommand ToggleAdjustPanelCommand { get; }

	public ICommand RotateLeftCommand { get; }

	public ICommand RotateRightCommand { get; }

	public ICommand ResetAdjustCommand { get; }

	public ICommand ToggleLeftPanelCommand { get; }

	public ICommand ToggleFolderModeCommand { get; }

	public ICommand DeleteBackupCommand { get; }

	public bool IsPageSlideShowRunning
	{
		get
		{
			return _isPageSlideShowRunning;
		}
		set
		{
			_isPageSlideShowRunning = value;
			OnChanged("IsPageSlideShowRunning");
		}
	}

	public ICommand TogglePageSlideShowCommand { get; private set; }

	public event Action? FitRequested;

	public event PropertyChangedEventHandler? PropertyChanged;

	public void ToggleCurrentFolderFavorite()
	{
		if (IsInArchive)
		{
			StatusText = "圧縮ファイルの中は、お気に入りに追加できません";
			return;
		}
		if (!string.IsNullOrEmpty(CurrentFolder) && Directory.Exists(CurrentFolder))
		{
			string text = Favorites.FirstOrDefault((string f) => string.Equals(f, CurrentFolder, StringComparison.OrdinalIgnoreCase));
			if (text != null)
			{
				Favorites.Remove(text);
				StatusText = "お気に入りから削除しました";
			}
			else
			{
				Favorites.Add(CurrentFolder);
				StatusText = "お気に入りに追加しました";
			}
		}
	}

	public void RemoveFavorite(string path)
	{
		string text = Favorites.FirstOrDefault((string f) => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
		if (text != null)
		{
			Favorites.Remove(text);
		}
	}

	public void OpenFavorite(string path)
	{
		if (Directory.Exists(path))
		{
			LoadFolder(path);
		}
		else
		{
			System.Windows.MessageBox.Show("フォルダーが見つかりません:\n" + path, "お気に入り", MessageBoxButton.OK, MessageBoxImage.Exclamation);
		}
	}

	public void GoToSiblingFolder(int direction)
	{
		try
		{
			if (string.IsNullOrEmpty(CurrentFolder))
			{
				return;
			}
			string current = Path.GetFullPath(CurrentFolder).TrimEnd(Path.DirectorySeparatorChar);
			if (_mounts.Count > 0 && SamePath(current, _mounts[_mounts.Count - 1].TempRoot))
			{
				StatusText = "圧縮ファイルの一番上の階層です（同じ階層のフォルダーはありません）";
				return;
			}
			string directoryName = Path.GetDirectoryName(current);
			if (string.IsNullOrEmpty(directoryName))
			{
				StatusText = "ドライブ直下のため移動できません";
				return;
			}
			List<string> list = Directory.EnumerateDirectories(directoryName).Where(delegate(string d)
			{
				try
				{
					return (new DirectoryInfo(d).Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0;
				}
				catch
				{
					return false;
				}
			}).OrderBy<string, string>((string d) => d, ArchiveService.Natural)
				.ToList();
			int num = list.FindIndex((string d) => string.Equals(d.TrimEnd(Path.DirectorySeparatorChar), current, StringComparison.OrdinalIgnoreCase));
			if (num >= 0)
			{
				int num2 = num + direction;
				if (num2 < 0 || num2 >= list.Count)
				{
					StatusText = ((direction < 0) ? "前のフォルダーはありません" : "次のフォルダーはありません");
				}
				else
				{
					LoadFolder(list[num2]);
				}
			}
		}
		catch
		{
		}
	}

	public MainViewModel()
	{
		OpenFileCommand = new RelayCommand(OpenFile);
		OpenFolderCommand = new RelayCommand(OpenFolder);
		PreviousCommand = new RelayCommand(PreviousFile, () => CanNavigate(-1));
		NextCommand = new RelayCommand(NextFile, () => CanNavigate(1));
		PdfPrevPageCommand = new RelayCommand(delegate
		{
			PdfCurrentPage -= ((!IsSpreadMode) ? 1 : 2);
		}, () => PdfCurrentPage > 0);
		PdfNextPageCommand = new RelayCommand(delegate
		{
			PdfCurrentPage += ((!IsSpreadMode) ? 1 : 2);
		}, () => PdfCurrentPage < PdfTotalPages - 1);
		PdfGoToPageCommand = new RelayCommand(GoToPdfPage, () => IsPagedMode && PdfTotalPages > 0);
		ZoomInCommand = new RelayCommand((Action)delegate
		{
			if (!TryZoomModel(1.25))
			{
				Zoom *= 1.25;
			}
		}, (Func<bool>?)null);
		ZoomOutCommand = new RelayCommand((Action)delegate
		{
			if (!TryZoomModel(0.8))
			{
				Zoom /= 1.25;
			}
		}, (Func<bool>?)null);
		ZoomFitCommand = new RelayCommand((Action)delegate
		{
			this.FitRequested?.Invoke();
		}, (Func<bool>?)null);
		ZoomResetCommand = new RelayCommand((Action)delegate
		{
			if (!TryResetModelView())
			{
				Zoom = 1.0;
			}
		}, (Func<bool>?)null);
		InitModel3D();
		ToggleSlideShowCommand = new RelayCommand(ToggleSlideShow);
		TogglePageSlideShowCommand = new RelayCommand(TogglePageSlideShow, () => IsPagedMode && PdfTotalPages > 0);
		ConvertCommand = new RelayCommand(ConvertCurrentFile, delegate
		{
			switch (SelectedFile?.Type)
			{
			case FileType.Image:
			case FileType.Raw:
				return true;
			default:
				return false;
			}
		});
		SaveExifCommand = new RelayCommand(SaveExif, () => CanEditExif);
		ToggleExifPanelCommand = new RelayCommand((Action)delegate
		{
			ExifPanelVisible = !ExifPanelVisible;
		}, (Func<bool>?)null);
		ToggleAdjustPanelCommand = new RelayCommand((Action)delegate
		{
			AdjustPanelVisible = !AdjustPanelVisible;
		}, (Func<bool>?)null);
		RotateLeftCommand = new RelayCommand((Action)delegate
		{
			RotateBy(-90.0);
		}, (Func<bool>?)null);
		RotateRightCommand = new RelayCommand((Action)delegate
		{
			RotateBy(90.0);
		}, (Func<bool>?)null);
		ResetAdjustCommand = new RelayCommand((Action)ResetAdjustments, (Func<bool>?)null);
		_adjustTimer.Tick += delegate
		{
			_adjustTimer.Stop();
			RefreshAdjustedBitmaps();
		};
		ToggleLeftPanelCommand = new RelayCommand((Action)delegate
		{
			LeftPanelVisible = !LeftPanelVisible;
		}, (Func<bool>?)null);
		ToggleFolderModeCommand = new RelayCommand((Action)delegate
		{
			IsFolderMode = !IsFolderMode;
			if (IsFolderMode)
			{
				LeftPanelVisible = true;
			}
		}, (Func<bool>?)null);
		DeleteBackupCommand = new RelayCommand(DeleteBackup, () => SelectedFile != null);
		_slideShowTimer.Tick += delegate
		{
			NextFile();
		};
		_slideShowTimer.Interval = TimeSpan.FromMilliseconds(SlideShowInterval);
		_pageSlideTimer.Tick += delegate
		{
			PageSlideTick();
		};
		_pageSlideTimer.Interval = TimeSpan.FromMilliseconds(SlideShowInterval);
	}

	private void TogglePageSlideShow()
	{
		if (IsPageSlideShowRunning)
		{
			StopPageSlideShow();
		}
		else if (IsPagedMode && PdfTotalPages > 0)
		{
			if (IsSlideShowRunning)
			{
				ToggleSlideShow();
			}
			_pageSlideTimer.Start();
			IsPageSlideShowRunning = true;
		}
	}

	public void StopPageSlideShow()
	{
		if (IsPageSlideShowRunning)
		{
			_pageSlideTimer.Stop();
			IsPageSlideShowRunning = false;
		}
	}

	private void PageSlideTick()
	{
		if (!IsPagedMode || PdfTotalPages <= 0)
		{
			StopPageSlideShow();
			return;
		}
		int num = ((!IsSpreadMode) ? 1 : 2);
		PdfCurrentPage = ((PdfCurrentPage + num <= PdfTotalPages - 1) ? (PdfCurrentPage + num) : 0);
	}

	private void OpenFile()
	{
		Microsoft.Win32.OpenFileDialog openFileDialog = new Microsoft.Win32.OpenFileDialog
		{
			Filter = "対応ファイル|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp;*.tiff;*.tif;*.ico;*.heic;*.heif;*.svg;*.svgz;*.pdf;*.nef;*.cr2;*.arw;*.dng;*.zip;*.rar;*.7z;*.tar;*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mp3;*.wav;*.wma;*.m4a;*.aac;*.stl;*.obj;*.3mf" + ModelRegistry.ExtraExtensions.Aggregate("", (string a, string e) => a + ";*" + e) + "|すべてのファイル|*.*"
		};
		if (openFileDialog.ShowDialog() == true)
		{
			LoadFolder(Path.GetDirectoryName(openFileDialog.FileName), openFileDialog.FileName);
		}
	}

	private void OpenFolder()
	{
		FolderBrowserDialog folderBrowserDialog = new FolderBrowserDialog();
		if (folderBrowserDialog.ShowDialog() == DialogResult.OK)
		{
			LoadFolder(folderBrowserDialog.SelectedPath);
		}
	}

	public void LoadFolder(string folder, string? selectPath = null)
	{
		if (!ConfirmExifDiscard())
		{
			return;
		}
		if (selectPath != null)
		{
			try
			{
				// 相対パスで渡されても一覧のパスと照合できるようにする
				selectPath = Path.GetFullPath(selectPath);
			}
			catch
			{
			}
		}
		if (_extractingItem != null)
		{
			_extractCts?.Cancel();
		}
		CurrentFolder = folder;
		PruneMounts(folder);
		_thumbCts?.Cancel();
		_thumbCts = new CancellationTokenSource();
		Thumbnails.Clear();
		List<string> list = _loader.GetSupportedFiles(folder);
		_showingAllForSelected = false;
		if (HideDuplicateNames)
		{
			List<string> list3 = (from g in list.GroupBy<string, string>((string f) => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
				select (g.Count() != 1) ? g.OrderBy(GetFileSizeSafe).First() : g.First()).OrderBy<string, string>((string f) => f, ArchiveService.Natural).ToList();
			// 開くよう指定されたファイルが「大きい方」で隠れる場合は、違うファイルを出さないよう、このフォルダーは同名ファイルもすべて表示する
			if (selectPath != null && list.Contains(selectPath, StringComparer.OrdinalIgnoreCase) && !list3.Contains(selectPath, StringComparer.OrdinalIgnoreCase))
			{
				_showingAllForSelected = true;
				ShowNotice("容量の大きい方のファイルを開いたため、同名ファイルをすべて表示しています");
			}
			else
			{
				list = list3;
			}
		}
		foreach (string item2 in list)
		{
			try
			{
				FileInfo fileInfo = new FileInfo(item2);
				FileItem item = new FileItem
				{
					FullPath = item2,
					FileName = fileInfo.Name,
					Extension = fileInfo.Extension,
					FileSize = fileInfo.Length,
					LastModified = fileInfo.LastWriteTime,
					Type = FileItem.DetectType(fileInfo.Extension)
				};
				Thumbnails.Add(item);
			}
			catch
			{
			}
		}
		LoadThumbnailsAsync(_thumbCts.Token);
		FileItem fileItem = ((selectPath != null) ? (Thumbnails.FirstOrDefault((FileItem t) => string.Equals(t.FullPath, selectPath, StringComparison.OrdinalIgnoreCase)) ?? Thumbnails.FirstOrDefault()) : Thumbnails.FirstOrDefault());
		if (fileItem != null)
		{
			SelectedFile = fileItem;
		}
		else
		{
			ClearViewer();
		}
		StatusText = $"{list.Count} ファイル — {DisplayFolder}";
	}

	private void ClearViewer()
	{
		SelectedFile = null;
		CurrentBitmap = null;
		CurrentBitmap2 = null;
		CurrentSvgPath = null;
		ArchiveEntries = null;
		PdfTotalPages = 0;
		IsPdfMode = false;
		IsPagedMode = false;
		_archivePages = null;
		_archivePath = "";
		// 表示するファイルが無くなったら、動画・音声も止めて画面から消す（残ると再生が続いていた）
		CurrentMediaPath = null;
		IsMediaMode = false;
		// 画像・SVG・圧縮ファイル用の表示も戻す（「アーカイブ内容」の見出しなどが空の画面に残っていた）
		IsBitmapMode = false;
		IsSvgMode = false;
		IsArchiveMode = false;
		ResetModelState(FileType.Unknown);
		ClearExifPanel();
	}

	private async Task LoadThumbnailsAsync(CancellationToken ct)
	{
		int size = ThumbnailSize;
		foreach (FileItem item in Thumbnails.ToList())
		{
			if (ct.IsCancellationRequested)
			{
				return;
			}
			string path = item.FullPath;
			BitmapSource thumb = await Task.Run(() => _loader.LoadThumbnail(path, size), ct).ConfigureAwait(continueOnCapturedContext: false);
			if (!ct.IsCancellationRequested && thumb != null)
			{
				System.Windows.Application.Current?.Dispatcher.Invoke(() => item.Thumbnail = thumb);
			}
		}
	}

	private void ReloadThumbnails()
	{
		if (Thumbnails.Count == 0)
		{
			return;
		}
		_thumbCts?.Cancel();
		_thumbCts = new CancellationTokenSource();
		foreach (FileItem thumbnail in Thumbnails)
		{
			thumbnail.Thumbnail = null;
		}
		LoadThumbnailsAsync(_thumbCts.Token);
	}

	private async Task LoadFileAsync(FileItem? item)
	{
		if (item == null)
		{
			return;
		}
		int seq = ++_fileLoadSeq;
		var (flag, pluginInfo) = _pluginManager.CheckFile(item.FullPath);
		if (flag && pluginInfo != null)
		{
			SetMode(item.Type);
			StatusText = pluginInfo.DllName + " が必要です — " + item.FileName;
			if (!IsSlideShowRunning && _promptedPlugins.Add(pluginInfo.DllName) && System.Windows.MessageBox.Show("この形式を表示するには " + pluginInfo.DllName + " が必要です。\nダウンロードサイトへ移動しますか？", "プラグインが必要です", MessageBoxButton.YesNo, MessageBoxImage.Asterisk) == MessageBoxResult.Yes)
			{
				_pluginManager.OpenDownloadPage(pluginInfo.DownloadUrl);
			}
			return;
		}
		SetMode(item.Type);
		StatusText = item.FileName;
		ClearExifPanel();
		if (item.Type == FileType.Model3D)
		{
			await LoadModelFileAsync(item, seq);
			return;
		}
		if (item.Type == FileType.Svg)
		{
			CurrentSvgPath = item.FullPath;
			LoadExif(item.FullPath);
			return;
		}
		FileType type = item.Type;
		if ((uint)(type - 4) <= 1u)
		{
			var (list, text) = await Task.Run(() => (list: ArchiveService.GetEntries(item.FullPath, out string error), err: error));
			if (seq != _fileLoadSeq)
			{
				return;
			}
			if (list == null)
			{
				ArchiveEntries = new List<string> { "⚠ " + text };
				StatusText = text ?? "アーカイブを開けませんでした";
				return;
			}
			List<string> list2 = ArchiveService.FilterImageEntries(list);
			if (list2.Count > 0)
			{
				_archivePages = list2;
				_archivePath = item.FullPath;
				IsArchiveMode = false;
				IsBitmapMode = true;
				IsPagedMode = true;
				PdfTotalPages = list2.Count;
				PdfCurrentPage = 0;
			}
			else
			{
				ArchiveEntries = list;
				StatusText = ArchiveCanOpen ? $"{item.FileName}  {list.Count} 項目　（{((_openArchiveKeyText != null) ? (_openArchiveKeyText + " か") : "")}ダブルクリックで中をフォルダーのように開きます）" : $"{item.FileName}  {list.Count} 項目";
			}
			return;
		}
		if (item.Type == FileType.Pdf)
		{
			PdfCurrentPage = 0;
			int pdfTotalPages = await Task.Run(() => _loader.GetPdfPageCount(item.FullPath));
			if (seq == _fileLoadSeq)
			{
				PdfTotalPages = pdfTotalPages;
				await LoadPdfPageAsync();
				if (seq == _fileLoadSeq)
				{
					_ = ScanPdf3DAsync(item, seq);
				}
			}
			return;
		}
		type = item.Type;
		if ((uint)(type - 6) <= 1u)
		{
			IsAudioOnly = item.Type == FileType.Audio;
			CurrentMediaPath = item.FullPath;
			StatusText = item.FileName;
			return;
		}
		var (bitmap, flag2) = await Task.Run(() => (b: _loader.LoadImage(item.FullPath, out var codecMissing), missing: codecMissing));
		if (seq != _fileLoadSeq)
		{
			return;
		}
		CurrentBitmap = bitmap;
		if (bitmap == null && flag2)
		{
			StatusText = item.FileName + " — 表示用コーデックが見つかりません";
			CodecHelper.PromptIfCodecMissing(item.Extension, IsSlideShowRunning);
		}
		else if (bitmap == null)
		{
			// 壊れている・読めない画像は、何も出ないままにせず状態欄で知らせる（スライドショーを止めないようダイアログは出さない）
			StatusText = item.FileName + " — 画像を読み込めませんでした（ファイルが壊れているか、対応していない形式です）";
		}
		BitmapSource currentBitmap = null;
		string text2 = null;
		if (IsSpreadMode)
		{
			string nextPath = GetNextSpreadPath(item);
			if (nextPath != null)
			{
				currentBitmap = await Task.Run(() => _loader.LoadImage(nextPath));
				if (seq != _fileLoadSeq)
				{
					return;
				}
				text2 = Path.GetFileName(nextPath);
			}
		}
		CurrentBitmap2 = currentBitmap;
		if (bitmap != null)
		{
			StatusText = ((text2 != null) ? (item.FileName + " | " + text2) : $"{item.FileName}  ({bitmap.PixelWidth} × {bitmap.PixelHeight})");
		}
		LoadExif(item.FullPath);
	}

	private string? GetNextSpreadPath(FileItem item)
	{
		int num = Thumbnails.IndexOf(item);
		if (num < 0 || num + 1 >= Thumbnails.Count)
		{
			return null;
		}
		FileItem fileItem = Thumbnails[num + 1];
		FileType type = fileItem.Type;
		if ((type != FileType.Image && type != FileType.Raw) || 1 == 0)
		{
			return null;
		}
		return fileItem.FullPath;
	}

	private async Task LoadPdfPageAsync()
	{
		FileItem fileAtStart = SelectedFile;
		if (fileAtStart == null)
		{
			return;
		}
		int page = PdfCurrentPage;
		int seq = ++_pdfLoadSeq;
		BitmapSource second = null;
		BitmapSource bitmap;
		string? archiveError = null;
		if (fileAtStart.Type == FileType.Pdf)
		{
			string path = fileAtStart.FullPath;
			bitmap = (await Task.Run(() => _loader.LoadPdfPage(path, page, PdfRenderWidth))).Item1;
			if (seq != _pdfLoadSeq || SelectedFile != fileAtStart)
			{
				return;
			}
			if (IsSpreadMode && page + 1 < PdfTotalPages)
			{
				second = (await Task.Run(() => _loader.LoadPdfPage(path, page + 1, PdfRenderWidth))).Item1;
				if (seq != _pdfLoadSeq || SelectedFile != fileAtStart)
				{
					return;
				}
			}
		}
		else
		{
			List<string> pages = _archivePages;
			if (pages == null || pages.Count <= 0 || page >= pages.Count)
			{
				return;
			}
			string path2 = _archivePath;
			(bitmap, archiveError) = await Task.Run(() => LoadArchiveImage(path2, pages[page]));
			if (seq != _pdfLoadSeq || SelectedFile != fileAtStart)
			{
				return;
			}
			if (IsSpreadMode && page + 1 < pages.Count)
			{
				second = (await Task.Run(() => LoadArchiveImage(path2, pages[page + 1]))).Image;
				if (seq != _pdfLoadSeq || SelectedFile != fileAtStart)
				{
					return;
				}
			}
		}
		CurrentBitmap = bitmap;
		CurrentBitmap2 = second;
		if (bitmap == null)
		{
			StatusText = (_archivePages != null) ? (fileAtStart.FileName + "  " + Path.GetFileName(_archivePages[page]) + " — " + (archiveError ?? "画像を読み込めませんでした")) : (fileAtStart.FileName + " — ページを表示できませんでした");
		}
		else if (PdfTotalPages > 0)
		{
			string value = ((_archivePages != null) ? ("  " + Path.GetFileName(_archivePages[page])) : "");
			StatusText = ((second != null) ? $"{fileAtStart.FileName}{value}  ページ {page + 1}-{page + 2} / {PdfTotalPages}" : $"{fileAtStart.FileName}{value}  ページ {page + 1} / {PdfTotalPages}");
		}
	}

	// 読めなかったときは理由（大きすぎる・見つからない など）も返し、状態欄に出す
	private (BitmapSource? Image, string? Error) LoadArchiveImage(string archivePath, string entryKey)
	{
		string error;
		byte[] array = ArchiveService.ReadEntry(archivePath, entryKey, out error);
		if (array != null)
		{
			return (_loader.LoadImageFromBytes(array), null);
		}
		return (null, error);
	}

	private void GoToPdfPage()
	{
		if (int.TryParse(PdfPageInput?.Trim(), out var result))
		{
			PdfCurrentPage = result - 1;
		}
		else
		{
			PdfPageInput = (PdfCurrentPage + 1).ToString();
		}
	}

	private void ClearExifPanel()
	{
		ExifEntries.Clear();
		string text = (ExifDateTaken = "");
		string text3 = (ExifCopyright = text);
		string text5 = (ExifComment = text3);
		string text7 = (ExifKeywords = text5);
		string exifTitle = (ExifAuthor = text7);
		ExifTitle = exifTitle;
		CanEditExif = false;
		_loadedExif = new ExifEditFields();
	}

	private void LoadExif(string path)
	{
		List<ExifEntry> list = _exifService.ReadExif(path);
		ExifEntries.Clear();
		foreach (ExifEntry item in list)
		{
			ExifEntries.Add(item);
		}
		ExifEditFields exifEditFields = _exifService.ReadEditableFields(path);
		ExifTitle = exifEditFields.Title;
		ExifAuthor = exifEditFields.Author;
		ExifKeywords = exifEditFields.Keywords;
		ExifComment = exifEditFields.Comment;
		ExifCopyright = exifEditFields.Copyright;
		ExifDateTaken = exifEditFields.DateTaken;
		// 圧縮ファイルの中は取り出したコピーなので、書き換えられないようにする
		CanEditExif = !IsInArchive && ExifService.CanEditFile(path);
		_loadedExif = exifEditFields;
	}

	private bool HasUnsavedExif()
	{
		if (CanEditExif)
		{
			if (!(ExifTitle.Trim() != _loadedExif.Title.Trim()) && !(ExifAuthor.Trim() != _loadedExif.Author.Trim()) && !(ExifKeywords.Trim() != _loadedExif.Keywords.Trim()) && !(ExifComment.Trim() != _loadedExif.Comment.Trim()) && !(ExifCopyright.Trim() != _loadedExif.Copyright.Trim()))
			{
				return ExifDateTaken.Trim() != _loadedExif.DateTaken.Trim();
			}
			return true;
		}
		return false;
	}

	private void MarkExifClean()
	{
		_loadedExif = new ExifEditFields
		{
			Title = ExifTitle.Trim(),
			Author = ExifAuthor.Trim(),
			Keywords = ExifKeywords.Trim(),
			Comment = ExifComment.Trim(),
			Copyright = ExifCopyright.Trim(),
			DateTaken = ExifDateTaken.Trim()
		};
	}

	public bool ConfirmExifDiscard()
	{
		if (!HasUnsavedExif())
		{
			return true;
		}
		if (IsSlideShowRunning)
		{
			MarkExifClean();
			return true;
		}
		switch (System.Windows.MessageBox.Show("EXIFに未保存の変更があります。保存しますか？\n" + SelectedFile?.FileName, "未保存の変更", MessageBoxButton.YesNoCancel, MessageBoxImage.Question))
		{
		case MessageBoxResult.Cancel:
			return false;
		case MessageBoxResult.Yes:
			// 保存に失敗したときは移動しない（入力した内容を失わないため）
			return TrySaveExif();
		default:
			MarkExifClean();
			return true;
		}
	}

	private void SetMode(FileType type)
	{
		bool isBitmapMode = (uint)type <= 2u;
		IsBitmapMode = isBitmapMode;
		IsSvgMode = type == FileType.Svg;
		isBitmapMode = (uint)(type - 4) <= 1u;
		IsArchiveMode = isBitmapMode;
		isBitmapMode = (uint)(type - 6) <= 1u;
		IsMediaMode = isBitmapMode;
		IsPdfMode = type == FileType.Pdf;
		IsPagedMode = type == FileType.Pdf;
		if (!IsPagedMode)
		{
			StopPageSlideShow();
		}
		if (!IsMediaMode)
		{
			CurrentMediaPath = null;
		}
		_archivePages = null;
		_archivePath = "";
		CurrentBitmap = null;
		CurrentBitmap2 = null;
		CurrentSvgPath = null;
		ArchiveEntries = null;
		ResetModelState(type);
	}

	private bool CanNavigate(int direction)
	{
		return Thumbnails.Count > 1;
	}

	public void PreviousFile()
	{
		if (Thumbnails.Count == 0)
		{
			return;
		}
		if (SelectedFile == null)
		{
			ObservableCollection<FileItem> thumbnails = Thumbnails;
			SelectedFile = thumbnails[thumbnails.Count - 1];
			return;
		}
		bool flag = IsSpreadMode;
		if (flag)
		{
			FileType type = SelectedFile.Type;
			bool flag2 = ((type == FileType.Image || type == FileType.Raw) ? true : false);
			flag = flag2;
		}
		int num = ((!flag) ? 1 : 2);
		int num2 = Thumbnails.IndexOf(SelectedFile);
		int num3 = num2 - num;
		FileItem selectedFile;
		if (num3 < 0)
		{
			if (num2 <= 0)
			{
				ObservableCollection<FileItem> thumbnails2 = Thumbnails;
				selectedFile = thumbnails2[thumbnails2.Count - 1];
			}
			else
			{
				selectedFile = Thumbnails[0];
			}
		}
		else
		{
			selectedFile = Thumbnails[num3];
		}
		SelectedFile = selectedFile;
	}

	public void NextFile()
	{
		if (Thumbnails.Count == 0)
		{
			return;
		}
		if (SelectedFile == null)
		{
			SelectedFile = Thumbnails[0];
			return;
		}
		bool flag = IsSpreadMode;
		if (flag)
		{
			FileType type = SelectedFile.Type;
			bool flag2 = ((type == FileType.Image || type == FileType.Raw) ? true : false);
			flag = flag2;
		}
		int num = ((!flag) ? 1 : 2);
		int num2 = Thumbnails.IndexOf(SelectedFile);
		int num3 = num2 + num;
		FileItem selectedFile;
		if (num3 >= Thumbnails.Count)
		{
			if (num2 >= Thumbnails.Count - 1 || num != 2)
			{
				selectedFile = Thumbnails[0];
			}
			else
			{
				ObservableCollection<FileItem> thumbnails = Thumbnails;
				selectedFile = thumbnails[thumbnails.Count - 1];
			}
		}
		else
		{
			selectedFile = Thumbnails[num3];
		}
		SelectedFile = selectedFile;
	}

	public void GoToFirstFile()
	{
		if (Thumbnails.Count > 0)
		{
			SelectedFile = Thumbnails[0];
		}
	}

	public void GoToLastFile()
	{
		if (Thumbnails.Count > 0)
		{
			ObservableCollection<FileItem> thumbnails = Thumbnails;
			SelectedFile = thumbnails[thumbnails.Count - 1];
		}
	}

	public void AdjustSlideShowInterval(int deltaMs)
	{
		SlideShowInterval = Math.Clamp(SlideShowInterval + deltaMs, 500, 600000);
		StatusText = $"スライドショー間隔: {(double)SlideShowInterval / 1000.0:0.#} 秒";
	}

	public void GoToParentFolder()
	{
		try
		{
			if (!string.IsNullOrEmpty(CurrentFolder))
			{
				if (_mounts.Count > 0 && SamePath(CurrentFolder, _mounts[_mounts.Count - 1].TempRoot))
				{
					// 圧縮ファイルの一番上から上がると、元のフォルダーに戻り、その圧縮ファイルを選ぶ
					string archive = _mounts[_mounts.Count - 1].ArchivePath;
					LoadFolder(Path.GetDirectoryName(archive) ?? "", archive);
					return;
				}
				string directoryName = Path.GetDirectoryName(Path.GetFullPath(CurrentFolder).TrimEnd(Path.DirectorySeparatorChar));
				if (string.IsNullOrEmpty(directoryName))
				{
					StatusText = "親フォルダーはありません";
				}
				else
				{
					LoadFolder(directoryName);
				}
			}
		}
		catch
		{
		}
	}

	public void GoToFirstSubFolder()
	{
		try
		{
			if (string.IsNullOrEmpty(CurrentFolder))
			{
				return;
			}
			string text = Directory.EnumerateDirectories(CurrentFolder).Where(delegate(string d)
			{
				try
				{
					return (new DirectoryInfo(d).Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0;
				}
				catch
				{
					return false;
				}
			}).OrderBy<string, string>((string d) => d, ArchiveService.Natural)
				.FirstOrDefault();
			if (text == null)
			{
				StatusText = "サブフォルダーはありません";
			}
			else
			{
				LoadFolder(text);
			}
		}
		catch
		{
		}
	}

	public void ShowInExplorer()
	{
		if (SelectedFile == null)
		{
			return;
		}
		try
		{
			// 圧縮ファイルの中では、一時フォルダーではなく圧縮ファイルそのものを示す
			string target = (_mounts.Count > 0) ? _mounts[0].ArchivePath : SelectedFile.FullPath;
			Process.Start("explorer.exe", "/select,\"" + target + "\"");
		}
		catch
		{
		}
	}

	public void CopyPathToClipboard()
	{
		if (SelectedFile == null)
		{
			return;
		}
		try
		{
			string path = ToDisplayPath(SelectedFile.FullPath);
			System.Windows.Clipboard.SetText(path);
			StatusText = "パスをコピーしました: " + path;
		}
		catch
		{
		}
	}

	public void ClearExifData()
	{
		if (SelectedFile == null)
		{
			return;
		}
		if (IsInArchive)
		{
			StatusText = "圧縮ファイルの中のファイルは、EXIF を消去できません";
			return;
		}
		if (!ExifService.CanEditFile(SelectedFile.FullPath))
		{
			System.Windows.MessageBox.Show("EXIFの消去はJPEGまたはTIFF形式のみ対応しています。", "EXIF消去", MessageBoxButton.OK, MessageBoxImage.Asterisk);
		}
		else if (System.Windows.MessageBox.Show("EXIF情報を消去しますか？（画像の向きと色プロファイルは残します）\n（元ファイルは _backup として自動保存されます）\n\n" + SelectedFile.FileName, "EXIF消去の確認", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
		{
			if (_exifService.ClearExif(SelectedFile.FullPath, out string error))
			{
				StatusText = "EXIF情報を消去しました（バックアップ作成済み）";
				LoadExif(SelectedFile.FullPath);
			}
			else
			{
				System.Windows.MessageBox.Show(error ?? "EXIF消去に失敗しました。", "エラー", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			}
		}
	}

	public void DeleteCurrentFile()
	{
		if (SelectedFile == null)
		{
			return;
		}
		if (IsInArchive)
		{
			StatusText = "圧縮ファイルの中のファイルは削除できません";
			return;
		}
		string fullPath = SelectedFile.FullPath;
		if (System.Windows.MessageBox.Show("このファイルをごみ箱へ移動しますか？\n" + Path.GetFileName(fullPath), "削除の確認", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
		{
			return;
		}
		try
		{
			MarkExifClean();
			int num = Thumbnails.IndexOf(SelectedFile);
			FileSystem.DeleteFile(fullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
			Thumbnails.RemoveAt(num);
			if (Thumbnails.Count > 0)
			{
				SelectedFile = Thumbnails[Math.Min(num, Thumbnails.Count - 1)];
			}
			else
			{
				SelectedFile = null;
				CurrentBitmap = null;
				ExifEntries.Clear();
			}
			StatusText = "ごみ箱へ移動しました: " + Path.GetFileName(fullPath);
		}
		catch (Exception ex)
		{
			System.Windows.MessageBox.Show("削除に失敗しました:\n" + ex.Message, "エラー", MessageBoxButton.OK, MessageBoxImage.Exclamation);
		}
	}

	private void ToggleSlideShow()
	{
		if (IsSlideShowRunning)
		{
			_slideShowTimer.Stop();
			IsSlideShowRunning = false;
			return;
		}
		if (IsPageSlideShowRunning)
		{
			StopPageSlideShow();
		}
		_slideShowTimer.Start();
		IsSlideShowRunning = true;
	}

	private void ConvertCurrentFile()
	{
		if (SelectedFile != null)
		{
			// 圧縮ファイルの中から変換したものは、圧縮ファイルと同じフォルダーに保存する
			string? outputFolder = (_mounts.Count > 0) ? Path.GetDirectoryName(_mounts[0].ArchivePath) : null;
			new ConvertWindow(SelectedFile.FullPath, _conversionService, outputFolder, ToDisplayPath(SelectedFile.FullPath)).ShowDialog();
		}
	}

	private void SaveExif()
	{
		TrySaveExif();
	}

	private bool TrySaveExif()
	{
		if (SelectedFile == null || IsInArchive)
		{
			return false;
		}
		{
			ExifEditFields f = new ExifEditFields
			{
				Title = ExifTitle.Trim(),
				Author = ExifAuthor.Trim(),
				Keywords = ExifKeywords.Trim(),
				Comment = ExifComment.Trim(),
				Copyright = ExifCopyright.Trim(),
				DateTaken = ExifDateTaken.Trim()
			};
			if (_exifService.WriteEditableFields(SelectedFile.FullPath, f, out string error))
			{
				StatusText = "EXIFを保存しました（バックアップ作成済み）";
				LoadExif(SelectedFile.FullPath);
				return true;
			}
			System.Windows.MessageBox.Show(error ?? "EXIF保存に失敗しました。", "保存エラー", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return false;
		}
	}

	private void DeleteBackup()
	{
		if (SelectedFile != null && !IsInArchive)
		{
			string backupPath = ExifService.GetBackupPath(SelectedFile.FullPath);
			if (!File.Exists(backupPath))
			{
				StatusText = "バックアップファイルは存在しません";
			}
			else if (System.Windows.MessageBox.Show("バックアップを削除しますか？\n" + backupPath, "確認", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
			{
				try
				{
					File.Delete(backupPath);
					StatusText = "バックアップを削除しました";
				}
				catch (Exception ex)
				{
					System.Windows.MessageBox.Show(ErrorMessages.Describe(ex, "バックアップを削除"), "エラー", MessageBoxButton.OK, MessageBoxImage.Exclamation);
				}
			}
		}
	}

	private static long GetFileSizeSafe(string path)
	{
		try
		{
			return new FileInfo(path).Length;
		}
		catch
		{
			return long.MaxValue;
		}
	}

	public void HandleFileDrop(string[] files)
	{
		if (files.Length != 0)
		{
			string text = files[0];
			if (Directory.Exists(text))
			{
				LoadFolder(text);
			}
			else if (File.Exists(text))
			{
				LoadFolder(Path.GetDirectoryName(text), text);
			}
		}
	}

	private void OnChanged([CallerMemberName] string? name = null)
	{
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
		if (name == "LeftBitmap")
		{
			OnChanged("DisplayLeftBitmap");
		}
		else if (name == "RightBitmap")
		{
			OnChanged("DisplayRightBitmap");
		}
	}

	private void RotateBy(double degrees)
	{
		// キーやメニューからも呼ばれるので、回せない表示（動画・3D など）では何もしない
		if (!CanRotate)
		{
			return;
		}
		double num = (AdjustAngle + degrees) % 360.0;
		if (num > 180.0)
		{
			num -= 360.0;
		}
		else if (num <= -180.0)
		{
			num += 360.0;
		}
		AdjustAngle = num;
	}

	private void ResetAdjustments()
	{
		AdjustBrightness = 0.0;
		AdjustContrast = 0.0;
		AdjustAngle = 0.0;
	}

	private BitmapSource? ToDisplayBitmap(BitmapSource? bitmap)
	{
		if (bitmap == null)
		{
			return null;
		}
		if (bitmap == _adjustedSource && _adjustedResult != null)
		{
			return _adjustedResult;
		}
		if (bitmap == _adjustedSource2 && _adjustedResult2 != null)
		{
			return _adjustedResult2;
		}
		return bitmap;
	}

	private void ScheduleAdjust()
	{
		_adjustTimer.Stop();
		_adjustTimer.Start();
	}

	private async void RefreshAdjustedBitmaps()
	{
		if (_adjustRunning)
		{
			_adjustDirty = true;
			return;
		}
		_adjustRunning = true;
		try
		{
			do
			{
				_adjustDirty = false;
				double brightness = AdjustBrightness;
				double contrast = AdjustContrast;
				BitmapSource source = CurrentBitmap;
				BitmapSource source2 = CurrentBitmap2;
				BitmapSource result = null;
				BitmapSource result2 = null;
				if (!ImageAdjustService.IsNeutral(brightness, contrast))
				{
					(result, result2) = await Task.Run(() => (source == null ? null : ImageAdjustService.Apply(source, brightness, contrast), source2 == null ? null : ImageAdjustService.Apply(source2, brightness, contrast)));
				}
				_adjustedSource = source;
				_adjustedResult = result;
				_adjustedSource2 = source2;
				_adjustedResult2 = result2;
				OnChanged("DisplayLeftBitmap");
				OnChanged("DisplayRightBitmap");
			}
			while (_adjustDirty);
		}
		catch (Exception ex)
		{
			StatusText = "表示調整を適用できませんでした: " + ex.Message;
		}
		finally
		{
			_adjustRunning = false;
		}
	}
}
