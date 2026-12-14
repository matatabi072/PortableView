using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PortableView.Services;

namespace PortableView.Views;

public partial class SlideShowWindow : Window
{
	private readonly List<string> _files;

	private int _currentIndex;

	private readonly DispatcherTimer _timer;

	private readonly ImageLoaderService _loader = new ImageLoaderService();

	private bool _paused;

	private DispatcherTimer? _hideControlsTimer;

	private int _loadSeq;

	// 読み込み中は時間による送りを止める（読み込みが間隔より遅い画像でも、表示されないまま飛ばされないように）
	private bool _loading;

	public SlideShowWindow(List<string> files, int startIndex, int intervalMs)
	{
		InitializeComponent();
		_files = files;
		_currentIndex = startIndex;
		_timer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(intervalMs)
		};
		_timer.Tick += delegate
		{
			if (!_loading)
			{
				Advance(1);
			}
		};
		_timer.Start();
		ShowCurrent();
		base.MouseMove += delegate
		{
			ShowControls();
		};
	}

	// 画像は別のスレッドで読み、読み終えるまで前の画像を出したままにする（大きな写真で画面が止まらないように）
	private async void ShowCurrent()
	{
		if (_files.Count == 0)
		{
			return;
		}
		int seq = ++_loadSeq;
		int index = _currentIndex;
		string path = _files[index];
		_loading = true;
		BitmapSource? source = null;
		try
		{
			source = await Task.Run(() => _loader.LoadImage(path));
		}
		catch
		{
		}
		if (seq != _loadSeq)
		{
			// 読み込み中に次・前へ移った（新しい方を出す）
			return;
		}
		_loading = false;
		MainImage.Source = source;
		OverlayText.Text = $"{index + 1} / {_files.Count}  {Path.GetFileName(path)}" + ((source == null) ? "  — 読み込めませんでした" : "");
	}

	private void Advance(int dir)
	{
		_currentIndex = (_currentIndex + dir + _files.Count) % _files.Count;
		ShowCurrent();
	}

	private void ShowControls()
	{
		ControlPanel.Opacity = 1.0;
		base.Cursor = Cursors.Arrow;
		if (_hideControlsTimer == null)
		{
			_hideControlsTimer = new DispatcherTimer
			{
				Interval = TimeSpan.FromSeconds(3.0)
			};
			_hideControlsTimer.Tick += delegate
			{
				ControlPanel.Opacity = 0.0;
				base.Cursor = Cursors.None;
				_hideControlsTimer.Stop();
			};
		}
		_hideControlsTimer.Stop();
		_hideControlsTimer.Start();
	}

	private void Prev(object sender, RoutedEventArgs e)
	{
		_timer.Stop();
		Advance(-1);
		if (!_paused)
		{
			_timer.Start();
		}
	}

	private void Next(object sender, RoutedEventArgs e)
	{
		_timer.Stop();
		Advance(1);
		if (!_paused)
		{
			_timer.Start();
		}
	}

	private void TogglePause(object sender, RoutedEventArgs e)
	{
		_paused = !_paused;
		if (_paused)
		{
			_timer.Stop();
			PauseBtn.Content = "▶";
		}
		else
		{
			_timer.Start();
			PauseBtn.Content = "⏸";
		}
	}

	private void CloseSlide(object sender, RoutedEventArgs e)
	{
		_timer.Stop();
		Close();
	}

	protected override void OnClosed(EventArgs e)
	{
		_timer.Stop();
		base.OnClosed(e);
	}

	private void Window_KeyDown(object sender, KeyEventArgs e)
	{
		switch (e.Key)
		{
		case Key.Escape:
			CloseSlide(this, new RoutedEventArgs());
			break;
		case Key.Right:
			Next(this, new RoutedEventArgs());
			break;
		case Key.Left:
			Prev(this, new RoutedEventArgs());
			break;
		case Key.Space:
			TogglePause(this, new RoutedEventArgs());
			break;
		}
	}

	private void Window_MouseDown(object sender, MouseButtonEventArgs e)
	{
		if (e.ClickCount == 2)
		{
			CloseSlide(this, new RoutedEventArgs());
		}
	}
}
