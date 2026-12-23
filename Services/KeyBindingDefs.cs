using System;
using System.Collections.Generic;
using System.Text;
using System.Windows.Input;

namespace PortableView.Services;

public static class KeyBindingDefs
{
	public static readonly KeyBindingDef[] All = new KeyBindingDef[36]
	{
		new KeyBindingDef("NextFile", "次のファイル", "Down, Space"),
		new KeyBindingDef("PrevFile", "前のファイル", "Up, Back"),
		new KeyBindingDef("FirstFile", "先頭のファイル", "Home"),
		new KeyBindingDef("LastFile", "末尾のファイル", "End"),
		new KeyBindingDef("PrevFolder", "前のフォルダー（同階層）", "Ctrl+Left"),
		new KeyBindingDef("NextFolder", "次のフォルダー（同階層）", "Ctrl+Right"),
		new KeyBindingDef("ParentFolder", "親フォルダーへ（階層を上がる）", "Ctrl+Up"),
		new KeyBindingDef("EnterFolder", "最初のサブフォルダーへ（階層を下がる）", "Ctrl+Down"),
		new KeyBindingDef("OpenArchive", "圧縮ファイルの中をフォルダーのように開く", "Return"),
		new KeyBindingDef("PdfPrevPage", "PDF 前のページ", "Left, PageUp"),
		new KeyBindingDef("PdfNextPage", "PDF 次のページ", "Right, Next"),
		new KeyBindingDef("PdfFirstPage", "PDF 先頭ページ", "Ctrl+Home"),
		new KeyBindingDef("PdfLastPage", "PDF 末尾ページ", "Ctrl+End"),
		new KeyBindingDef("ZoomIn", "拡大", "Ctrl+OemPlus"),
		new KeyBindingDef("ZoomOut", "縮小", "Ctrl+OemMinus"),
		new KeyBindingDef("ZoomActual", "100% 表示", "Ctrl+D0"),
		new KeyBindingDef("ZoomFit", "全体表示", "F"),
		new KeyBindingDef("ZoomToggle", "全体表示 ⇔ 100% 切替", ""),
		new KeyBindingDef("RotateLeft", "左へ 90° 回転（表示のみ）", "Ctrl+L"),
		new KeyBindingDef("RotateRight", "右へ 90° 回転（表示のみ）", "Ctrl+R"),
		new KeyBindingDef("SlideShowToggle", "スライドショー開始・停止", "F5"),
		new KeyBindingDef("FullScreen", "フルスクリーンスライドショー", "F11"),
		new KeyBindingDef("IntervalUp", "スライドショー間隔 +0.5秒", ""),
		new KeyBindingDef("IntervalDown", "スライドショー間隔 -0.5秒", ""),
		new KeyBindingDef("ToggleDuplicates", "同名ファイル非表示 ⇔ 表示", ""),
		new KeyBindingDef("ClearExif", "EXIF情報を消去（確認あり）", ""),
		new KeyBindingDef("DeleteFile", "ごみ箱へ移動（確認あり）", ""),
		new KeyBindingDef("OpenFile", "ファイルを開く", "Ctrl+O"),
		new KeyBindingDef("OpenFolder", "フォルダーを開く", ""),
		new KeyBindingDef("Convert", "クイック変換", ""),
		new KeyBindingDef("ShowInExplorer", "エクスプローラーで表示", ""),
		new KeyBindingDef("CopyPath", "ファイルパスをコピー", ""),
		new KeyBindingDef("ToggleLeftPanel", "サムネイル/フォルダーパネル表示切替", "F9"),
		new KeyBindingDef("ToggleExifPanel", "EXIFパネル表示切替", "F8"),
		new KeyBindingDef("ToggleTreeMode", "サムネイル ⇔ フォルダーツリー", "F6"),
		new KeyBindingDef("ToggleBinding", "綴じ方向切替（左綴じ ⇔ 右綴じ）", "")
	};

	private static readonly Dictionary<string, string> KeyDisplayMap = new Dictionary<string, string>
	{
		["OemPlus"] = "+",
		["OemMinus"] = "-",
		["OemComma"] = ",",
		["OemPeriod"] = ".",
		["Back"] = "Backspace",
		["Return"] = "Enter",
		["Next"] = "PageDown",
		["Prior"] = "PageUp",
		["PageDown"] = "PageDown",
		["PageUp"] = "PageUp",
		["Left"] = "←",
		["Right"] = "→",
		["Up"] = "↑",
		["Down"] = "↓"
	};

	public static Key NormalizeKey(Key k)
	{
		switch (k)
		{
		case Key.Add:
			return Key.OemPlus;
		case Key.Subtract:
			return Key.OemMinus;
		case Key.NumPad0:
		case Key.NumPad1:
		case Key.NumPad2:
		case Key.NumPad3:
		case Key.NumPad4:
		case Key.NumPad5:
		case Key.NumPad6:
		case Key.NumPad7:
		case Key.NumPad8:
		case Key.NumPad9:
			return 34 + (k - 74);
		default:
			return k;
		}
	}

	public static bool TryParseGesture(string gesture, out ModifierKeys mods, out Key key)
	{
		mods = ModifierKeys.None;
		key = Key.None;
		string[] array = gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (array.Length == 0)
		{
			return false;
		}
		for (int i = 0; i < array.Length - 1; i++)
		{
			switch (array[i].ToLowerInvariant())
			{
			case "ctrl":
			case "control":
				mods |= ModifierKeys.Control;
				break;
			case "shift":
				mods |= ModifierKeys.Shift;
				break;
			case "alt":
				mods |= ModifierKeys.Alt;
				break;
			default:
				return false;
			}
		}
		if (!Enum.TryParse<Key>(array[^1], ignoreCase: true, out key))
		{
			return false;
		}
		key = NormalizeKey(key);
		return true;
	}

	public static string GestureToString(ModifierKeys mods, Key key)
	{
		StringBuilder stringBuilder = new StringBuilder();
		if (mods.HasFlag(ModifierKeys.Control))
		{
			stringBuilder.Append("Ctrl+");
		}
		if (mods.HasFlag(ModifierKeys.Shift))
		{
			stringBuilder.Append("Shift+");
		}
		if (mods.HasFlag(ModifierKeys.Alt))
		{
			stringBuilder.Append("Alt+");
		}
		stringBuilder.Append(key);
		return stringBuilder.ToString();
	}

	public static string? Canonical(string gesture)
	{
		if (!TryParseGesture(gesture, out var mods, out var key))
		{
			return null;
		}
		return GestureToString(mods, key);
	}

	public static string ToDisplay(string gestures)
	{
		if (string.IsNullOrWhiteSpace(gestures))
		{
			return "（なし）";
		}
		List<string> list = new List<string>();
		string[] array = gestures.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		for (int i = 0; i < array.Length; i++)
		{
			string[] array2 = array[i].Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			if (array2.Length != 0)
			{
				string text = array2[^1];
				if (KeyDisplayMap.TryGetValue(text, out string value))
				{
					text = value;
				}
				else if (text.Length == 2 && text[0] == 'D' && char.IsDigit(text[1]))
				{
					string text2 = text;
					text = text2.Substring(1, text2.Length - 1);
				}
				array2[^1] = text;
				list.Add(string.Join("+", array2));
			}
		}
		return string.Join(", ", list);
	}
}
