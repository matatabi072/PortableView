using System;

namespace PortableView.Services.Model3D;

/// <summary>空白（スペース・タブ）区切りのトークンを割り当てなしで列挙する。</summary>
internal ref struct SpanTokens
{
	private ReadOnlySpan<char> _rest;

	public ReadOnlySpan<char> Current { get; private set; }

	public SpanTokens(ReadOnlySpan<char> text)
	{
		_rest = text;
		Current = default;
	}

	public SpanTokens GetEnumerator() => this;

	public bool MoveNext()
	{
		int start = 0;
		while (start < _rest.Length && IsSpace(_rest[start]))
		{
			start++;
		}
		if (start >= _rest.Length)
		{
			_rest = ReadOnlySpan<char>.Empty;
			return false;
		}
		int end = start;
		while (end < _rest.Length && !IsSpace(_rest[end]))
		{
			end++;
		}
		Current = _rest.Slice(start, end - start);
		_rest = _rest.Slice(end);
		return true;
	}

	private static bool IsSpace(char c) => c == ' ' || c == '\t' || c == '\r';
}
