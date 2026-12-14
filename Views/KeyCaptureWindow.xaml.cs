using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Markup;
using PortableView.Services;

namespace PortableView.Views;

public partial class KeyCaptureWindow : Window
{

	public string? Gesture { get; private set; }

	public KeyCaptureWindow()
	{
		InitializeComponent();
		ThemeService.ApplyTitleBar(this);
	}

	protected override void OnPreviewKeyDown(KeyEventArgs e)
	{
		e.Handled = true;
		Key key = ((e.Key == Key.System) ? e.SystemKey : e.Key);
		if ((key != Key.None && (uint)(key - 70) > 1u && (uint)(key - 116) > 5u) || 1 == 0)
		{
			if (key == Key.Escape)
			{
				base.DialogResult = false;
				return;
			}
			key = KeyBindingDefs.NormalizeKey(key);
			ModifierKeys mods = Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Control | ModifierKeys.Shift);
			Gesture = KeyBindingDefs.GestureToString(mods, key);
			base.DialogResult = true;
		}
	}
}
