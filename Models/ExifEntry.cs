using System.ComponentModel;

namespace PortableView.Models;

public class ExifEntry : INotifyPropertyChanged
{
	private string _value = "";

	public int TagId { get; set; }

	public string Directory { get; set; } = "";

	public string TagName { get; set; } = "";

	public bool IsEditable { get; set; }

	public string Value
	{
		get
		{
			return _value;
		}
		set
		{
			_value = value;
			this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Value"));
			IsDirty = true;
		}
	}

	public bool IsDirty { get; private set; }

	public event PropertyChangedEventHandler? PropertyChanged;

	public void ClearDirty()
	{
		IsDirty = false;
	}
}
