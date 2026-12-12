# ソフトウェア開発仕様書：画面領域監視・文字列検知音声通知ツール

## 1. プロジェクト概要
Windowsデスクトップ上の任意の矩形領域（ROI: Region of Interest）をユーザーにGUIで指定させ、その領域内に特定の文字列が出現した瞬間に音声通知を行う常駐型デスクトップアプリケーション。

## 2. 技術スタック・開発環境
AIによる実装を前提とし、外部NuGetパッケージへの依存を、OCR・音声再生などWindows標準APIで代替できない機能に限定する。

* **言語 / フレームワーク:** C# 12 / .NET 8.0 (`net8.0-windows10.0.19041.0` 以上)
* **UIフレームワーク:** WPF (Windows Presentation Foundation)
* **OCRエンジン:** RapidOCR (`RapidOcrNet` / PP-OCRv5 ONNXモデル)
* **OCR GPU実行:** DirectMLを優先したONNX Runtime execution provider選択（ROCm/HIPは対応ランタイム導入環境向け明示指定、CPUフォールバック）
* **画面キャプチャ:** `System.Drawing.Common` (`Graphics.CopyFromScreen`)
* **音声再生:** `System.Media.SoundPlayer` (WAV再生) および SAPI5 COM (`SAPI.SpVoice`) (テキスト読み上げ)
* **設定保存:** `System.Text.Json` (ローカルJSONファイル)

> **【AI実装者への重要指示】**
> `.csproj` の `<TargetFramework>` は `net8.0-windows10.0.19041.0`（またはそれ以降のWindows 10/11 SDKバージョン）を指定すること。RapidOCRのONNXモデルは単一ファイル発行に含め、初回起動時にアプリ固有のローカルディレクトリへ展開すること。

---

## 3. システム要件・非機能要件

1. **高DPI・マルチモニター完全対応:**
   * `app.manifest` にて `PerMonitorV2` を有効化すること。
   * メインモニターの左や上に配置されたサブモニター（**マイナス座標**が発生する環境）でも、範囲選択枠の描画と画面キャプチャの座標が1ピクセルもズレないこと。
2. **低CPU負荷設計（差分スキップ機構）:**
   * 監視ループ内で毎フレームOCRを実行せず、前回キャプチャした画像のピクセルデータ（バイト配列）と今回の画像を比較し、**変化がない場合はOCR処理をスキップ**すること。
3. **非同期処理とUIスレッドの分離:**
   * 監視ループはバックグラウンドスレッド（`Task.Run` + `PeriodicTimer` + `CancellationToken`）で実行し、メインウィンドウのUI操作をブロックしないこと。
4. **単一ファイル発行対応:**
   * `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true` で単一の `.exe` ファイルとしてビルド可能であること。

---

## 4. 機能仕様

### 4.1 画面範囲選択オーバーレイ機能 (`RegionSelectorWindow`)
* **起動:** メイン画面の「範囲指定」ボタン押下で起動。
* **表示仕様:**
  * 仮想スクリーン全体（`SystemParameters.VirtualScreenLeft`, `SystemParameters.VirtualScreenTop`, `SystemParameters.VirtualScreenWidth`, `SystemParameters.VirtualScreenHeight`）を覆う、枠線なし（`WindowStyle="None"`）・最前面（`Topmost="True"`）・半透明黒背景（`AllowsTransparency="True"`, `Background="#4D000000"`）のウィンドウを生成する。
* **操作仕様:**
  * マウス左ボタン押下（`MouseLeftButtonDown`）で始点を記録。
  * マウス移動（`MouseMove`）で選択範囲を赤い枠線（`Rectangle`）でリアルタイム描画し、現在の選択サイズ（`W x H`）をテキスト表示する。
  * マウス左ボタン離上（`MouseLeftButtonUp`）で確定し、物理ピクセル単位の絶対座標 `Rect(X, Y, Width, Height)` を返す。
  * `Esc` キー押下または右クリックでキャンセル。
* **DPI変換処理:**
  * WPFの論理座標（DIP）と `Graphics.CopyFromScreen` が要求する物理ピクセル座標のズレを防ぐため、`PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice` を用いて物理ピクセル座標へ変換すること。

### 4.2 監視・OCRエンジン機能 (`ScreenCaptureHelper` / `OcrService`)
* **キャプチャ処理:**
  * 指定された物理座標 `System.Drawing.Rectangle` を `Bitmap` にキャプチャする。
* **画像前処理（精度向上）:**
  * 小さな文字の認識率を高めるため、キャプチャした画像が小さい場合（例: 高さ100px未満）はバイキュービック補間（`InterpolationMode.HighQualityBicubic`）で **2倍に拡大** するオプションを設ける。
  * `System.Drawing.Bitmap` をPNG形式のバイト配列に変換し、RapidOCRが処理する `SkiaSharp.SKBitmap` へ変換する。
* **OCR実行:**
  * `RapidOcr` にPP-OCRv5の検出・方向分類・日本語対応認識モデルを読み込んで使用する。
  * execution providerを「自動（DirectML優先）」「DirectML」「ROCm/HIP」「CPU」から選択できる。WindowsのAMD RadeonではDirectMLをGPU経路として使用する。
  * 明示したプロバイダーの初期化に失敗した場合は黙ってCPUへ切り替えず、UIへ原因を表示する。
  * 認識結果 `OcrResult.StrRes` からホワイトスペース（スペース・改行・タブ等）をすべて除去した文字列を取得する。
* **マッチング判定:**
  * **部分一致（デフォルト）:** ターゲット文字列が含まれているか判定（大文字・小文字の区別オプション付き）。
  * **正規表現モード:** チェックボックスがONの場合、`Regex.IsMatch` で判定。

### 4.3 トリガー制御（状態遷移・エッジ検出）
文字が表示されている間ずっと通知が鳴り続けるのを防ぐため、状態管理を行う。

* **エッジ検出モード（デフォルト）:**
  * `isDetected` フラグを保持する。
  * 「文字列を検知」かつ `isDetected == false` の場合のみ通知を発火し、`isDetected = true` にする。
  * 「文字列が非検知」になったタイミングで `isDetected = false` にリセットする。
* **クールダウンタイマー（補助設定）:**
  * 通知発火後、指定秒数（例: `0` 〜 `60` 秒）は再通知を抑制する。

### 4.4 音声通知機能 (`NotificationService`)
以下の3種類からユーザーが選択可能とする。
1. **Windowsシステム音:** `SystemSounds.Exclamation.Play()` など。
2. **任意のWAVファイル:** 指定パスの `.wav` ファイルを `SoundPlayer.Play()` で非同期再生。
3. **音声読み上げ (TTS):** `SAPI.SpVoice` の非同期読み上げで任意のテキスト（プレースホルダー `{text}` で検知した文字列そのものを埋め込み可能）を読み上げ。WindowsにインストールされたSAPI5音声（声色）を選択可能。

### 4.5 検知・通知設定の登録

* OCR対象となる監視範囲は全設定共通の1か所のみとする。
* 監視文字列と通知方法は1件の設定としてペアで登録する。
* 1件の設定には、監視文字列、正規表現・大文字小文字区別、通知方法を含める。
* 設定は同時に最大10件まで登録でき、追加・削除・選択編集ができる。
* 監視間隔、クールダウン、100px未満画像の2倍拡大、音声読み上げの声色は全設定共通とする。
* 共通範囲を1回OCRし、その認識結果を登録済みの全設定に判定する。各設定は独立したエッジ検出状態を持つ。

### 4.6 メインUI仕様 (`MainWindow`)
シンプルで実用的な1画面構成とする。

| UI要素 | コントロール | 説明 |
| :--- | :--- | :--- |
| **範囲指定ボタン** | `Button` | `RegionSelectorWindow` を開き、取得した座標 `(X, Y, W, H)` をラベルに表示する。 |
| **プレビュー枠** | `Image` | 現在監視対象となっている領域の最新キャプチャ画像をリアルタイム表示する（範囲ズレ確認用）。 |
| **監視文字列入力** | `TextBox` | トリガーとなる文字列を入力する。 |
| **正規表現オプション** | `CheckBox` | 入力文字列を正規表現として扱うかどうかの切り替え。 |
| **拡大前処理オプション** | `CheckBox` | 小さい文字の認識率を上げるための2倍拡大処理のON/OFF。 |
| **監視間隔 (ms)** | `TextBox` | ポーリング間隔（デフォルト: `500` ms、最小 `100` ms）。 |
| **OCR実行** | `ComboBox` | 次回起動時に使用するONNX Runtime execution provider（自動、DirectML、ROCm/HIP、CPU）。 |
| **クールダウン (秒)** | `TextBox` | 連続通知防止の待機秒数（デフォルト: `3` 秒）。 |
| **通知方法選択** | `ComboBox` | 「システム音」「WAVファイル」「音声読み上げ」の選択、およびファイル参照ボタン・テスト再生ボタン。 |
| **声色** | `ComboBox` | 音声読み上げ時に使用するWindowsインストール済み音声（全設定共通）。 |
| **開始 / 停止ボタン** | `Button` | 監視ループの開始・停止トグル。状態に応じてボタン色とテキストを変更。 |
| **認識中テキスト表示** | `TextBlock` | 現在のOCR生認識結果をリアルタイム表示するデバッグ領域（調整用）。 |
| **検知ログ表示** | `ListBox` | `[HH:mm:ss] 検知: "認識されたテキスト"` の形式で直近50件の履歴を表示。 |

### 4.7 設定の永続化 (`ConfigManager`)
* アプリの終了時（`Window.Closing`）に実行ファイルと同階層の `config.json` へ登録済み設定（最大10件）を自動保存し、次回起動時に復元する。
* 保存対象は共通の監視座標、監視間隔、クールダウン、拡大設定、OCR execution provider、声色、および各設定の検知条件、通知方法、通知固有の値である。
* 旧形式の単一設定 `config.json` は読み込み時に1件目の設定として移行する。

---

## 5. ディレクトリ・クラス構成

```text
ScreenTextNotifier/
├── ScreenTextNotifier.csproj
├── app.manifest                        # PerMonitorV2 DPI設定
├── App.xaml / App.xaml.cs              # エントリーポイント・未処理例外ハンドリング
├── Models/
│   └── AppConfig.cs                    # 設定データモデル
├── Services/
│   ├── ConfigManager.cs                # JSON読み書き
│   ├── ScreenCaptureHelper.cs          # 画面キャプチャ・差分比較・画像変換
│   ├── OcrService.cs                   # RapidOCRラッパー・モデル展開
│   ├── NotificationService.cs          # 音声・TTS再生
│   └── MonitorWorker.cs                # バックグラウンド監視ループ制御
└── Views/
    ├── MainWindow.xaml / .cs           # メイン画面
    └── RegionSelectorWindow.xaml / .cs # 全画面範囲選択オーバーレイ
```

---

## 6. 実装時の重要技術メモ（エッジケース対策）

1. **画像・OCRリソースのメモリリーク防止:**
   * 監視ループは1秒間に数回回るため、`Bitmap`、`Graphics`、`MemoryStream`、`SKBitmap` は必ず `using` ステートメントで確実に破棄（`Dispose`）すること。RapidOCRエンジンもアプリ終了時に破棄する。
2. **画像差分比較の高速化:**
   * `Bitmap.GetPixel()` は極めて低速なため使用禁止。`Bitmap.LockBits()` を使用してメモリポインタ経由（`Marshal.Copy` または `Span<byte>`）でバイト配列を抽出し、`SequenceEqual` で高速に比較すること。
3. **マルチモニター環境でのウィンドウ配置:**
   * `RegionSelectorWindow` を開く際、WPFの仕様上、`WindowState="Maximized"` にするとプライマリモニターにしか最大化されない。必ず `WindowState="Normal"` のまま、`Left` / `Top` / `Width` / `Height` に `SystemParameters.VirtualScreen*` の値を手動設定すること。
4. **UIスレッドへの画像受け渡し:**
   * バックグラウンドスレッドでキャプチャした `Bitmap` をメイン画面の `Image` コントロールへプレビュー表示する際は、`BitmapSource`（`Freeze()` 済み）に変換してから `Dispatcher.Invoke` でUIへ渡すこと。