using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using PortableView.Services;

namespace PortableView.Views;

public partial class IntervalWindow : Window
{

	public int IntervalMs { get; private set; }

	public IntervalWindow(int currentMs)
	{
		InitializeComponent();
		ThemeService.ApplyTitleBar(this);
		IntervalMs = currentMs;
		SecondsBox.Text = ((double)currentMs / 1000.0).ToString("0.##");
		SecondsBox.Focus();
		SecondsBox.SelectAll();
	}

	private void Ok(object sender, RoutedEventArgs e)
	{
		if (!double.TryParse(SecondsBox.Text.Trim(), out var result))
		{
			MessageBox.Show("数値を入力してください。例: 2.5", "入力エラー", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		IntervalMs = (int)(Math.Clamp(result, 0.5, 600.0) * 1000.0);
		base.DialogResult = true;
	}

	private void Cancel(object sender, RoutedEventArgs e)
	{
		base.DialogResult = false;
	}
}
