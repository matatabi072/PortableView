# プラグイン（3D 表示の拡張）

PortableView は、3D ファイルの読み込み・3D ビューアー・3D サムネイルを DLL で差し替えたり追加したりできます。
本体だけでも STL / OBJ / 3MF を WPF（Viewport3D）で表示でき、プラグインはなくても動きます。

想定している使い方:

- **軽快なビューアーに差し替える** — HelixToolkit（SharpDX / DirectX 11）などを使ったビューアーを `IModelViewerFactory` で登録する
- **3D PDF の中身を表示する** — U3D / PRC を読める `IModelReader`（拡張子 `.u3d` / `.prc`）を登録すると、3D PDF の「3D 表示」ボタンが使えるようになる
- **形式を増やす** — 3MF / PLY / glTF などの `IModelReader` を登録すると、その拡張子のファイルがサムネイル一覧と「開く」画面に加わる（関連付けの一覧には出ない）

## 置き場所

`PortableView.exe` と同じ場所の `plugins` フォルダーに置きます。

```
PortableView.exe
plugins\
  MyReader.dll                ← 依存 DLL が無いもの
  HelixViewer\                ← 依存 DLL があるものはフォルダーごと
    HelixViewer.dll           ← 入口の DLL 名はフォルダー名と同じにする
    HelixToolkit.Wpf.SharpDX.dll
    SharpDX.dll ...
```

- プラグインは 1 つずつ別の AssemblyLoadContext に読み込まれます。依存 DLL はそのフォルダーから解決されるので、ほかのプラグインや本体の `lib` と版が違っても衝突しません
- `PortableView.dll`（契約の型）だけは本体のものを共有します。**プラグインのフォルダーに PortableView.dll を置かないでください**（置いても使われません）
- 読み込めたもの・失敗したものは「ヘルプ > プラグイン…」で確認できます
- 読み込みは起動時に 1 回だけです。入れ替えたら PortableView を再起動してください

## 作り方

1. `net8.0-windows`・`UseWPF`・x64 のクラスライブラリを作る
2. 本体の `PortableView.dll` を参照する（`Private=false` にして出力にコピーしない）
3. `IPortableViewPlugin` を実装した public クラスを作り、`Register` で機能を登録する

見本: [`PluginSamples/SampleOffReader`](../PluginSamples/SampleOffReader)（OFF 形式を読む `IModelReader`）

```csharp
public sealed class Plugin : IPortableViewPlugin
{
    public string Name => "My 3D";
    public string Version => "1.0";
    public int ApiVersion => PluginApi.Version;   // 作ったときの版。本体より新しいと読み込まれない

    public void Register(IPluginRegistry registry)
    {
        registry.AddModelReader(new MyReader());          // 読み込み
        registry.AddModelViewer(new MyViewerFactory());   // ビューアー
        registry.AddThumbnailRenderer(new MyThumbnails()); // サムネイル
    }
}
```

見本のビルド（本体を先に debug ビルドしておく）:

```bash
dotnet build PluginSamples/SampleOffReader -c Debug
```

## 契約（`PortableView.Plugins` 名前空間）

定義は [`Plugins/PluginContracts.cs`](../Plugins/PluginContracts.cs) にあります。

| 型 | 役割 | 呼ばれるスレッド |
| :--- | :--- | :--- |
| `IModelReader` | ファイル（またはバイト列）→ `ModelData` | ワーカー |
| `IModelViewerFactory` / `IModelViewer` | 画面に置く 3D ビューアー | UI |
| `IModelThumbnailRenderer` | `ModelData` → サムネイル画像（Freeze 済み） | ワーカー |

### ModelData

表示ライブラリに依存しない形です。部品（`ModelPart`）ごとに次を持ちます。

- `Positions` — 頂点座標 `x, y, z, x, y, z, …`（float）
- `Normals` — 頂点法線（省略可。null なら表示側で求める）
- `Indices` — 三角形の頂点番号（3 つで 1 面）
- `Color` — `0xAARRGGBB`（省略可）

`UpAxis` は上方向です（STL と 3MF は Z、OBJ は Y）。カメラの初期の向きに使います。
`Warnings` に入れた文字列は画面左下に表示されます。

### 優先順位

- 読み込み: 同じ拡張子は `Priority` の大きいものを使う（内蔵の STL / OBJ / 3MF は 0）
- ビューアー: `Priority` が最も大きいものを使う（内蔵は 0）。作成に失敗したら内蔵に戻る
- サムネイル: `Priority` の大きい順に試し、null や例外なら次へ（最後は内蔵）

### IModelThumbnailRenderer の注意

- **`RenderTargetBitmap` で 3D（`Viewport3D` など）を描かない。** WPF は 3D を画像に描くときも内部で Direct3D 9 を使い、
  画面の窓の描画と重なると d3d9.dll 内で互いに待ち合って止まる（起動時に窓が出なくなる）。
  内蔵のサムネイルはこのため Direct3D を使わず、CPU で三角形を塗っている

### IModelViewer の約束

- `View` は背景を透明にしておく（本体の背景色設定が見えるように）
- ホイールは本体が受けて `Zoom(factor)` を呼ぶ（設定の「ホイール = ファイル送り」と両立させるため）
- 「全体表示（F）」で `ResetView()` が呼ばれる
- マウスのドラッグ・ダブルクリックはビューアーが自分で扱う

## 3D PDF について

本体は PDF のファイルを直接調べ、`/Subtype /U3D` または `/PRC` の 3D ストリームを見つけます（pdfium は 3D を描かないため）。

- サムネイルは従来どおり 1 ページ目の画像です
- 開くと、ページの画像の上に「3D モデルが含まれています（形式・サイズ）」の帯を出します
- 「3D データを保存…」で、展開した U3D / PRC をファイルに書き出せます（FlateDecode のみ対応。暗号化された PDF は不可）
- `.u3d` / `.prc` の `IModelReader` があると「3D 表示」ボタンが有効になり、取り出したデータを `ModelSource.FromBytes` で渡します。
  `ModelSource.FilePath` は PDF のパス、`FileName` は「PDF名.u3d」です
- 同じ読み込みは、単体の `.u3d` / `.prc` ファイルを開いたときにも使われます

## 版の扱い

`PluginApi.Version` は互換性のない変更をしたときだけ上げます。
メンバーを足すだけの変更では上げないので、古いプラグインはそのまま動きます。
