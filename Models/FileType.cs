namespace PortableView.Models;

public enum FileType
{
	Image,
	Pdf,
	Raw,
	Svg,
	Zip,
	Rar,
	Video,
	Audio,
	Unknown,
	// 末尾に足す（既存の判定が列挙値の並びに依存しているため）
	Model3D
}
