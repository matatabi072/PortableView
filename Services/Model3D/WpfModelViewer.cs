using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using PortableView.Plugins;

namespace PortableView.Services.Model3D;

/// <summary>
/// 内蔵の 3D ビューアー（WPF の Viewport3D）。
/// 左ドラッグで回転、右/中ドラッグで移動、ダブルクリックで全体表示。ホイールは本体側が Zoom を呼ぶ。
/// </summary>
public sealed class WpfModelViewerFactory : IModelViewerFactory
{
	public string Name => "内蔵 (WPF)";

	public int Priority => 0;

	public IModelViewer CreateViewer() => new WpfModelViewer();
}

public sealed class WpfModelViewer : IModelViewer
{
	private readonly Grid _root;

	private readonly Viewport3D _viewport;

	private readonly ModelVisual3D _modelVisual = new ModelVisual3D();

	private readonly DirectionalLight _headLight = new DirectionalLight(Color.FromRgb(0xC8, 0xC8, 0xC8), new Vector3D(0.0, 0.0, -1.0));

	private readonly OrbitCamera _orbit = new OrbitCamera();

	private ModelData? _model;

	private int _buildSeq;

	private Point _last;

	private MouseButton? _dragButton;

	// 表示域の大きさが決まる前に全体表示したときは、決まった時点でやり直す
	private bool _fitPending;

	public FrameworkElement View => _root;

	public WpfModelViewer()
	{
		_viewport = new Viewport3D
		{
			Camera = _orbit.Camera,
			ClipToBounds = true,
			IsHitTestVisible = false
		};
		Model3DGroup lights = new Model3DGroup();
		lights.Children.Add(new AmbientLight(Color.FromRgb(0x48, 0x48, 0x48)));
		lights.Children.Add(_headLight);
		_viewport.Children.Add(new ModelVisual3D
		{
			Content = lights
		});
		_viewport.Children.Add(_modelVisual);
		// 背景は透明（本体の背景色設定を見せる）。透明でもマウスを受けるよう Transparent を塗る
		_root = new Grid
		{
			Background = Brushes.Transparent,
			Focusable = false
		};
		_root.Children.Add(_viewport);
		_root.MouseDown += OnMouseDown;
		_root.MouseMove += OnMouseMove;
		_root.MouseUp += OnMouseUp;
		_root.LostMouseCapture += delegate
		{
			_dragButton = null;
			_root.Cursor = null;
		};
		_root.MouseWheel += delegate(object s, MouseWheelEventArgs e)
		{
			Zoom(e.Delta > 0 ? 1.15 : 1.0 / 1.15);
			e.Handled = true;
		};
		_root.SizeChanged += delegate
		{
			if (_fitPending && _root.ActualWidth > 0.0 && _root.ActualHeight > 0.0)
			{
				ResetView();
			}
		};
		_orbit.Reset(new Point3D(0.0, 0.0, 0.0), 1.0, ModelUpAxis.Y);
		UpdateLight();
	}

	private double Aspect()
	{
		double w = _root.ActualWidth, h = _root.ActualHeight;
		_fitPending = w <= 0.0 || h <= 0.0;
		return _fitPending ? 1.0 : (w / h);
	}

	public void SetModel(ModelData? model)
	{
		int seq = ++_buildSeq;
		_model = model;
		_modelVisual.Content = null;
		if (model == null)
		{
			return;
		}
		var (center, radius) = WpfModelBuilder.GetSphere(model);
		_orbit.Reset(center, radius, model.UpAxis, Aspect());
		UpdateLight();
		// 大きな形は組み立てに時間がかかるので、画面を止めないようワーカーで作る（Freeze 済みで受け渡す）
		Task.Run(() => WpfModelBuilder.Build(model)).ContinueWith(delegate(Task<Model3DGroup> t)
		{
			if (seq == _buildSeq && t.Status == TaskStatus.RanToCompletion)
			{
				_modelVisual.Content = t.Result;
			}
		}, TaskScheduler.FromCurrentSynchronizationContext());
	}

	public void ResetView()
	{
		if (_model != null)
		{
			var (center, radius) = WpfModelBuilder.GetSphere(_model);
			_orbit.Reset(center, radius, _model.UpAxis, Aspect());
			UpdateLight();
		}
	}

	public void Zoom(double factor)
	{
		_orbit.Zoom(factor);
		UpdateLight();
	}

	private void UpdateLight()
	{
		// カメラの左上から照らす（真正面からだと凹凸が分かりにくい）
		Vector3D look = _orbit.Camera.LookDirection;
		look.Normalize();
		Vector3D right = Vector3D.CrossProduct(look, _orbit.Camera.UpDirection);
		right.Normalize();
		Vector3D up = Vector3D.CrossProduct(right, look);
		_headLight.Direction = look + right * 0.35 - up * 0.45;
	}

	private void OnMouseDown(object sender, MouseButtonEventArgs e)
	{
		if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
		{
			ResetView();
			e.Handled = true;
			return;
		}
		if (e.ChangedButton is MouseButton.Left or MouseButton.Right or MouseButton.Middle)
		{
			_dragButton = e.ChangedButton;
			_last = e.GetPosition(_root);
			_root.CaptureMouse();
			_root.Cursor = e.ChangedButton == MouseButton.Left ? Cursors.Hand : Cursors.SizeAll;
			e.Handled = true;
		}
	}

	private void OnMouseMove(object sender, MouseEventArgs e)
	{
		if (_dragButton == null)
		{
			return;
		}
		Point p = e.GetPosition(_root);
		double dx = p.X - _last.X;
		double dy = p.Y - _last.Y;
		_last = p;
		if (_dragButton == MouseButton.Left)
		{
			_orbit.Orbit(-dx * 0.4, dy * 0.4);
		}
		else
		{
			_orbit.Pan(dx, dy, _root.ActualWidth);
		}
		UpdateLight();
	}

	private void OnMouseUp(object sender, MouseButtonEventArgs e)
	{
		if (_dragButton == e.ChangedButton)
		{
			_dragButton = null;
			_root.ReleaseMouseCapture();
			_root.Cursor = null;
			e.Handled = true;
		}
	}

	public void Dispose()
	{
		_buildSeq++;
		_modelVisual.Content = null;
	}
}
