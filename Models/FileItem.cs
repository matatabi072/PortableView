using System;
using System.ComponentModel;
using System.Windows.Media;
using PortableView.Services.Model3D;

namespace PortableView.Models;

public class FileItem : INotifyPropertyChanged
{
	private ImageSource? _thumbnail;

	public string FullPath { get; set; } = "";

	public string FileName { get; set; } = "";

	public string Extension { get; set; } = "";

	public long FileSize { get; set; }

	public DateTime LastModified { get; set; }

	public FileType Type { get; set; }

	public ImageSource? Thumbnail
	{
		get
		{
			return _thumbnail;
		}
		set
		{
			_thumbnail = value;
			this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Thumbnail"));
		}
	}

	public string FileSizeText
	{
		get
		{
			if (FileSize < 1048576)
			{
				return $"{FileSize / 1024:N0} KB";
			}
			return $"{(double)FileSize / 1024.0 / 1024.0:N1} MB";
		}
	}

	public string TypeGlyph => Type switch
	{
		FileType.Video => "▶", 
		FileType.Audio => "♪", 
		_ => "", 
	};

	public event PropertyChangedEventHandler? PropertyChanged;

	public static FileType DetectType(string ext)
	{
		switch (ext.ToLowerInvariant())
		{
		case ".jpg":
		case ".jpeg":
		case ".png":
		case ".gif":
		case ".bmp":
		case ".webp":
		case ".tiff":
		case ".tif":
		case ".ico":
		case ".heic":
		case ".heif":
			return FileType.Image;
		case ".pdf":
			return FileType.Pdf;
		case ".nef":
		case ".cr2":
		case ".cr3":
		case ".arw":
		case ".orf":
		case ".rw2":
		case ".dng":
		case ".raf":
			return FileType.Raw;
		case ".svg":
		case ".svgz":
			return FileType.Svg;
		case ".zip":
			return FileType.Zip;
		case ".rar":
		case ".7z":
		case ".tar":
			return FileType.Rar;
		case ".mp4":
		case ".m4v":
		case ".mov":
		case ".wmv":
		case ".avi":
		case ".mpg":
		case ".mpeg":
		case ".webm":
		case ".mkv":
			return FileType.Video;
		case ".mp3":
		case ".wav":
		case ".wma":
		case ".m4a":
		case ".aac":
		case ".flac":
			return FileType.Audio;
		case ".stl":
		case ".obj":
		case ".3mf":
			return FileType.Model3D;
		default:
			return ModelRegistry.IsModelExtension(ext) ? FileType.Model3D : FileType.Unknown;
		}
	}
}
