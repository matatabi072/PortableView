using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using PortableView.Services;

namespace PortableView;

public partial class App : Application
{

	protected override void OnStartup(StartupEventArgs e)
	{
		base.OnStartup(e);
		base.DispatcherUnhandledException += OnUnhandledException;
#if !DEBUG
		// debug ビルドが配布版の関連付けを自分のパスへ書き換えないよう、release のみ実行する
		FileAssociationService.RepairIfMoved();
#endif
	}

	private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
	{
		MessageBox.Show("予期しないエラーが発生しました:\n" + e.Exception.Message, "エラー", MessageBoxButton.OK, MessageBoxImage.Hand);
		e.Handled = true;
	}
}
