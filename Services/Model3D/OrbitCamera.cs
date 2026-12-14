using System;
using System.Windows.Media.Media3D;
using PortableView.Plugins;

namespace PortableView.Services.Model3D;

/// <summary>注視点のまわりを回るカメラ（ターンテーブル式）。ビューアーとサムネイルで共用する。</summary>
public sealed class OrbitCamera
{
	/// <summary>WPF の PerspectiveCamera.FieldOfView は「横」の画角。</summary>
	public const double FieldOfView = 40.0;

	public ModelUpAxis UpAxis { get; set; } = ModelUpAxis.Y;

	public Point3D Target { get; set; }

	/// <summary>形の中心。奥行きの範囲を決めるのに使う（平行移動しても変わらない）。</summary>
	public Point3D ModelCenter { get; set; }

	public double Radius { get; set; } = 1.0;

	/// <summary>水平の角度（度）。</summary>
	public double Yaw { get; set; }

	/// <summary>見下ろす角度（度）。-89〜89。</summary>
	public double Pitch { get; set; }

	public double Distance { get; set; } = 3.0;

	public PerspectiveCamera Camera { get; } = new PerspectiveCamera
	{
		FieldOfView = FieldOfView
	};

	/// <summary>斜め前上から全体が収まる位置にする。aspect は表示域の幅 / 高さ。</summary>
	public void Reset(Point3D center, double radius, ModelUpAxis up, double aspect = 1.0)
	{
		UpAxis = up;
		Target = center;
		ModelCenter = center;
		Radius = radius;
		Yaw = up == ModelUpAxis.Z ? -60.0 : 30.0;
		Pitch = 25.0;
		Distance = FitDistance(radius, aspect);
		Apply();
	}

	/// <summary>外接球が縦横どちらにも収まる距離。画角は横なので、縦長の表示域ほど離す。</summary>
	public static double FitDistance(double radius, double aspect = 1.0)
	{
		double half = FieldOfView / 2.0 * Math.PI / 180.0;
		if (aspect > 0.0 && !double.IsInfinity(aspect) && !double.IsNaN(aspect))
		{
			half = Math.Min(half, Math.Atan(Math.Tan(half) / aspect));
		}
		return radius / Math.Sin(half) * 1.05;
	}

	public void Orbit(double dYaw, double dPitch)
	{
		Yaw = (Yaw + dYaw) % 360.0;
		Pitch = Math.Clamp(Pitch + dPitch, -89.0, 89.0);
		Apply();
	}

	public void Zoom(double factor)
	{
		if (factor > 0.0)
		{
			double fit = FitDistance(Radius);
			Distance = Math.Clamp(Distance / factor, fit * 0.02, fit * 20.0);
			Apply();
		}
	}

	/// <summary>画面上の移動量（ピクセル）で注視点を平行移動する。</summary>
	public void Pan(double dx, double dy, double viewportWidth)
	{
		if (viewportWidth <= 0.0)
		{
			return;
		}
		// 画角は横なので、横幅で 1 ピクセルあたりの長さを出す
		double worldPerPixel = 2.0 * Distance * Math.Tan(FieldOfView / 2.0 * Math.PI / 180.0) / viewportWidth;
		Vector3D look = Camera.LookDirection;
		look.Normalize();
		Vector3D right = Vector3D.CrossProduct(look, Camera.UpDirection);
		right.Normalize();
		Vector3D upv = Vector3D.CrossProduct(right, look);
		upv.Normalize();
		Target += (-dx * right + dy * upv) * worldPerPixel;
		Apply();
	}

	public void Apply()
	{
		double y = Yaw * Math.PI / 180.0;
		double p = Pitch * Math.PI / 180.0;
		Vector3D dir;
		Vector3D up;
		if (UpAxis == ModelUpAxis.Z)
		{
			dir = new Vector3D(Math.Cos(p) * Math.Cos(y), Math.Cos(p) * Math.Sin(y), Math.Sin(p));
			up = new Vector3D(0.0, 0.0, 1.0);
		}
		else
		{
			dir = new Vector3D(Math.Cos(p) * Math.Sin(y), Math.Sin(p), Math.Cos(p) * Math.Cos(y));
			up = new Vector3D(0.0, 1.0, 0.0);
		}
		Point3D pos = Target + dir * Distance;
		Camera.Position = pos;
		Camera.LookDirection = -dir * Distance;
		Camera.UpDirection = up;
		// 奥行きの範囲を形の大きさに合わせる（既定のままだと大きい/小さい形が欠ける）
		double d = (pos - ModelCenter).Length;
		Camera.NearPlaneDistance = Math.Max(d - Radius * 1.5, Distance * 0.001);
		Camera.FarPlaneDistance = d + Radius * 1.5;
	}
}
