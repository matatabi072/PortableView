using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace PortableView.Services;

public static class CodecHelper
{
	private static readonly HashSet<string> Prompted = new HashSet<string>();

	private static readonly string[] RawExts = new string[8] { ".nef", ".cr2", ".cr3", ".arw", ".orf", ".rw2", ".dng", ".raf" };

	public static void PromptIfCodecMissing(string extension, bool suppress)
	{
		string text = extension.ToLowerInvariant();
		string value = "";
		string text2;
		if ((text == ".heic" || text == ".heif") ? true : false)
		{
			text2 = "HEIF 画像拡張機能";
			value = "\n※ iPhoneで撮影したHEICでは「HEVC ビデオ拡張機能」(有料) も必要な場合があります。";
		}
		else
		{
			if (!RawExts.Contains(text))
			{
				return;
			}
			text2 = "Raw 画像拡張機能";
		}
		if (!suppress && Prompted.Add(text2))
		{
			MessageBox.Show($"{text.TrimStart('.').ToUpperInvariant()} 画像を表示するには、Windowsの拡張機能「{text2}」（無料）のインストールが必要なようです。{value}\n\nMicrosoft Store で「{text2}」を検索してインストールすると表示できるようになります。", "表示用コーデックが見つかりません", MessageBoxButton.OK, MessageBoxImage.Asterisk);
		}
	}
}
