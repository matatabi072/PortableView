using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using PortableView.Services;

namespace PortableView.Views;

public partial class KeyBindingsWindow : Window
{
	private readonly List<KeyBindingRow> _rows;

	public Dictionary<string, string> Result { get; private set; } = new Dictionary<string, string>();

	public KeyBindingsWindow(IReadOnlyDictionary<string, string> current)
	{
		InitializeComponent();
		ThemeService.ApplyTitleBar(this);
		_rows = KeyBindingDefs.All.Select((KeyBindingDef d) => new KeyBindingRow
		{
			Id = d.Id,
			Name = d.Name,
			Gestures = (current.TryGetValue(d.Id, out string value) ? value : d.Default)
		}).ToList();
		RowsHost.ItemsSource = _rows;
	}

	private string? CaptureKey()
	{
		KeyCaptureWindow keyCaptureWindow = new KeyCaptureWindow
		{
			Owner = this
		};
		if (keyCaptureWindow.ShowDialog() != true)
		{
			return null;
		}
		return keyCaptureWindow.Gesture;
	}

	private bool ResolveConflict(string gesture, KeyBindingRow self)
	{
		string canonical = KeyBindingDefs.Canonical(gesture);
		if (canonical == null)
		{
			return false;
		}
		foreach (KeyBindingRow row in _rows)
		{
			if (row != self && row.GestureList.FirstOrDefault((string g) => KeyBindingDefs.Canonical(g) == canonical) != null)
			{
				if (MessageBox.Show($"「{KeyBindingDefs.ToDisplay(gesture)}」は既に「{row.Name}」に割り当てられています。\nこちらに割り当て直しますか？", "キーの重複", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
				{
					return false;
				}
				row.Gestures = string.Join(", ", row.GestureList.Where((string g) => KeyBindingDefs.Canonical(g) != canonical));
			}
		}
		return true;
	}

	private void Change_Click(object sender, RoutedEventArgs e)
	{
		if ((sender as FrameworkElement)?.Tag is KeyBindingRow keyBindingRow)
		{
			string text = CaptureKey();
			if (text != null && ResolveConflict(text, keyBindingRow))
			{
				keyBindingRow.Gestures = text;
			}
		}
	}

	private void Add_Click(object sender, RoutedEventArgs e)
	{
		if (!((sender as FrameworkElement)?.Tag is KeyBindingRow keyBindingRow))
		{
			return;
		}
		string text = CaptureKey();
		if (text != null)
		{
			string canonical = KeyBindingDefs.Canonical(text);
			if (!keyBindingRow.GestureList.Any((string x) => KeyBindingDefs.Canonical(x) == canonical) && ResolveConflict(text, keyBindingRow))
			{
				keyBindingRow.Gestures = (string.IsNullOrWhiteSpace(keyBindingRow.Gestures) ? text : (keyBindingRow.Gestures + ", " + text));
			}
		}
	}

	private void Clear_Click(object sender, RoutedEventArgs e)
	{
		if ((sender as FrameworkElement)?.Tag is KeyBindingRow keyBindingRow)
		{
			keyBindingRow.Gestures = "";
		}
	}

	private void ResetDefaults_Click(object sender, RoutedEventArgs e)
	{
		foreach (KeyBindingRow row in _rows)
		{
			row.Gestures = KeyBindingDefs.All.First((KeyBindingDef d) => d.Id == row.Id).Default;
		}
	}

	private void Ok(object sender, RoutedEventArgs e)
	{
		Result = _rows.ToDictionary((KeyBindingRow r) => r.Id, (KeyBindingRow r) => r.Gestures);
		base.DialogResult = true;
	}

	private void Cancel(object sender, RoutedEventArgs e)
	{
		base.DialogResult = false;
	}
}
