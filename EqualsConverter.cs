using System;
using System.Globalization;
using System.Windows.Data;

namespace PortableView;

public class EqualsConverter : IValueConverter
{
	public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
	{
		return string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal);
	}

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
	{
		return Binding.DoNothing;
	}
}
