using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using PortableView.Services;

namespace PortableView.Views;

public partial class AssociationWindow : Window
{
	public class ExtRow : INotifyPropertyChanged
	{
		private bool _selected;

		public string Ext { get; init; } = "";

		public bool Initial { get; set; }

		public bool Selected
		{
			get
			{
				return _selected;
			}
			set
			{
				_selected = value;
				this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Selected"));
			}
		}

		public event PropertyChangedEventHandler? PropertyChanged;
	}

	private readonly ObservableCollection<ExtRow> _rows = new ObservableCollection<ExtRow>();

	public AssociationWindow()
	{
		InitializeComponent();
		ThemeService.ApplyTitleBar(this);
		string[] associableExts = FileAssociationService.AssociableExts;
		foreach (string ext in associableExts)
		{
			bool flag = FileAssociationService.IsAssociated(ext);
			_rows.Add(new ExtRow
			{
				Ext = ext,
				Initial = flag,
				Selected = flag
			});
		}
		ExtList.ItemsSource = _rows;
	}

	private void Apply(object sender, RoutedEventArgs e)
	{
#if DEBUG
		// 開発用のビルドで登録すると、関連付けが開発用の EXE を指してしまうので変更しない（起動時の修復と同じ扱い）
		MessageBox.Show("開発用（Debug）ビルドでは関連付けを変更しません。\n配布用のビルドで操作してください。", "ファイル関連付け", MessageBoxButton.OK, MessageBoxImage.Asterisk);
		return;
#else
		int num = 0;
		foreach (ExtRow row in _rows)
		{
			if (row.Selected != row.Initial)
			{
				if (row.Selected)
				{
					FileAssociationService.Associate(row.Ext);
				}
				else
				{
					FileAssociationService.Unassociate(row.Ext);
				}
				row.Initial = row.Selected;
				num++;
			}
		}
		if (num > 0)
		{
			FileAssociationService.NotifyShellChanged();
			MessageBox.Show($"{num} 件の関連付けを更新しました。\n" + "右クリックの「プログラムから開く」から PortableView を選べます。\n既定アプリにするには、その一覧で「常にこのアプリを使う」を選ぶか、Windowsの既定アプリ設定で確定してください。", "ファイル関連付け", MessageBoxButton.OK, MessageBoxImage.Asterisk);
		}
#endif
	}

	private void OpenDefaults(object sender, RoutedEventArgs e)
	{
		FileAssociationService.OpenDefaultAppsSettings();
	}

	private void Close_Click(object sender, RoutedEventArgs e)
	{
		Close();
	}
}
