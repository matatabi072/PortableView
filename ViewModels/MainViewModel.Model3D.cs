using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using PortableView.Models;
using PortableView.Plugins;
using PortableView.Services;
using PortableView.Services.Model3D;

namespace PortableView.ViewModels;

// 3D ファイル（STL / OBJ / 3MF / プラグイン）と 3D PDF の表示
public partial class MainViewModel
{
	private bool _isModelMode;

	private ModelData? _currentModel;

	private string? _modelInfoText;

	private bool _isModelLoading;

	private CancellationTokenSource? _modelCts;

	private Pdf3DScanResult? _pdf3D;

	private string _pdf3DPath = "";

	private bool _isPdf3DView;

	public bool IsModelMode
	{
		get
		{
			return _isModelMode;
		}
		set
		{
			_isModelMode = value;
			OnChanged("IsModelMode");
		}
	}

	/// <summary>表示中の 3D データ。MainWindow がビューアーへ渡す。</summary>
	public ModelData? CurrentModel
	{
		get
		{
			return _currentModel;
		}
		set
		{
			_currentModel = value;
			OnChanged("CurrentModel");
		}
	}

	/// <summary>3D 表示の左下に出す説明（形式・三角形の数・寸法）。</summary>
	public string? ModelInfoText
	{
		get
		{
			return _modelInfoText;
		}
		set
		{
			_modelInfoText = value;
			OnChanged("ModelInfoText");
		}
	}

	public bool IsModelLoading
	{
		get
		{
			return _isModelLoading;
		}
		set
		{
			_isModelLoading = value;
			OnChanged("IsModelLoading");
		}
	}

	public bool HasPdf3D => _pdf3D != null && _pdf3D.Streams.Count > 0;

	/// <summary>3D PDF のとき上部に出す、埋め込み 3D データの説明。</summary>
	public string Pdf3DSummary
	{
		get
		{
			if (!HasPdf3D)
			{
				return "";
			}
			List<Pdf3DStreamInfo> streams = _pdf3D!.Streams;
			string list = string.Join("、", streams.GroupBy((Pdf3DStreamInfo s) => s.Format).Select((IGrouping<string, Pdf3DStreamInfo> g) => (g.Count() > 1) ? $"{g.Key} × {g.Count()}" : g.Key));
			long bytes = streams.Sum((Pdf3DStreamInfo s) => s.RawLength);
			string text = $"この PDF には 3D モデルが含まれています（{list}、{FormatBytes(bytes)}）";
			if (_pdf3D.Encrypted)
			{
				text += " — 暗号化されているため取り出せません";
			}
			return text;
		}
	}

	/// <summary>埋め込みの 3D を表示できる読み込み機能（プラグイン）があるか。</summary>
	public bool CanViewPdf3D => HasPdf3D && _pdf3D!.Streams.Any((Pdf3DStreamInfo s) => s.CanExtract && ModelRegistry.FindReader(s.Extension) != null);

	public string Pdf3DViewToolTip
	{
		get
		{
			if (CanViewPdf3D)
			{
				return "埋め込まれた 3D モデルを表示します（もう一度押すとページ表示に戻ります）";
			}
			string formats = HasPdf3D ? string.Join(" / ", _pdf3D!.Streams.Select((Pdf3DStreamInfo s) => s.Format).Distinct()) : "U3D / PRC";
			return formats + " を表示するプラグインが plugins フォルダーにありません。ページの画像のみ表示しています";
		}
	}

	public bool CanSavePdf3D => HasPdf3D && _pdf3D!.Streams.Any((Pdf3DStreamInfo s) => s.CanExtract);

	public bool IsPdf3DView
	{
		get
		{
			return _isPdf3DView;
		}
		set
		{
			_isPdf3DView = value;
			OnChanged("IsPdf3DView");
		}
	}

	public RelayCommand TogglePdf3DViewCommand { get; private set; }

	public RelayCommand SavePdf3DCommand { get; private set; }

	/// <summary>3D 表示中の拡大縮小（1 より大きいと拡大）。MainWindow がビューアーへ伝える。</summary>
	public event Action<double>? ModelZoomRequested;

	/// <summary>3D 表示を全体表示に戻す。</summary>
	public event Action? ModelResetRequested;

	private void InitModel3D()
	{
		TogglePdf3DViewCommand = new RelayCommand(TogglePdf3DView, () => CanViewPdf3D);
		SavePdf3DCommand = new RelayCommand(SavePdf3D, () => CanSavePdf3D);
	}

	/// <summary>拡大縮小の操作。3D 表示中ならビューアーへ回す。</summary>
	private bool TryZoomModel(double factor)
	{
		if (!IsModelMode)
		{
			return false;
		}
		ModelZoomRequested?.Invoke(factor);
		return true;
	}

	public bool TryResetModelView()
	{
		if (!IsModelMode)
		{
			return false;
		}
		ModelResetRequested?.Invoke();
		return true;
	}

	/// <summary>SetMode から呼ぶ。別のファイルへ移ったら 3D の状態を消す。</summary>
	private void ResetModelState(FileType type)
	{
		_modelCts?.Cancel();
		_modelCts = null;
		IsModelMode = type == FileType.Model3D;
		IsModelLoading = false;
		CurrentModel = null;
		ModelInfoText = null;
		IsPdf3DView = false;
		SetPdf3D(null, "");
	}

	private void SetPdf3D(Pdf3DScanResult? result, string path)
	{
		_pdf3D = result;
		_pdf3DPath = path;
		OnChanged("HasPdf3D");
		OnChanged("Pdf3DSummary");
		OnChanged("CanViewPdf3D");
		OnChanged("CanSavePdf3D");
		OnChanged("Pdf3DViewToolTip");
		CommandManager.InvalidateRequerySuggested();
	}

	private async Task LoadModelFileAsync(FileItem item, int seq)
	{
		CancellationTokenSource cts = new CancellationTokenSource();
		_modelCts = cts;
		IsModelLoading = true;
		StatusText = item.FileName + " — 読み込み中…";
		ModelData model;
		try
		{
			model = await Task.Run(() => ModelRegistry.Read(ModelSource.FromFile(item.FullPath, cts.Token)), cts.Token);
		}
		catch (OperationCanceledException)
		{
			return;
		}
		catch (Exception ex)
		{
			if (seq == _fileLoadSeq)
			{
				IsModelLoading = false;
				ModelInfoText = "読み込めませんでした: " + DescribeError(ex);
				StatusText = item.FileName + " — 読み込めませんでした";
			}
			return;
		}
		if (seq != _fileLoadSeq || cts.IsCancellationRequested)
		{
			return;
		}
		ShowModel(model, item.FileName);
	}

	private void ShowModel(ModelData model, string name)
	{
		IsModelLoading = false;
		CurrentModel = model;
		string info = DescribeModel(model);
		ModelInfoText = info + ((model.Warnings.Count > 0) ? ("\n" + string.Join("\n", model.Warnings)) : "");
		StatusText = name + "  " + info;
	}

	/// <summary>
	/// 読み込み・保存の失敗を日本語で説明する。.NET の入出力の例外は英語の文なので、よくあるものは言い換える。
	/// 読み込み機能が投げた InvalidDataException などは、そのまま（日本語で書いてある）。
	/// </summary>
	private static string DescribeError(Exception ex)
	{
		return ex switch
		{
			FileNotFoundException or DirectoryNotFoundException => "ファイルが見つかりません",
			UnauthorizedAccessException => "ファイルにアクセスする権限がありません",
			PathTooLongException => "ファイルのパスが長すぎます",
			IOException => "ファイルを読み書きできません（ほかのソフトが使用中の可能性があります）",
			OutOfMemoryException or InsufficientMemoryException => "メモリーが足りません",
			_ => ex.Message
		};
	}

	private static string DescribeModel(ModelData model)
	{
		string text = $"{model.Format} · {model.TriangleCount:N0} 三角形";
		var b = model.GetBounds();
		if (b.HasValue)
		{
			var v = b.Value;
			text += " · " + string.Join(" × ", new[] { v.MaxX - v.MinX, v.MaxY - v.MinY, v.MaxZ - v.MinZ }.Select(FormatSize));
		}
		if (model.TriangleCount == 0)
		{
			text += "（表示できる面がありません）";
		}
		return text;
	}

	private static string FormatSize(double v)
	{
		if (v >= 100.0)
		{
			return v.ToString("N0", CultureInfo.InvariantCulture);
		}
		if (v >= 1.0)
		{
			return v.ToString("0.##", CultureInfo.InvariantCulture);
		}
		return v.ToString("0.####", CultureInfo.InvariantCulture);
	}

	private static string FormatBytes(long bytes)
	{
		if (bytes < 1048576)
		{
			return $"{Math.Max(1L, bytes / 1024):N0} KB";
		}
		return $"{(double)bytes / 1048576.0:N1} MB";
	}

	/// <summary>PDF を開いたあとに 3D データを探す（ページ表示とは別に、裏で）。</summary>
	private async Task ScanPdf3DAsync(FileItem item, int seq)
	{
		Pdf3DScanResult result;
		try
		{
			result = await Task.Run(() => Pdf3DService.Scan(item.FullPath));
		}
		catch
		{
			return;
		}
		if (seq == _fileLoadSeq && SelectedFile == item && result.Streams.Count > 0)
		{
			SetPdf3D(result, item.FullPath);
		}
	}

	private async void TogglePdf3DView()
	{
		if (IsPdf3DView)
		{
			IsPdf3DView = false;
			IsModelMode = false;
			CurrentModel = null;
			ModelInfoText = null;
			IsBitmapMode = true;
			StatusText = SelectedFile?.FileName ?? "";
			return;
		}
		Pdf3DStreamInfo? stream = _pdf3D?.Streams.FirstOrDefault((Pdf3DStreamInfo s) => s.CanExtract && ModelRegistry.FindReader(s.Extension) != null);
		if (stream == null)
		{
			return;
		}
		string path = _pdf3DPath;
		int seq = _fileLoadSeq;
		IsPdf3DView = true;
		IsBitmapMode = false;
		IsModelMode = true;
		IsModelLoading = true;
		StatusText = Path.GetFileName(path) + " — 3D モデルを読み込み中…";
		try
		{
			ModelData model = await Task.Run(delegate
			{
				byte[] data = Pdf3DService.Extract(path, stream) ?? throw new InvalidDataException("3D データを取り出せませんでした");
				string name = Path.GetFileNameWithoutExtension(path) + stream.Extension;
				return ModelRegistry.Read(ModelSource.FromBytes(name, stream.Extension, path, data));
			});
			if (seq == _fileLoadSeq && IsPdf3DView)
			{
				ShowModel(model, Path.GetFileName(path));
			}
		}
		catch (Exception ex)
		{
			if (seq == _fileLoadSeq && IsPdf3DView)
			{
				IsModelLoading = false;
				ModelInfoText = "3D モデルを表示できませんでした: " + DescribeError(ex);
				StatusText = Path.GetFileName(path) + " — 3D モデルを表示できませんでした";
			}
		}
	}

	private void SavePdf3D()
	{
		if (_pdf3D == null)
		{
			return;
		}
		List<Pdf3DStreamInfo> streams = _pdf3D.Streams.Where((Pdf3DStreamInfo s) => s.CanExtract).ToList();
		string baseName = Path.GetFileNameWithoutExtension(_pdf3DPath);
		for (int i = 0; i < streams.Count; i++)
		{
			Pdf3DStreamInfo s = streams[i];
			Microsoft.Win32.SaveFileDialog dlg = new Microsoft.Win32.SaveFileDialog
			{
				Title = (streams.Count > 1) ? $"3D データを保存 ({i + 1} / {streams.Count})" : "3D データを保存",
				FileName = baseName + ((streams.Count > 1) ? $"_3d{i + 1}" : "_3d") + s.Extension,
				Filter = s.Format + " ファイル|*" + s.Extension + "|すべてのファイル|*.*",
				InitialDirectory = Path.GetDirectoryName(_pdf3DPath)
			};
			if (dlg.ShowDialog() != true)
			{
				return;
			}
			try
			{
				byte[] data = Pdf3DService.Extract(_pdf3DPath, s) ?? throw new InvalidDataException("取り出せない形式です");
				File.WriteAllBytes(dlg.FileName, data);
				StatusText = "3D データを保存しました — " + dlg.FileName;
			}
			catch (Exception ex)
			{
				System.Windows.MessageBox.Show("保存できませんでした。\n" + DescribeError(ex), "3D データを保存", MessageBoxButton.OK, MessageBoxImage.Exclamation);
				return;
			}
		}
	}
}
