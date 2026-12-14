using System;
using System.Linq;
using System.Text;
using System.Windows;
using PortableView.Plugins;
using PortableView.Services.Model3D;

namespace PortableView;

// 3D ビューアーの組み込み（プラグインのビューアーがあればそちらを使う）
public partial class MainWindow
{
	private IModelViewer? _modelViewer;

	private string _modelViewerName = "";

	private void InitModelViewer()
	{
		IModelViewerFactory? factory = ModelRegistry.BestViewerFactory;
		try
		{
			_modelViewer = factory?.CreateViewer();
			_modelViewerName = factory?.Name ?? "";
		}
		catch (Exception ex)
		{
			// プラグインのビューアーが作れなければ内蔵に戻す
			ModelRegistry.LoadErrors.Add((factory?.Name ?? "?") + ": ビューアーを作れませんでした — " + ex.Message);
			_modelViewer = null;
		}
		if (_modelViewer == null)
		{
			WpfModelViewerFactory builtIn = new WpfModelViewerFactory();
			_modelViewer = builtIn.CreateViewer();
			_modelViewerName = builtIn.Name;
		}
		ModelHost.Content = _modelViewer.View;
		_vm.ModelZoomRequested += delegate(double f)
		{
			_modelViewer?.Zoom(f);
		};
		_vm.ModelResetRequested += delegate
		{
			_modelViewer?.ResetView();
		};
	}

	private void SetViewerModel(ModelData? model)
	{
		try
		{
			_modelViewer?.SetModel(model);
		}
		catch (Exception ex)
		{
			_vm.ModelInfoText = "3D ビューアーで表示できませんでした: " + ex.Message;
		}
	}

	private void ShowPlugins(object sender, RoutedEventArgs e)
	{
		StringBuilder sb = new StringBuilder();
		sb.AppendLine("3D ビューアー: " + _modelViewerName);
		sb.AppendLine();
		if (ModelRegistry.Plugins.Count == 0)
		{
			sb.AppendLine("読み込んだプラグインはありません。");
		}
		foreach (ModelRegistry.LoadedPlugin p in ModelRegistry.Plugins)
		{
			sb.AppendLine($"■ {p.Name} {p.Version}  ({p.Path})");
			foreach (string item in p.Provides)
			{
				sb.AppendLine("    " + item);
			}
		}
		if (ModelRegistry.LoadErrors.Count > 0)
		{
			sb.AppendLine();
			sb.AppendLine("読み込めなかったもの:");
			foreach (string err in ModelRegistry.LoadErrors)
			{
				sb.AppendLine("    " + err);
			}
		}
		sb.AppendLine();
		sb.AppendLine("プラグインは EXE と同じ場所の plugins フォルダーに置きます（API 版 " + PluginApi.Version + "）。");
		MessageBox.Show(this, sb.ToString().TrimEnd(), "プラグイン", MessageBoxButton.OK, (ModelRegistry.LoadErrors.Count > 0) ? MessageBoxImage.Exclamation : MessageBoxImage.Asterisk);
	}
}
