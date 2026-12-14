using System;
using System.Collections.Generic;
using System.ComponentModel;
using PortableView.Services;

namespace PortableView.Views;

public class KeyBindingRow : INotifyPropertyChanged
{
	private string _gestures = "";

	public string Id { get; init; } = "";

	public string Name { get; init; } = "";

	public string Gestures
	{
		get
		{
			return _gestures;
		}
		set
		{
			_gestures = value;
			this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Gestures"));
			this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Display"));
		}
	}

	public string Display => KeyBindingDefs.ToDisplay(Gestures);

	public IEnumerable<string> GestureList => Gestures.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

	public event PropertyChangedEventHandler? PropertyChanged;
}
