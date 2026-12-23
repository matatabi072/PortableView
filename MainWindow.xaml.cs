using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using PortableView.Models;
using PortableView.Services;
using PortableView.ViewModels;
using PortableView.Views;
using SharpVectors.Converters;

namespace PortableView;

public partial class MainWindow : Window
{
	private readonly MainViewModel _vm;

	private readonly SettingsService _settings;

	private readonly ThemeService _themeService = new ThemeService();

	private readonly AppSettings _appSettings;

	private double _leftWidth = 220.0;

	private double _rightWidth = 260.0;

	private double _adjustWidth = 240.0;

	private bool _autoFit = true;

	private bool _settingZoom;

	private FolderTreeModel _tree = null!;

	private bool _contentRendered;

	private bool _treeSyncPending;

	private bool _treeSyncScheduled;

	private FolderNode? _followNode;

	private bool _followActive;

	private FolderNode? _anchorNode;

	private double _anchorRel;

	private bool _anchorHadFocus;

	private bool _suppressTreeSelection;

	private bool _isPanning;

	private Point _panStart;

	private double _panScrollH;

	private double _panScrollV;


	private FolderNode? _blinkNode;

	private ScrollViewer? _treeScroll;

	private Dictionary<string, string> _keyBindings = new Dictionary<string, string>();

	private readonly Dictionary<(ModifierKeys, Key), string> _keyLookup = new Dictionary<(ModifierKeys, Key), string>();

	private readonly DispatcherTimer _mediaTimer = new DispatcherTimer
	{
		Interval = TimeSpan.FromMilliseconds(250.0)
	};

	private bool _mediaTimerHooked;

	private bool _mediaSeeking;

	private bool _mediaLoop;

	private double? _seekTarget;

	private int _seekWaitTicks;

	public MainWindow()
	{
		_settings = new SettingsService();
		_appSettings = _settings.Load();
		_vm = new MainViewModel();
		bool flag = _themeService.IsDarkMode(_appSettings.Theme);
		_vm.IsDarkTheme = flag;
		_themeService.Apply(flag);
		InitializeComponent();
		base.DataContext = _vm;
		ThemeService.ApplyTitleBar(this);
		SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
		base.Closed += delegate
		{
			SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
			// 圧縮ファイルの中身を取り出した一時フォルダーを消す
			_vm.CloseAllArchives();
		};
		// 前回の異常終了などで残った一時フォルダーを消す
		ArchiveFolderService.CleanupStale();
		base.Width = _appSettings.WindowWidth;
		base.Height = _appSettings.WindowHeight;
		if (!double.IsNaN(_appSettings.WindowLeft) && !double.IsNaN(_appSettings.WindowTop))
		{
			base.WindowStartupLocation = WindowStartupLocation.Manual;
			base.Left = _appSettings.WindowLeft;
			base.Top = _appSettings.WindowTop;
		}
		if (_appSettings.WindowMaximized)
		{
			base.WindowState = WindowState.Maximized;
		}
		_leftWidth = Math.Max(_appSettings.LeftPanelWidth, 100.0);
		_rightWidth = Math.Max(_appSettings.RightPanelWidth, 120.0);
		_vm.LeftPanelVisible = _appSettings.LeftPanelVisible;
		_vm.ExifPanelVisible = _appSettings.ExifPanelVisible;
		_adjustWidth = Math.Max(_appSettings.AdjustPanelWidth, 120.0);
		_vm.AdjustPanelVisible = _appSettings.AdjustPanelVisible;
		_vm.IsFolderMode = _appSettings.FolderMode;
		_vm.ExpandTreeToFolder = _appSettings.ExpandTreeToFolder;
		_vm.HideDuplicateNames = _appSettings.HideDuplicateNames;
		_vm.SlideShowInterval = _appSettings.SlideShowIntervalMs;
		_vm.WheelAction = _appSettings.WheelAction;
		_vm.WheelShiftAction = _appSettings.WheelShiftAction;
		_vm.XButtonAction = _appSettings.MouseXButtonAction;
		_vm.DoubleClickAction = _appSettings.DoubleClickAction;
		_vm.MiddleClickAction = _appSettings.MiddleClickAction;
		_vm.ViewerBackground = _appSettings.ViewerBackground;
		_vm.StartupZoom = _appSettings.StartupZoom;
		_vm.PdfRenderWidth = _appSettings.PdfRenderWidth;
		_vm.ThumbnailSize = _appSettings.ThumbnailSize;
		_vm.IsRightBinding = _appSettings.RightBinding;
		_vm.IsSpreadMode = _appSettings.SpreadMode;
		foreach (string favorite in _appSettings.Favorites)
		{
			_vm.Favorites.Add(favorite);
		}
		_vm.MediaVolume = _appSettings.MediaVolume;
		LoadKeyBindings();
		ApplyViewerBackground();
		if (_vm.StartupZoom == "Remember")
		{
			_autoFit = false;
			_settingZoom = true;
			_vm.Zoom = Math.Clamp(_appSettings.LastZoom, 0.05, 10.0);
			_settingZoom = false;
		}
		UpdatePanelLayout();
		InitTreeModel();
		RequestTreeSync();
		_vm.PropertyChanged += Vm_PropertyChanged;
		InitModelViewer();
		_vm.FitRequested += delegate
		{
			_autoFit = true;
			FitToWindow();
		};
		ImageScroller.SizeChanged += delegate
		{
			if (_autoFit)
			{
				FitToWindow();
			}
		};
		string text = Program.StartupArgs.FirstOrDefault((string a) => File.Exists(a) || Directory.Exists(a));
		if (text != null)
		{
			if (Directory.Exists(text))
			{
				_vm.LoadFolder(text);
			}
			else
			{
				_vm.LoadFolder(Path.GetDirectoryName(Path.GetFullPath(text)), text);
			}
		}
		else if (!string.IsNullOrEmpty(_appSettings.LastFolder) && Directory.Exists(_appSettings.LastFolder))
		{
			string selectPath = (File.Exists(_appSettings.LastFile) ? _appSettings.LastFile : null);
			_vm.LoadFolder(_appSettings.LastFolder, selectPath);
		}
	}

	private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		string propertyName = e.PropertyName;
		if (propertyName == null)
		{
			return;
		}
		if (propertyName == "AdjustPanelVisible")
		{
			UpdatePanelLayout();
			return;
		}
		if (propertyName == "DisplayLeftBitmap" || propertyName == "DisplayRightBitmap")
		{
			UpdateImageSizes();
			return;
		}
		if (propertyName == "CurrentModel")
		{
			SetViewerModel(_vm.CurrentModel);
			return;
		}
		if (propertyName == "AdjustAngle")
		{
			if (_autoFit)
			{
				FitToWindow();
			}
			return;
		}
		string startupZoom;
		switch (propertyName.Length)
		{
		case 13:
			switch (propertyName[7])
			{
			default:
				return;
			case 'B':
				break;
			case 'F':
				if (propertyName == "CurrentFolder")
				{
					// Nothing is built while the tree is hidden (thumbnail tab); it is built when the folder tab opens.
					RequestTreeSync();
				}
				return;
			}
			if (!(propertyName == "CurrentBitmap"))
			{
				break;
			}
			goto IL_011e;
		case 16:
			switch (propertyName[0])
			{
			default:
				return;
			case 'V':
				if (propertyName == "ViewerBackground")
				{
					ApplyViewerBackground();
				}
				return;
			case 'C':
				if (propertyName == "CurrentMediaPath")
				{
					LoadMedia(_vm.CurrentMediaPath);
				}
				return;
			case 'L':
				if (!(propertyName == "LeftPanelVisible"))
				{
					return;
				}
				break;
			case 'E':
				if (!(propertyName == "ExifPanelVisible"))
				{
					return;
				}
				break;
			}
			UpdatePanelLayout();
			break;
		case 14:
			if (!(propertyName == "CurrentBitmap2"))
			{
				break;
			}
			goto IL_011e;
		case 4:
			if (propertyName == "Zoom" && !_settingZoom)
			{
				_autoFit = false;
			}
			break;
		case 12:
			if (propertyName == "SelectedFile")
			{
				// Bring the tree back to the shown file's folder, even if it was collapsed or scrolled away.
				if (_vm.IsFolderMode && _vm.ExpandTreeToFolder)
				{
					RequestTreeSync();
				}
				break;
			}
			if (propertyName == "IsFolderMode" && _vm.IsFolderMode)
			{
				RequestTreeSync();
				base.Dispatcher.BeginInvoke((Func<bool>)(() => FolderTree.Focus()), DispatcherPriority.Input);
			}
			break;
		case 18:
			{
				if (propertyName == "ExpandTreeToFolder")
				{
					RequestTreeSync();
				}
				break;
			}
			IL_011e:
			startupZoom = _vm.StartupZoom;
			if (!(startupZoom == "Actual"))
			{
				if (!(startupZoom == "Remember"))
				{
					_autoFit = true;
					base.Dispatcher.BeginInvoke(new Action(FitToWindow), DispatcherPriority.Loaded);
				}
			}
			else
			{
				_autoFit = false;
				_settingZoom = true;
				_vm.Zoom = 1.0;
				_settingZoom = false;
			}
			break;
		}
	}

	/// <summary>
	/// 画像を「等倍」で画面の画素と 1 対 1 に表示する大きさ。画像ファイルの DPI（スマホ写真は 72 など）と
	/// Windows の表示倍率の影響を受けないよう、画素数を画面の倍率で割った値にする
	/// </summary>
	private Size ImageDisplaySize(BitmapSource? bitmap)
	{
		if (bitmap == null)
		{
			return Size.Empty;
		}
		DpiScale dpi = VisualTreeHelper.GetDpi(this);
		double num = ((dpi.DpiScaleX > 0.0) ? dpi.DpiScaleX : 1.0);
		double num2 = ((dpi.DpiScaleY > 0.0) ? dpi.DpiScaleY : 1.0);
		return new Size((double)bitmap.PixelWidth / num, (double)bitmap.PixelHeight / num2);
	}

	private void UpdateImageSizes()
	{
		SetImageSize(MainImage, _vm.DisplayLeftBitmap);
		SetImageSize(MainImage2, _vm.DisplayRightBitmap);
		void SetImageSize(Image image, BitmapSource? bitmap)
		{
			Size size = ImageDisplaySize(bitmap);
			image.Width = (size.IsEmpty ? double.NaN : size.Width);
			image.Height = (size.IsEmpty ? double.NaN : size.Height);
		}
	}

	protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
	{
		base.OnDpiChanged(oldDpi, newDpi);
		// 表示倍率の違う画面へ移ったときも等倍の大きさを保つ
		UpdateImageSizes();
		if (_autoFit)
		{
			FitToWindow();
		}
	}

	private void FitToWindow()
	{
		if (_vm.IsModelMode)
		{
			_modelViewer?.ResetView();
			return;
		}
		BitmapSource leftBitmap = _vm.LeftBitmap;
		BitmapSource rightBitmap = _vm.RightBitmap;
		Size size = ImageDisplaySize(leftBitmap);
		Size size2 = ImageDisplaySize(rightBitmap);
		double num = (size.IsEmpty ? 0.0 : size.Width) + (size2.IsEmpty ? 0.0 : size2.Width) + (double)((leftBitmap != null && rightBitmap != null) ? 4 : 0);
		double num2 = Math.Max(size.IsEmpty ? 0.0 : size.Height, size2.IsEmpty ? 0.0 : size2.Height);
		if (!(num <= 0.0) && !(num2 <= 0.0))
		{
			double num3 = ImageScroller.ActualWidth - 4.0;
			double num4 = ImageScroller.ActualHeight - 4.0;
			if (!(num3 <= 0.0) && !(num4 <= 0.0))
			{
				double num5 = _vm.AdjustAngle * Math.PI / 180.0;
				double num6 = Math.Abs(Math.Cos(num5));
				double num7 = Math.Abs(Math.Sin(num5));
				double num8 = num * num6 + num2 * num7;
				double num9 = num * num7 + num2 * num6;
				_settingZoom = true;
				_vm.Zoom = Math.Min(num3 / num8, num4 / num9);
				_settingZoom = false;
			}
		}
	}

	private void UpdatePanelLayout()
	{
		Visibility visibility;
		if (_vm.LeftPanelVisible)
		{
			LeftColumn.MinWidth = 100.0;
			LeftColumn.Width = new GridLength(Math.Max(_leftWidth, 100.0));
			LeftSplitCol.Width = new GridLength(4.0);
			Grid leftPanel = LeftPanel;
			visibility = (LeftSplitter.Visibility = Visibility.Visible);
			leftPanel.Visibility = visibility;
		}
		else
		{
			if (LeftColumn.ActualWidth > 0.0)
			{
				_leftWidth = LeftColumn.ActualWidth;
			}
			LeftColumn.MinWidth = 0.0;
			LeftColumn.Width = new GridLength(0.0);
			LeftSplitCol.Width = new GridLength(0.0);
			Grid leftPanel2 = LeftPanel;
			visibility = (LeftSplitter.Visibility = Visibility.Collapsed);
			leftPanel2.Visibility = visibility;
		}
		if (_vm.AdjustPanelVisible)
		{
			AdjustColumn.MinWidth = 120.0;
			AdjustColumn.Width = new GridLength(Math.Max(_adjustWidth, 120.0));
			AdjustSplitCol.Width = new GridLength(4.0);
			Grid adjustPanel = AdjustPanel;
			visibility = (AdjustSplitter.Visibility = Visibility.Visible);
			adjustPanel.Visibility = visibility;
		}
		else
		{
			if (AdjustColumn.ActualWidth > 0.0)
			{
				_adjustWidth = AdjustColumn.ActualWidth;
			}
			AdjustColumn.MinWidth = 0.0;
			AdjustColumn.Width = new GridLength(0.0);
			AdjustSplitCol.Width = new GridLength(0.0);
			Grid adjustPanel2 = AdjustPanel;
			visibility = (AdjustSplitter.Visibility = Visibility.Collapsed);
			adjustPanel2.Visibility = visibility;
		}
		if (_vm.ExifPanelVisible)
		{
			RightColumn.MinWidth = 120.0;
			RightColumn.Width = new GridLength(Math.Max(_rightWidth, 120.0));
			RightSplitCol.Width = new GridLength(4.0);
			Grid exifPanel = ExifPanel;
			visibility = (RightSplitter.Visibility = Visibility.Visible);
			exifPanel.Visibility = visibility;
			return;
		}
		if (RightColumn.ActualWidth > 0.0)
		{
			_rightWidth = RightColumn.ActualWidth;
		}
		RightColumn.MinWidth = 0.0;
		RightColumn.Width = new GridLength(0.0);
		RightSplitCol.Width = new GridLength(0.0);
		Grid exifPanel2 = ExifPanel;
		visibility = (RightSplitter.Visibility = Visibility.Collapsed);
		exifPanel2.Visibility = visibility;
	}

	private void InitTreeModel()
	{
		_tree = new FolderTreeModel(base.Dispatcher);
		_tree.RowsChanging += Tree_RowsChanging;
		_tree.RowsChanged += Tree_RowsChanged;
		FolderTree.ItemsSource = _tree.Rows;
		base.ContentRendered += delegate
		{
			_contentRendered = true;
			if (_treeSyncPending)
			{
				ScheduleTreeSync();
			}
		};
	}

	// Tree work runs only while the folder tab is shown, and not before the window and image are first drawn.
	private void RequestTreeSync()
	{
		if (!_vm.IsFolderMode)
		{
			return;
		}
		_treeSyncPending = true;
		if (_contentRendered)
		{
			ScheduleTreeSync();
		}
	}

	private void ScheduleTreeSync()
	{
		if (_treeSyncScheduled)
		{
			return;
		}
		_treeSyncScheduled = true;
		base.Dispatcher.BeginInvoke(new Action(DoTreeSync), DispatcherPriority.Background);
	}

	private void DoTreeSync()
	{
		_treeSyncScheduled = false;
		if (!_treeSyncPending)
		{
			return;
		}
		_treeSyncPending = false;
		if (!_vm.IsFolderMode)
		{
			return;
		}
		_tree.RequestDrives();
		if (_vm.ExpandTreeToFolder)
		{
			ExpandTreeToCurrentFolder();
		}
		else
		{
			_tree.PruneExtras(_vm.CurrentFolder, _vm.ArchiveMounts);
			_tree.EnsureArchiveRows(_vm.CurrentFolder, _vm.ArchiveMounts);
			RestoreTreeIndicator();
		}
	}

	private void ExpandTreeToCurrentFolder()
	{
		// While the path is added, keep the top row in place; afterwards keep the current folder in place.
		_followActive = false;
		FolderNode? node = _tree.EnsurePath(_vm.CurrentFolder, _vm.ArchiveMounts);
		if (node == null)
		{
			RestoreTreeIndicator();
			return;
		}
		_followNode = node;
		_followActive = true;
		RestoreTreeIndicator();
		// Background priority: the rows added above must be laid out first.
		base.Dispatcher.BeginInvoke(new Action(ScrollTreeToFollow), DispatcherPriority.Background);
	}

	// Current folder visible: select it. Hidden under a collapsed folder (or not listed yet): blink that folder instead.
	private void RestoreTreeIndicator()
	{
		var (node, exact) = _tree.FindDeepest(_vm.CurrentFolder, _vm.ArchiveMounts);
		FolderNode? target = null;
		FolderNode? blink = null;
		if (node != null)
		{
			FolderNode? collapsed = FolderTreeModel.OutermostCollapsedAncestor(node);
			if (exact && collapsed == null)
			{
				target = node;
			}
			else
			{
				blink = collapsed ?? node;
			}
		}
		SetTreeBlink(blink);
		_suppressTreeSelection = true;
		try
		{
			FolderTree.SelectedItem = target;
		}
		finally
		{
			_suppressTreeSelection = false;
		}
	}

	private void SetTreeBlink(FolderNode? node)
	{
		if (_blinkNode == node)
		{
			return;
		}
		if (_blinkNode != null)
		{
			_blinkNode.IsBlinking = false;
		}
		_blinkNode = node;
		if (node != null)
		{
			node.IsBlinking = true;
		}
	}

	private void Tree_RowsChanging()
	{
		_anchorNode = null;
		_anchorHadFocus = FolderTree.IsKeyboardFocusWithin;
		ScrollViewer? sv = GetTreeScrollViewer();
		if (sv == null || !FolderTree.IsVisible || _tree.Rows.Count == 0)
		{
			return;
		}
		if (_followActive && _followNode != null)
		{
			int f = _tree.Rows.IndexOf(_followNode);
			if (f >= 0)
			{
				_anchorNode = _followNode;
				_anchorRel = f - sv.VerticalOffset;
				return;
			}
		}
		for (int i = Math.Min((int)sv.VerticalOffset, _tree.Rows.Count - 1); i >= 0; i--)
		{
			if (!_tree.Rows[i].IsPlaceholder)
			{
				_anchorNode = _tree.Rows[i];
				_anchorRel = i - sv.VerticalOffset;
				return;
			}
		}
	}

	private void Tree_RowsChanged()
	{
		RestoreTreeIndicator();
		if (_anchorNode != null)
		{
			int i = _tree.Rows.IndexOf(_anchorNode);
			ScrollViewer? sv = GetTreeScrollViewer();
			if (i >= 0 && sv != null)
			{
				sv.ScrollToVerticalOffset(Math.Max(0.0, i - _anchorRel));
				FolderTree.UpdateLayout();
			}
			_anchorNode = null;
		}
		if (_anchorHadFocus && !FolderTree.IsKeyboardFocusWithin)
		{
			FolderTree.Focus();
		}
	}

	private ScrollViewer? GetTreeScrollViewer()
	{
		return _treeScroll ?? (_treeScroll = FindVisualChild<ScrollViewer>(FolderTree));
	}

	private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
	{
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
		{
			DependencyObject child = VisualTreeHelper.GetChild(root, i);
			if (child is T result)
			{
				return result;
			}
			T val = FindVisualChild<T>(child);
			if (val != null)
			{
				return val;
			}
		}
		return null;
	}

	private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
	{
		while (d != null)
		{
			if (d is T result)
			{
				return result;
			}
			d = (d is Visual) ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
		}
		return null;
	}

	// Rows are uniform and scrolled by item, so the offset is a row index: centre the current folder's row.
	private void ScrollTreeToFollow()
	{
		FolderNode? target = _followNode;
		ScrollViewer? sv = GetTreeScrollViewer();
		if (target == null || !_followActive || sv == null || !FolderTree.IsVisible)
		{
			return;
		}
		int idx = _tree.Rows.IndexOf(target);
		if (idx < 0)
		{
			return;
		}
		FolderTree.UpdateLayout();
		double vp = Math.Max(1.0, sv.ViewportHeight);
		if (idx < sv.VerticalOffset || idx + 1 > sv.VerticalOffset + vp)
		{
			sv.ScrollToVerticalOffset(Math.Max(0.0, idx - Math.Floor((vp - 1.0) / 2.0)));
			FolderTree.UpdateLayout();
		}
		// Deep folders are indented past the panel edge; keep the start of the name in view.
		if (FolderTree.ItemContainerGenerator.ContainerFromItem(target) is ListBoxItem item && item.Template?.FindName("Bd", item) is FrameworkElement header && header.IsDescendantOf(sv))
		{
			Point p = header.TransformToAncestor(sv).Transform(new Point(0.0, 0.0));
			if (p.X < 0.0 || p.X > sv.ViewportWidth - 60.0)
			{
				sv.ScrollToHorizontalOffset(Math.Max(0.0, sv.HorizontalOffset + p.X - 20.0));
			}
		}
	}

	private void ToggleTreeNode(FolderNode node)
	{
		// The user is working in the tree: keep the rows they look at in place.
		_followActive = false;
		_tree.Toggle(node);
		if (!_vm.ExpandTreeToFolder)
		{
			// 圧縮ファイルのあるフォルダーを開いたら、その行を出す
			_tree.EnsureArchiveRows(_vm.CurrentFolder, _vm.ArchiveMounts);
		}
	}

	// The row handles the left button itself. If the list handled it, it would capture the mouse and
	// select every row the pointer is dragged over (opening each folder); the old tree did not do that.
	private void FolderRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		if (!(sender is ListBoxItem { DataContext: FolderNode node } item) || node.IsPlaceholder)
		{
			return;
		}
		e.Handled = true;
		if (FindAncestor<ToggleButton>(e.OriginalSource as DependencyObject) != null)
		{
			// The arrow opens or closes the folder without selecting it, like the old tree.
			ToggleTreeNode(node);
			return;
		}
		item.Focus();
		FolderTree.SelectedItem = node;
	}

	private void FolderRow_MouseDoubleClick(object sender, MouseButtonEventArgs e)
	{
		if (FindAncestor<ToggleButton>(e.OriginalSource as DependencyObject) != null)
		{
			return;
		}
		if (sender is ListBoxItem { DataContext: FolderNode node } && !node.IsPlaceholder)
		{
			e.Handled = true;
			ToggleTreeNode(node);
		}
	}

	private void FolderTree_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_suppressTreeSelection || e.AddedItems.Count == 0)
		{
			return;
		}
		if (FolderTree.SelectedItem is FolderNode { IsPlaceholder: false } node)
		{
			SetTreeBlink(null);
			_vm.LoadFolder(node.Path);
		}
	}

	private void FolderTree_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
	{
		_followActive = false;
	}

	private void FolderTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		if (FindAncestor<ScrollBar>(e.OriginalSource as DependencyObject) != null)
		{
			_followActive = false;
		}
	}

	private void FolderTree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
	{
		// A list selects on right click, the old tree did not (it would open the folder).
		if (FindAncestor<ScrollBar>(e.OriginalSource as DependencyObject) == null)
		{
			e.Handled = true;
		}
	}

	private void FolderTree_PreviewKeyDown(object sender, KeyEventArgs e)
	{
		// ツリーでは「圧縮ファイルの中を開く」を効かせない（表示中の圧縮ファイルに思わず入らないよう、今までどおり何もしない）
		Key key = KeyBindingDefs.NormalizeKey((e.Key == Key.System) ? e.SystemKey : e.Key);
		ModifierKeys mods = Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Control | ModifierKeys.Shift);
		if (_keyLookup.TryGetValue((mods, key), out string? action) && action == "OpenArchive")
		{
			// そのキーが矢印などツリーで使うキーなら、ツリーの操作に回す。どちらにしても窓へは渡さない
			MoveInTree(e);
			e.Handled = true;
			return;
		}
		if (TryExecuteKey(e))
		{
			e.Handled = true;
			return;
		}
		MoveInTree(e);
	}

	private void MoveInTree(KeyEventArgs e)
	{
		// Keys not assigned to an action move like the old tree view.
		if (Keyboard.Modifiers != ModifierKeys.None)
		{
			return;
		}
		FolderRowCollection rows = _tree.Rows;
		if (rows.Count == 0)
		{
			return;
		}
		FolderNode? cur = (FolderTree.SelectedItem as FolderNode) ?? _blinkNode;
		int idx = (cur != null) ? rows.IndexOf(cur) : -1;
		int page = Math.Max(1, (int)(GetTreeScrollViewer()?.ViewportHeight ?? 10.0) - 1);
		int target = -1;
		switch (e.Key)
		{
		case Key.Up:
			target = Math.Max(0, idx - 1);
			break;
		case Key.Down:
			target = idx + 1;
			break;
		case Key.Prior:
			target = Math.Max(0, idx - page);
			break;
		case Key.Next:
			target = idx + page;
			break;
		case Key.Home:
			target = 0;
			break;
		case Key.End:
			target = rows.Count - 1;
			break;
		case Key.Left:
		case Key.Subtract:
			if (cur == null)
			{
				return;
			}
			if (cur.IsExpanded)
			{
				ToggleTreeNode(cur);
			}
			else if (e.Key == Key.Left && cur.Parent != null)
			{
				target = rows.IndexOf(cur.Parent);
			}
			break;
		case Key.Right:
		case Key.Add:
			if (cur == null)
			{
				return;
			}
			if (!cur.IsExpanded)
			{
				if (cur.HasChildren)
				{
					ToggleTreeNode(cur);
				}
			}
			else if (e.Key == Key.Right && idx >= 0 && idx + 1 < rows.Count && rows[idx + 1].Parent == cur && !rows[idx + 1].IsPlaceholder)
			{
				target = idx + 1;
			}
			break;
		default:
			return;
		}
		e.Handled = true;
		if (target < 0)
		{
			return;
		}
		target = Math.Clamp(target, 0, rows.Count - 1);
		while (target > 0 && rows[target].IsPlaceholder)
		{
			target--;
		}
		_followActive = false;
		FolderNode row = rows[target];
		FolderTree.ScrollIntoView(row);
		FolderTree.SelectedItem = row;
	}

	private void TabThumbs_Click(object sender, RoutedEventArgs e)
	{
		_vm.IsFolderMode = false;
	}

	private void TabFolders_Click(object sender, RoutedEventArgs e)
	{
		_vm.IsFolderMode = true;
	}

	private void DupHide_Click(object sender, RoutedEventArgs e)
	{
		_vm.HideDuplicatesNow();
		SaveSettings();
	}

	private void DupShow_Click(object sender, RoutedEventArgs e)
	{
		_vm.HideDuplicateNames = false;
		SaveSettings();
	}

	private void Window_Drop(object sender, DragEventArgs e)
	{
		if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
		{
			_vm.HandleFileDrop(files);
		}
	}

	private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
	{
		int num = e.ChangedButton switch
		{
			MouseButton.XButton1 => -1, 
			MouseButton.XButton2 => 1, 
			_ => 0, 
		};
		if (num == 0)
		{
			return;
		}
		string xButtonAction = _vm.XButtonAction;
		if (!(xButtonAction == "Page"))
		{
			if (!(xButtonAction == "Folder"))
			{
				goto IL_0088;
			}
			_vm.GoToSiblingFolder(num);
		}
		else
		{
			if (!_vm.IsPagedMode)
			{
				goto IL_0088;
			}
			((num < 0) ? _vm.PdfPrevPageCommand : _vm.PdfNextPageCommand).Execute(null);
		}
		goto IL_00a4;
		IL_0088:
		if (num < 0)
		{
			_vm.PreviousFile();
		}
		else
		{
			_vm.NextFile();
		}
		goto IL_00a4;
		IL_00a4:
		e.Handled = true;
	}

	private void LoadKeyBindings()
	{
		_keyBindings = KeyBindingDefs.All.ToDictionary((KeyBindingDef d) => d.Id, (KeyBindingDef d) => d.Default);
		foreach (KeyValuePair<string, string> keyBinding in _appSettings.KeyBindings)
		{
			if (_keyBindings.ContainsKey(keyBinding.Key))
			{
				_keyBindings[keyBinding.Key] = keyBinding.Value;
			}
		}
		BuildKeyLookup();
	}

	private void BuildKeyLookup()
	{
		_keyLookup.Clear();
		foreach (KeyValuePair<string, string> keyBinding in _keyBindings)
		{
			keyBinding.Deconstruct(out var key, out var value);
			string value2 = key;
			string[] array = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			for (int i = 0; i < array.Length; i++)
			{
				if (KeyBindingDefs.TryParseGesture(array[i], out var mods, out var key2))
				{
					_keyLookup[(mods, key2)] = value2;
				}
			}
		}
		// 「中をフォルダーのように開く」の案内に、今の設定のキーを出す（割り当てが無ければ出さない）
		string open = _keyBindings.TryGetValue("OpenArchive", out string? g) ? g : "";
		List<string> valid = open.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where((string s) => KeyBindingDefs.TryParseGesture(s, out _, out _)).ToList();
		_vm.OpenArchiveKeyText = (valid.Count > 0) ? KeyBindingDefs.ToDisplay(string.Join(",", valid)) : null;
	}

	private bool TryExecuteKey(KeyEventArgs e)
	{
		Key item = KeyBindingDefs.NormalizeKey((e.Key == Key.System) ? e.SystemKey : e.Key);
		ModifierKeys item2 = Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Control | ModifierKeys.Shift);
		if (_keyLookup.TryGetValue((item2, item), out string value))
		{
			ExecuteAction(value);
			return true;
		}
		return false;
	}

	private void Window_KeyDown(object sender, KeyEventArgs e)
	{
		if (!(e.OriginalSource is TextBoxBase) && TryExecuteKey(e))
		{
			e.Handled = true;
		}
	}

	private void NavPanel_PreviewKeyDown(object sender, KeyEventArgs e)
	{
		if (TryExecuteKey(e))
		{
			e.Handled = true;
		}
	}

	private void ExecuteAction(string id)
	{
		if (id == null)
		{
			return;
		}
		if (id == "RotateLeft" || id == "RotateRight")
		{
			(id == "RotateLeft" ? _vm.RotateLeftCommand : _vm.RotateRightCommand).Execute(null);
			return;
		}
		switch (id.Length)
		{
		case 8:
			switch (id[0])
			{
			case 'N':
				if (id == "NextFile")
				{
					_vm.NextFile();
				}
				break;
			case 'P':
				if (id == "PrevFile")
				{
					_vm.PreviousFile();
				}
				break;
			case 'L':
				if (id == "LastFile")
				{
					_vm.GoToLastFile();
				}
				break;
			case 'O':
				if (id == "OpenFile")
				{
					_vm.OpenFileCommand.Execute(null);
				}
				break;
			case 'C':
				if (id == "CopyPath")
				{
					_vm.CopyPathToClipboard();
				}
				break;
			}
			break;
		case 9:
			switch (id[0])
			{
			case 'F':
				if (id == "FirstFile")
				{
					_vm.GoToFirstFile();
				}
				break;
			case 'C':
				if (id == "ClearExif")
				{
					_vm.ClearExifData();
				}
				break;
			}
			break;
		case 10:
			switch (id[0])
			{
			case 'P':
				if (id == "PrevFolder")
				{
					_vm.GoToSiblingFolder(-1);
				}
				break;
			case 'N':
				if (id == "NextFolder")
				{
					_vm.GoToSiblingFolder(1);
				}
				break;
			case 'Z':
				if (!(id == "ZoomActual"))
				{
					if (id == "ZoomToggle")
					{
						ToggleZoomFit();
					}
				}
				else
				{
					_vm.Zoom = 1.0;
				}
				break;
			case 'F':
				if (id == "FullScreen")
				{
					StartFullSlideShow(this, new RoutedEventArgs());
				}
				break;
			case 'I':
				if (id == "IntervalUp")
				{
					_vm.AdjustSlideShowInterval(500);
					SaveSettings();
				}
				break;
			case 'D':
				if (id == "DeleteFile")
				{
					_vm.DeleteCurrentFile();
				}
				break;
			case 'O':
				if (id == "OpenFolder")
				{
					_vm.OpenFolderCommand.Execute(null);
				}
				break;
			}
			break;
		case 12:
			switch (id[1])
			{
			case 'a':
				if (id == "ParentFolder")
				{
					_vm.GoToParentFolder();
				}
				break;
			case 'd':
				if (id == "PdfFirstPage" && _vm.IsPagedMode)
				{
					_vm.PdfCurrentPage = 0;
				}
				break;
			case 'n':
				if (id == "IntervalDown")
				{
					_vm.AdjustSlideShowInterval(-500);
					SaveSettings();
				}
				break;
			}
			break;
		case 11:
			switch (id[3])
			{
			case 'e':
				if (id == "EnterFolder")
				{
					_vm.GoToFirstSubFolder();
				}
				break;
			case 'n':
				if (id == "OpenArchive")
				{
					_vm.EnterArchive();
				}
				break;
			case 'P':
				if (id == "PdfPrevPage" && _vm.IsPagedMode)
				{
					_vm.PdfPrevPageCommand.Execute(null);
				}
				break;
			case 'N':
				if (id == "PdfNextPage" && _vm.IsPagedMode)
				{
					_vm.PdfNextPageCommand.Execute(null);
				}
				break;
			case 'L':
				if (id == "PdfLastPage" && _vm.IsPagedMode)
				{
					_vm.PdfCurrentPage = _vm.PdfTotalPages - 1;
				}
				break;
			}
			break;
		case 7:
			switch (id[4])
			{
			case 'O':
				if (id == "ZoomOut")
				{
					_vm.ZoomOutCommand.Execute(null);
				}
				break;
			case 'F':
				if (id == "ZoomFit")
				{
					_autoFit = true;
					FitToWindow();
				}
				break;
			case 'e':
				if (id == "Convert" && _vm.ConvertCommand.CanExecute(null))
				{
					_vm.ConvertCommand.Execute(null);
				}
				break;
			}
			break;
		case 15:
			switch (id[6])
			{
			case 'h':
				if (id == "SlideShowToggle")
				{
					_vm.ToggleSlideShowCommand.Execute(null);
				}
				break;
			case 'L':
				if (id == "ToggleLeftPanel")
				{
					_vm.ToggleLeftPanelCommand.Execute(null);
				}
				break;
			case 'E':
				if (id == "ToggleExifPanel")
				{
					_vm.ToggleExifPanelCommand.Execute(null);
				}
				break;
			}
			break;
		case 14:
			switch (id[0])
			{
			case 'S':
				if (id == "ShowInExplorer")
				{
					_vm.ShowInExplorer();
				}
				break;
			case 'T':
				if (id == "ToggleTreeMode")
				{
					_vm.ToggleFolderModeCommand.Execute(null);
				}
				break;
			}
			break;
		case 6:
			if (id == "ZoomIn")
			{
				_vm.ZoomInCommand.Execute(null);
			}
			break;
		case 16:
			if (id == "ToggleDuplicates")
			{
				_vm.HideDuplicateNames = !_vm.HideDuplicateNames;
				_vm.StatusText = (_vm.HideDuplicateNames ? "同名ファイル: 小さい方のみ表示" : "同名ファイル: すべて表示");
				SaveSettings();
			}
			break;
		case 13:
			if (id == "ToggleBinding")
			{
				_vm.IsRightBinding = !_vm.IsRightBinding;
				_vm.StatusText = (_vm.IsRightBinding ? "綴じ方向: 右綴じ（右 → 左）" : "綴じ方向: 左綴じ（左 → 右）");
				SaveSettings();
			}
			break;
		}
	}

	private void OpenKeyBindings(object sender, RoutedEventArgs e)
	{
		KeyBindingsWindow keyBindingsWindow = new KeyBindingsWindow(_keyBindings)
		{
			Owner = this
		};
		if (keyBindingsWindow.ShowDialog() == true)
		{
			_keyBindings = keyBindingsWindow.Result;
			BuildKeyLookup();
			SaveSettings();
		}
	}

	private void Viewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
	{
		if (_vm.IsArchiveMode || _vm.IsMediaMode)
		{
			return;
		}
		bool num = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
		bool flag = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
		string text = (num ? "Zoom" : (flag ? _vm.WheelShiftAction : _vm.WheelAction));
		if (_vm.IsModelMode && text == "Zoom")
		{
			_modelViewer?.Zoom((e.Delta > 0) ? 1.15 : (1.0 / 1.15));
			e.Handled = true;
			return;
		}
		if (!(text == "Page"))
		{
			if (text == "File")
			{
				goto IL_00bd;
			}
			ZoomAtPoint((e.Delta > 0) ? 1.15 : 0.8695652173913044, e.GetPosition(ImageScroller));
		}
		else
		{
			if (!_vm.IsPagedMode)
			{
				goto IL_00bd;
			}
			((e.Delta > 0) ? _vm.PdfPrevPageCommand : _vm.PdfNextPageCommand).Execute(null);
		}
		goto IL_010f;
		IL_00bd:
		if (e.Delta > 0)
		{
			_vm.PreviousFile();
		}
		else
		{
			_vm.NextFile();
		}
		goto IL_010f;
		IL_010f:
		e.Handled = true;
	}

	private void ZoomAtPoint(double factor, Point cursorVp)
	{
		double zoom = _vm.Zoom;
		_autoFit = false;
		_vm.Zoom *= factor;
		double num = _vm.Zoom / zoom;
		if (!(Math.Abs(num - 1.0) < 1E-06))
		{
			double num2 = ImageScroller.HorizontalOffset + cursorVp.X;
			double num3 = ImageScroller.VerticalOffset + cursorVp.Y;
			double newX = num2 * num - cursorVp.X;
			double newY = num3 * num - cursorVp.Y;
			base.Dispatcher.BeginInvoke((Action)delegate
			{
				ImageScroller.ScrollToHorizontalOffset(newX);
				ImageScroller.ScrollToVerticalOffset(newY);
			}, DispatcherPriority.Loaded);
		}
	}

	private void ToggleZoomFit()
	{
		if (_vm.TryResetModelView())
		{
			return;
		}
		if (Math.Abs(_vm.Zoom - 1.0) < 0.01)
		{
			_autoFit = true;
			FitToWindow();
		}
		else
		{
			_vm.Zoom = 1.0;
		}
	}

	private void HandleViewerDoubleClick()
	{
		string doubleClickAction = _vm.DoubleClickAction;
		if (!(doubleClickAction == "ZoomToggle"))
		{
			if (doubleClickAction == "SlideShow")
			{
				StartFullSlideShow(this, new RoutedEventArgs());
			}
		}
		else
		{
			ToggleZoomFit();
		}
	}

	private void ImageScroller_MouseDown(object sender, MouseButtonEventArgs e)
	{
		Point position = e.GetPosition(ImageScroller);
		if (position.X > ImageScroller.ViewportWidth || position.Y > ImageScroller.ViewportHeight)
		{
			return;
		}
		if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
		{
			HandleViewerDoubleClick();
			e.Handled = true;
		}
		else if (e.ChangedButton == MouseButton.Middle && _vm.MiddleClickAction != "None")
		{
			switch (_vm.MiddleClickAction)
			{
			case "ActualSize":
				_vm.Zoom = 1.0;
				break;
			case "Fit":
				_autoFit = true;
				FitToWindow();
				break;
			case "FullScreen":
				StartFullSlideShow(this, new RoutedEventArgs());
				break;
			}
			e.Handled = true;
		}
		else if (e.MiddleButton == MouseButtonState.Pressed || e.LeftButton == MouseButtonState.Pressed)
		{
			_isPanning = true;
			_panStart = e.GetPosition(this);
			_panScrollH = ImageScroller.HorizontalOffset;
			_panScrollV = ImageScroller.VerticalOffset;
			ImageScroller.CaptureMouse();
			base.Cursor = Cursors.SizeAll;
			e.Handled = true;
		}
	}

	private void ImageScroller_MouseMove(object sender, MouseEventArgs e)
	{
		if (_isPanning)
		{
			Point position = e.GetPosition(this);
			ImageScroller.ScrollToHorizontalOffset(_panScrollH + (_panStart.X - position.X));
			ImageScroller.ScrollToVerticalOffset(_panScrollV + (_panStart.Y - position.Y));
		}
	}

	private void ImageScroller_MouseUp(object sender, MouseButtonEventArgs e)
	{
		_isPanning = false;
		ImageScroller.ReleaseMouseCapture();
		base.Cursor = Cursors.Arrow;
	}

	// 圧縮ファイルをダブルクリックすると、中をフォルダーのように開く
	private void ThumbItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
	{
		if (sender is ListBoxItem { DataContext: FileItem item } && (item.Type == FileType.Zip || item.Type == FileType.Rar))
		{
			e.Handled = true;
			_vm.EnterArchive(item);
		}
	}

	private void ArchiveEntries_MouseDoubleClick(object sender, MouseButtonEventArgs e)
	{
		e.Handled = true;
		_vm.EnterArchive();
	}

	private void ThumbnailList_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		// Follow the shown file even when the pointer rests on the list. Only a click in the list
		// itself is left alone, so the item under the pointer does not jump away mid-click.
		object selected = ThumbnailList.SelectedItem;
		if (selected != null && !(ThumbnailList.IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed))
		{
			ThumbnailList.ScrollIntoView(selected);
		}
	}

	private void StartFullSlideShow(object sender, RoutedEventArgs e)
	{
		List<string> list = (from f in _vm.Thumbnails
			where f.Type == FileType.Image || f.Type == FileType.Raw
			select f.FullPath).ToList();
		if (list.Count == 0)
		{
			MessageBox.Show("画像ファイルがありません。");
			return;
		}
		int num = ((_vm.SelectedFile != null) ? list.IndexOf(_vm.SelectedFile.FullPath) : 0);
		if (num < 0)
		{
			num = 0;
		}
		SlideShowWindow slideShowWindow = new SlideShowWindow(list, num, _vm.SlideShowInterval);
		slideShowWindow.Owner = this;
		slideShowWindow.ShowDialog();
	}

	private static Brush CreateCheckerBrush()
	{
		DrawingGroup obj = new DrawingGroup
		{
			Children = { (Drawing)new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0.0, 0.0, 16.0, 16.0))) }
		};
		SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(200, 200, 200));
		GeometryGroup geometry = new GeometryGroup
		{
			Children = 
			{
				(Geometry)new RectangleGeometry(new Rect(0.0, 0.0, 8.0, 8.0)),
				(Geometry)new RectangleGeometry(new Rect(8.0, 8.0, 8.0, 8.0))
			}
		};
		obj.Children.Add(new GeometryDrawing(brush, null, geometry));
		DrawingBrush drawingBrush = new DrawingBrush(obj);
		drawingBrush.TileMode = TileMode.Tile;
		drawingBrush.Viewport = new Rect(0.0, 0.0, 16.0, 16.0);
		drawingBrush.ViewportUnits = BrushMappingMode.Absolute;
		drawingBrush.Freeze();
		return drawingBrush;
	}

	private void ApplyViewerBackground()
	{
		switch (_vm.ViewerBackground)
		{
		case "White":
		{
			ViewerGrid.Background = Brushes.White;
			Border imageBacking7 = ImageBacking;
			Border imageBacking8 = ImageBacking2;
			Brush brush = (SvgBacking.Background = Brushes.White);
			Brush background = (imageBacking8.Background = brush);
			imageBacking7.Background = background;
			break;
		}
		case "Black":
		{
			ViewerGrid.Background = Brushes.Black;
			Border imageBacking5 = ImageBacking;
			Border imageBacking6 = ImageBacking2;
			Brush brush = (SvgBacking.Background = Brushes.Black);
			Brush background = (imageBacking6.Background = brush);
			imageBacking5.Background = background;
			break;
		}
		case "Checker":
		{
			Brush brush3 = CreateCheckerBrush();
			ViewerGrid.Background = brush3;
			Border imageBacking3 = ImageBacking;
			Border imageBacking4 = ImageBacking2;
			Brush brush = (SvgBacking.Background = brush3);
			Brush background = (imageBacking4.Background = brush);
			imageBacking3.Background = background;
			break;
		}
		default:
		{
			ViewerGrid.SetResourceReference(Control.BackgroundProperty, "ViewerBgBrush");
			Border imageBacking = ImageBacking;
			Border imageBacking2 = ImageBacking2;
			Brush brush = (SvgBacking.Background = Brushes.White);
			Brush background = (imageBacking2.Background = brush);
			imageBacking.Background = background;
			break;
		}
		}
	}

	private void WheelAction_Click(object sender, RoutedEventArgs e)
	{
		if (sender is MenuItem { Tag: string tag })
		{
			_vm.WheelAction = tag;
			SaveSettings();
		}
	}

	private void XButtonAction_Click(object sender, RoutedEventArgs e)
	{
		if (sender is MenuItem { Tag: string tag })
		{
			_vm.XButtonAction = tag;
			SaveSettings();
		}
	}

	private void DoubleClickAction_Click(object sender, RoutedEventArgs e)
	{
		if (sender is MenuItem { Tag: string tag })
		{
			_vm.DoubleClickAction = tag;
			SaveSettings();
		}
	}

	private void WheelShiftAction_Click(object sender, RoutedEventArgs e)
	{
		if (sender is MenuItem { Tag: string tag })
		{
			_vm.WheelShiftAction = tag;
			SaveSettings();
		}
	}

	private void MiddleClickAction_Click(object sender, RoutedEventArgs e)
	{
		if (sender is MenuItem { Tag: string tag })
		{
			_vm.MiddleClickAction = tag;
			SaveSettings();
		}
	}

	private void ViewerBg_Click(object sender, RoutedEventArgs e)
	{
		if (sender is MenuItem { Tag: string tag })
		{
			_vm.ViewerBackground = tag;
			SaveSettings();
		}
	}

	private void ThumbSize_Click(object sender, RoutedEventArgs e)
	{
		if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out var result))
		{
			_vm.ThumbnailSize = result;
			SaveSettings();
		}
	}

	private void StartupZoom_Click(object sender, RoutedEventArgs e)
	{
		if (sender is MenuItem { Tag: string tag })
		{
			_vm.StartupZoom = tag;
			SaveSettings();
		}
	}

	private void PdfRender_Click(object sender, RoutedEventArgs e)
	{
		if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out var result))
		{
			_vm.PdfRenderWidth = result;
			SaveSettings();
		}
	}

	private void BindingDir_Click(object sender, RoutedEventArgs e)
	{
		if (sender is MenuItem { Tag: string tag })
		{
			_vm.IsRightBinding = tag == "True";
			SaveSettings();
		}
	}

	private void Interval_Click(object sender, RoutedEventArgs e)
	{
		if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out var result))
		{
			_vm.SlideShowInterval = result;
			SaveSettings();
		}
	}

	private void IntervalCustom_Click(object sender, RoutedEventArgs e)
	{
		IntervalWindow intervalWindow = new IntervalWindow(_vm.SlideShowInterval)
		{
			Owner = this
		};
		if (intervalWindow.ShowDialog() == true)
		{
			_vm.SlideShowInterval = intervalWindow.IntervalMs;
			SaveSettings();
		}
	}

	private void LoadMedia(string? path)
	{
		if (!_mediaTimerHooked)
		{
			_mediaTimer.Tick += MediaTimer_Tick;
			_mediaTimerHooked = true;
		}
		if (string.IsNullOrEmpty(path))
		{
			_mediaTimer.Stop();
			MediaPlayer.Stop();
			MediaPlayer.Source = null;
		}
		else
		{
			MediaPlayer.Source = new Uri(path);
			MediaPlayer.Play();
			MediaPlayPauseBtn.Content = "⏸";
			_mediaTimer.Start();
		}
	}

	private void MediaTimer_Tick(object? sender, EventArgs e)
	{
		if (_mediaSeeking || !MediaPlayer.NaturalDuration.HasTimeSpan)
		{
			return;
		}
		TimeSpan timeSpan = MediaPlayer.NaturalDuration.TimeSpan;
		double totalSeconds = MediaPlayer.Position.TotalSeconds;
		double? seekTarget = _seekTarget;
		if (seekTarget.HasValue)
		{
			double valueOrDefault = seekTarget.GetValueOrDefault();
			if (!(Math.Abs(totalSeconds - valueOrDefault) <= 0.6) && ++_seekWaitTicks <= 8)
			{
				return;
			}
			_seekTarget = null;
		}
		MediaSeek.Maximum = timeSpan.TotalSeconds;
		MediaSeek.Value = totalSeconds;
		MediaTime.Text = Fmt(MediaPlayer.Position) + " / " + Fmt(timeSpan);
	}

	private void SeekTo(double seconds)
	{
		if (!(MediaPlayer.Source == null))
		{
			double value = (MediaPlayer.NaturalDuration.HasTimeSpan ? Math.Clamp(seconds, 0.0, MediaPlayer.NaturalDuration.TimeSpan.TotalSeconds) : Math.Max(0.0, seconds));
			MediaPlayer.Position = TimeSpan.FromSeconds(value);
			MediaSeek.Value = value;
			_seekTarget = value;
			_seekWaitTicks = 0;
			if (MediaPlayer.NaturalDuration.HasTimeSpan)
			{
				MediaTime.Text = Fmt(TimeSpan.FromSeconds(value)) + " / " + Fmt(MediaPlayer.NaturalDuration.TimeSpan);
			}
		}
	}

	private static string Fmt(TimeSpan t)
	{
		if (t.TotalHours >= 1.0)
		{
			return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
		}
		return $"{t.Minutes}:{t.Seconds:00}";
	}

	private void Media_Opened(object sender, RoutedEventArgs e)
	{
		if (MediaPlayer.NaturalDuration.HasTimeSpan)
		{
			TimeSpan timeSpan = MediaPlayer.NaturalDuration.TimeSpan;
			MediaSeek.Maximum = timeSpan.TotalSeconds;
			MediaTime.Text = "0:00 / " + Fmt(timeSpan);
		}
	}

	private void Media_Ended(object sender, RoutedEventArgs e)
	{
		if (_mediaLoop)
		{
			MediaPlayer.Position = TimeSpan.Zero;
			MediaPlayer.Play();
		}
		else
		{
			MediaPlayer.Pause();
			MediaPlayPauseBtn.Content = "▶";
		}
	}

	private void Media_Failed(object sender, ExceptionRoutedEventArgs e)
	{
		_mediaTimer.Stop();
		_vm.StatusText = _vm.SelectedFile?.FileName + " — 再生に必要なコーデックが見つかりません";
		MessageBox.Show("この形式の再生に必要なコーデックがWindowsにインストールされていないようです。\nMicrosoft Store の「拡張機能」（HEVC ビデオ拡張機能 など）の導入で再生できる場合があります。", "再生できません", MessageBoxButton.OK, MessageBoxImage.Asterisk);
	}

	private void Media_PlayPause(object sender, RoutedEventArgs e)
	{
		if (!(MediaPlayer.Source == null))
		{
			if ((string)MediaPlayPauseBtn.Content == "⏸")
			{
				MediaPlayer.Pause();
				MediaPlayPauseBtn.Content = "▶";
			}
			else
			{
				MediaPlayer.Play();
				MediaPlayPauseBtn.Content = "⏸";
			}
		}
	}

	private void Media_Stop(object sender, RoutedEventArgs e)
	{
		if (!(MediaPlayer.Source == null))
		{
			MediaPlayer.Stop();
			MediaPlayPauseBtn.Content = "▶";
			MediaSeek.Value = 0.0;
		}
	}

	private void Media_ToggleLoop(object sender, RoutedEventArgs e)
	{
		_mediaLoop = !_mediaLoop;
		MediaLoopBtn.FontWeight = (_mediaLoop ? FontWeights.Bold : FontWeights.Normal);
		MediaLoopBtn.Opacity = (_mediaLoop ? 1.0 : 0.5);
	}

	private void Media_ToggleMute(object sender, RoutedEventArgs e)
	{
		MediaPlayer.IsMuted = !MediaPlayer.IsMuted;
		MediaMuteBtn.Content = (MediaPlayer.IsMuted ? "\ud83d\udd07" : "\ud83d\udd0a");
	}

	private void Volume_Wheel(object sender, MouseWheelEventArgs e)
	{
		_vm.MediaVolume = Math.Clamp(_vm.MediaVolume + ((e.Delta > 0) ? 0.05 : (-0.05)), 0.0, 1.0);
		e.Handled = true;
	}

	private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (!(e.NewValue > 0.0))
		{
			return;
		}
		MediaElement mediaPlayer = MediaPlayer;
		if (mediaPlayer != null && mediaPlayer.IsMuted)
		{
			MediaPlayer.IsMuted = false;
			if (MediaMuteBtn != null)
			{
				MediaMuteBtn.Content = "\ud83d\udd0a";
			}
		}
	}

	private void Seek_DragStarted(object sender, DragStartedEventArgs e)
	{
		_mediaSeeking = true;
	}

	private void Seek_DragCompleted(object sender, DragCompletedEventArgs e)
	{
		_mediaSeeking = false;
		SeekTo(MediaSeek.Value);
	}

	private void Seek_Click(object sender, MouseButtonEventArgs e)
	{
		if (!_mediaSeeking)
		{
			SeekTo(MediaSeek.Value);
		}
	}

	private void Seek_Wheel(object sender, MouseWheelEventArgs e)
	{
		if (MediaPlayer.Source != null)
		{
			SeekTo(MediaPlayer.Position.TotalSeconds + (double)((e.Delta > 0) ? 5 : (-5)));
		}
		e.Handled = true;
	}

	private void Exit(object sender, RoutedEventArgs e)
	{
		Close();
	}

	private void FavoritesMenu_Opened(object sender, RoutedEventArgs e)
	{
		FavoritesMenu.Items.Clear();
		MenuItem menuItem = new MenuItem
		{
			Header = (_vm.IsCurrentFolderFavorite ? "現在のフォルダーをお気に入りから削除" : "現在のフォルダーをお気に入りに追加"),
			IsEnabled = (!string.IsNullOrEmpty(_vm.CurrentFolder) && !_vm.IsInArchive)
		};
		menuItem.Click += ToggleFavorite_Click;
		FavoritesMenu.Items.Add(menuItem);
		if (_vm.Favorites.Count == 0)
		{
			return;
		}
		FavoritesMenu.Items.Add(new Separator());
		foreach (string favorite in _vm.Favorites)
		{
			FavoritesMenu.Items.Add(BuildFavoriteItem(favorite));
		}
	}

	private MenuItem BuildFavoriteItem(string path)
	{
		MenuItem mi = new MenuItem
		{
			ToolTip = path
		};
		mi.Click += delegate
		{
			_vm.OpenFavorite(path);
		};
		TextBlock element = new TextBlock
		{
			Text = FavoriteHeader(path),
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness(0.0, 0.0, 12.0, 0.0)
		};
		Button del = new Button
		{
			Content = "✕",
			Width = 18.0,
			Height = 18.0,
			Padding = new Thickness(0.0),
			FontSize = 11.0,
			Focusable = false,
			Cursor = Cursors.Hand,
			ToolTip = "お気に入りから削除",
			Visibility = Visibility.Hidden
		};
		del.Click += delegate(object _, RoutedEventArgs args)
		{
			args.Handled = true;
			_vm.RemoveFavorite(path);
			SaveSettings();
			FavoritesMenu.Items.Remove(mi);
		};
		DockPanel dockPanel = new DockPanel
		{
			LastChildFill = true,
			MinWidth = 200.0
		};
		DockPanel.SetDock(del, Dock.Right);
		dockPanel.Children.Add(del);
		dockPanel.Children.Add(element);
		mi.Header = dockPanel;
		mi.MouseEnter += delegate
		{
			del.Visibility = Visibility.Visible;
		};
		mi.MouseLeave += delegate
		{
			del.Visibility = Visibility.Hidden;
		};
		return mi;
	}

	private static string FavoriteHeader(string path)
	{
		string fileName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
		if (!string.IsNullOrEmpty(fileName))
		{
			return "\ud83d\udcc1 " + fileName;
		}
		return path;
	}

	private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
	{
		_vm.ToggleCurrentFolderFavorite();
		SaveSettings();
	}

	private void OpenAssociation(object sender, RoutedEventArgs e)
	{
		AssociationWindow associationWindow = new AssociationWindow();
		associationWindow.Owner = this;
		associationWindow.ShowDialog();
	}

	private void ShowAbout(object sender, RoutedEventArgs e)
	{
		MessageBox.Show("PortableView v1.1\n\n多機能ポータブル画像・ドキュメントビューアー\n\n対応形式:\n  画像: JPG, PNG, GIF, BMP, WebP, HEIC\n  ドキュメント: PDF (PDFium)\n  RAW写真: NEF, CR2, ARW, DNG 等\n  ベクター: SVG\n  3D: STL, OBJ, 3MF（3D PDF は埋め込みの有無を表示）\n  アーカイブ: ZIP / RAR / 7z / tar (内蔵)\n\nライブラリDLLは lib フォルダーに格納。\n設定・キャッシュはアプリと同じフォルダーに保存されます。", "PortableView について", MessageBoxButton.OK, MessageBoxImage.Asterisk);
	}

	private void Window_Closing(object sender, CancelEventArgs e)
	{
		if (!_vm.ConfirmExifDiscard())
		{
			e.Cancel = true;
			return;
		}
		_mediaTimer.Stop();
		try
		{
			MediaPlayer.Stop();
			MediaPlayer.Source = null;
		}
		catch
		{
		}
		SaveSettings();
	}

	private void ClearExif_Click(object sender, RoutedEventArgs e)
	{
		_vm.ClearExifData();
	}

	private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
	{
		// SystemEvents は UI スレッド外から呼ばれる。ダーク/ライトの切替は General で届く
		if (e.Category == UserPreferenceCategory.General)
		{
			base.Dispatcher.BeginInvoke(new Action(ApplySystemTheme));
		}
	}

	private void ApplySystemTheme()
	{
		bool flag = _themeService.IsDarkMode(_appSettings.Theme);
		if (flag == _vm.IsDarkTheme)
		{
			return;
		}
		_vm.IsDarkTheme = flag;
		_themeService.Apply(flag);
		foreach (Window window in Application.Current.Windows)
		{
			ThemeService.ApplyTitleBar(window);
		}
	}

	private void SaveSettings()
	{
		Rect rect = ((base.WindowState == WindowState.Normal) ? new Rect(base.Left, base.Top, base.Width, base.Height) : base.RestoreBounds);
		_appSettings.WindowLeft = rect.Left;
		_appSettings.WindowTop = rect.Top;
		_appSettings.WindowWidth = rect.Width;
		_appSettings.WindowHeight = rect.Height;
		_appSettings.WindowMaximized = base.WindowState == WindowState.Maximized;
		_appSettings.LeftPanelWidth = ((_vm.LeftPanelVisible && LeftColumn.ActualWidth > 0.0) ? LeftColumn.ActualWidth : _leftWidth);
		_appSettings.RightPanelWidth = ((_vm.ExifPanelVisible && RightColumn.ActualWidth > 0.0) ? RightColumn.ActualWidth : _rightWidth);
		_appSettings.LeftPanelVisible = _vm.LeftPanelVisible;
		_appSettings.ExifPanelVisible = _vm.ExifPanelVisible;
		_appSettings.AdjustPanelWidth = ((_vm.AdjustPanelVisible && AdjustColumn.ActualWidth > 0.0) ? AdjustColumn.ActualWidth : _adjustWidth);
		_appSettings.AdjustPanelVisible = _vm.AdjustPanelVisible;
		_appSettings.FolderMode = _vm.IsFolderMode;
		_appSettings.ExpandTreeToFolder = _vm.ExpandTreeToFolder;
		_appSettings.HideDuplicateNames = _vm.HideDuplicateNames;
		_appSettings.SlideShowIntervalMs = _vm.SlideShowInterval;
		_appSettings.WheelAction = _vm.WheelAction;
		_appSettings.WheelShiftAction = _vm.WheelShiftAction;
		_appSettings.MouseXButtonAction = _vm.XButtonAction;
		_appSettings.DoubleClickAction = _vm.DoubleClickAction;
		_appSettings.MiddleClickAction = _vm.MiddleClickAction;
		_appSettings.ViewerBackground = _vm.ViewerBackground;
		_appSettings.StartupZoom = _vm.StartupZoom;
		_appSettings.LastZoom = _vm.Zoom;
		_appSettings.PdfRenderWidth = _vm.PdfRenderWidth;
		_appSettings.SpreadMode = _vm.IsSpreadMode;
		_appSettings.RightBinding = _vm.IsRightBinding;
		_appSettings.Favorites = _vm.Favorites.ToList();
		_appSettings.MediaVolume = _vm.MediaVolume;
		_appSettings.KeyBindings = new Dictionary<string, string>(_keyBindings);
		_appSettings.ThumbnailSize = _vm.ThumbnailSize;
		// 圧縮ファイルの中を開いていたら、一時フォルダーではなく圧縮ファイルの場所を記録する
		var (lastFolder, lastFile) = _vm.GetLocationForSettings();
		if (!string.IsNullOrEmpty(lastFolder))
		{
			_appSettings.LastFolder = lastFolder;
		}
		_appSettings.LastFile = lastFile;
		_settings.Save(_appSettings);
	}
}
