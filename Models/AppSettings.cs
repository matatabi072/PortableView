using System.Collections.Generic;

namespace PortableView.Models;

public class AppSettings
{
	public string LastFolder { get; set; } = "";

	public string LastFile { get; set; } = "";

	public string Theme { get; set; } = "Auto";

	public int SlideShowIntervalMs { get; set; } = 3000;

	public int ThumbnailSize { get; set; } = 120;

	public double LeftPanelWidth { get; set; } = 220.0;

	public double RightPanelWidth { get; set; } = 260.0;

	public double WindowWidth { get; set; } = 1280.0;

	public double WindowHeight { get; set; } = 800.0;

	public double WindowLeft { get; set; } = double.NaN;

	public double WindowTop { get; set; } = double.NaN;

	public bool WindowMaximized { get; set; }

	public bool ExifPanelVisible { get; set; }

	public bool AdjustPanelVisible { get; set; }

	public double AdjustPanelWidth { get; set; } = 240.0;

	public bool LeftPanelVisible { get; set; } = true;

	public bool FolderMode { get; set; } = true;

	public bool ExpandTreeToFolder { get; set; } = true;

	public bool HideDuplicateNames { get; set; } = true;

	public string WheelAction { get; set; } = "Zoom";

	public string WheelShiftAction { get; set; } = "File";

	public string MouseXButtonAction { get; set; } = "File";

	public string DoubleClickAction { get; set; } = "ZoomToggle";

	public string MiddleClickAction { get; set; } = "None";

	public string ViewerBackground { get; set; } = "Theme";

	public string StartupZoom { get; set; } = "Fit";

	public double LastZoom { get; set; } = 1.0;

	public int PdfRenderWidth { get; set; } = 1400;

	public bool SpreadMode { get; set; }

	public bool RightBinding { get; set; }

	public List<string> Favorites { get; set; } = new List<string>();

	public double MediaVolume { get; set; } = 0.8;

	public Dictionary<string, string> KeyBindings { get; set; } = new Dictionary<string, string>();
}
