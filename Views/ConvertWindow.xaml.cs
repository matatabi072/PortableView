using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Microsoft.Win32;
using PortableView.Services;

namespace PortableView.Views;

public partial class ConvertWindow : Window
{
	private readonly string _sourcePath;

	private readonly ConversionService _service;

	// 圧縮ファイルの中から変換するときの保存先（圧縮ファイルと同じフォルダー）。null なら変換元と同じフォルダー
	private readonly string? _outputFolder;

	// 保存先を選ぶ画面で上書きの確認が済んだパス（同じ確認を 2 回出さないため）
	private string? _confirmedPath;

	public ConvertWindow(string sourcePath, ConversionService service, string? outputFolder = null, string? displaySource = null)
	{
		InitializeComponent();
		ThemeService.ApplyTitleBar(this);
		_sourcePath = sourcePath;
		_service = service;
		_outputFolder = outputFolder;
		SourcePathBox.Text = displaySource ?? sourcePath;
		QualitySlider.ValueChanged += delegate
		{
			QualityText.Text = ((int)QualitySlider.Value).ToString();
		};
		FormatCombo.SelectionChanged += delegate
		{
			UpdateOutputPath();
		};
		UpdateOutputPath();
	}

	private void UpdateOutputPath()
	{
		string targetFormat = (FormatCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "JPG";
		OutputPathBox.Text = _service.SuggestOutputPath(_sourcePath, targetFormat, _outputFolder);
	}

	private void BrowseOutput(object sender, RoutedEventArgs e)
	{
		string text = (FormatCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "JPG";
		string text2 = ((text.ToLowerInvariant() == "jpg") ? "jpg" : text.ToLowerInvariant());
		SaveFileDialog saveFileDialog = new SaveFileDialog
		{
			FileName = Path.GetFileNameWithoutExtension(_sourcePath),
			InitialDirectory = _outputFolder ?? "",
			DefaultExt = "." + text2,
			Filter = text + " ファイル|*." + text2
		};
		if (saveFileDialog.ShowDialog() == true)
		{
			OutputPathBox.Text = saveFileDialog.FileName;
			_confirmedPath = saveFileDialog.FileName;
		}
	}

	private void DoConvert(object sender, RoutedEventArgs e)
	{
		string targetFormat = (FormatCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "JPG";
		string text = OutputPathBox.Text.Trim();
		int jpegQuality = (int)QualitySlider.Value;
		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(text);
		}
		catch
		{
			MessageBox.Show("保存先が正しくありません。", "エラー", MessageBoxButton.OK, MessageBoxImage.Hand);
			return;
		}
		// 拡張子が形式と合わないと、中身と拡張子の食い違ったファイルになるので、直してよいか確認する
		string[] extensions = ExtensionsFor(targetFormat);
		string text2 = Path.GetExtension(fullPath).ToLowerInvariant();
		if (Array.IndexOf(extensions, text2) < 0)
		{
			string text3 = Path.ChangeExtension(fullPath, extensions[0]);
			if (MessageBox.Show("保存先の拡張子（" + ((text2.Length == 0) ? "なし" : text2) + "）が、形式（" + targetFormat + "）と合いません。\n拡張子を " + extensions[0] + " に変えて保存しますか？\n" + text3, "拡張子の確認", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
			{
				return;
			}
			fullPath = text3;
			OutputPathBox.Text = text3;
		}
		// 変換元を上書きすると元の画像が失われるので、同じファイルには保存しない
		if (string.Equals(fullPath, Path.GetFullPath(_sourcePath), StringComparison.OrdinalIgnoreCase))
		{
			MessageBox.Show("変換元と同じファイルには保存できません。別の名前を指定してください。", "保存先", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		if (File.Exists(fullPath) && !string.Equals(fullPath, _confirmedPath, StringComparison.OrdinalIgnoreCase) && MessageBox.Show("同じ名前のファイルが既にあります。上書きしますか？\n" + fullPath, "上書きの確認", MessageBoxButton.YesNo, MessageBoxImage.Exclamation, MessageBoxResult.No) != MessageBoxResult.Yes)
		{
			return;
		}
		text = fullPath;
		if (_service.Convert(_sourcePath, text, targetFormat, jpegQuality))
		{
			MessageBox.Show("変換完了:\n" + text, "完了", MessageBoxButton.OK, MessageBoxImage.Asterisk);
			base.DialogResult = true;
		}
		else
		{
			MessageBox.Show("変換に失敗しました。", "エラー", MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	/// <summary>形式に合う拡張子（先頭が、直すときに使うもの）</summary>
	private static string[] ExtensionsFor(string format)
	{
		switch (format.ToUpperInvariant())
		{
		case "JPG":
		case "JPEG":
			return new string[2] { ".jpg", ".jpeg" };
		case "TIFF":
			return new string[2] { ".tiff", ".tif" };
		default:
			return new string[1] { "." + format.ToLowerInvariant() };
		}
	}

	private void Cancel(object sender, RoutedEventArgs e)
	{
		base.DialogResult = false;
	}
}
