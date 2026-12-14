using System;
using System.IO;

namespace PortableView.Services;

/// <summary>例外を、利用者に見せる日本語の文面にする</summary>
public static class ErrorMessages
{
	/// <param name="action">「保存」「削除」など、失敗した操作</param>
	public static string Describe(Exception ex, string action)
	{
		switch (ex)
		{
		case UnauthorizedAccessException:
			return action + "できませんでした。読み取り専用のファイル、または書き込む権限がない場所です。";
		case FileNotFoundException:
		case DirectoryNotFoundException:
			return action + "できませんでした。ファイルが見つかりません。";
		case InvalidDataException:
			// このソフト自身が日本語で書いた理由
			return ex.Message;
		case IOException:
			switch (ex.HResult & 0xFFFF)
			{
			case 32:
			case 33:
				return "ほかのソフトがファイルを使っているため、" + action + "できませんでした。";
			case 39:
			case 112:
				return "ディスクの空き容量が足りないため、" + action + "できませんでした。";
			}
			break;
		}
		return action + "できませんでした。\n（" + ex.Message + "）";
	}
}
