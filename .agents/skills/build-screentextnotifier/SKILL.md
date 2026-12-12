---
name: build-screentextnotifier
description: >-
  Builds, cleans, and publishes the ScreenTextNotifier .NET 10 WPF application
  for Windows (win-x64). Use this skill when the user asks to build, compile,
  restore, clean, or publish ScreenTextNotifier, or when verifying code changes
  with a Debug build or Release single-file publish.
---

# Build ScreenTextNotifier

Build and publish instructions for `ScreenTextNotifier` (`net10.0-windows10.0.19041.0`, WPF, `win-x64`).

## Prerequisites

- **.NET SDK**: .NET 10 SDK (`dotnet --list-sdks` should include `10.0.x`).
- **OS**: Windows (`win-x64` target with `UseWPF` and `net10.0-windows10.0.19041.0`).
- **NuGet packages**: If packages have not been restored yet (for example on a fresh clone), restore first so `$(NuGetPackageRoot)` resolves `RapidOcrNet` 4.2.0 model files:
  ```powershell
  dotnet restore ScreenTextNotifier\ScreenTextNotifier.csproj
  ```

## Workflows

### 1. Debug Build (Default Development Build)

Matches the default VS Code build task in `.vscode/tasks.json`:

```powershell
dotnet build ScreenTextNotifier\ScreenTextNotifier.csproj -c Debug
```

**Verification:**
- Confirm exit code `0` with 0 errors.
- Output binary: `ScreenTextNotifier\bin\Debug\net10.0-windows10.0.19041.0\win-x64\ScreenTextNotifier.dll` (and `ScreenTextNotifier.exe`).

### 2. Release Single-File Publish

`ScreenTextNotifier.csproj` already enables `PublishSingleFile`, `SelfContained`, `RuntimeIdentifier` (`win-x64`), `IncludeNativeLibrariesForSelfExtract`, and `DebugType=embedded`. Run:

```powershell
dotnet publish ScreenTextNotifier\ScreenTextNotifier.csproj -c Release
```

**Verification:**
- Confirm exit code `0`.
- Verify the single-file executable exists at:
  `ScreenTextNotifier\bin\Release\net10.0-windows10.0.19041.0\win-x64\publish\ScreenTextNotifier.exe`

### 3. Clean Build

To clear previous build artifacts before a fresh build or publish:

```powershell
dotnet clean ScreenTextNotifier\ScreenTextNotifier.csproj -c Debug
dotnet clean ScreenTextNotifier\ScreenTextNotifier.csproj -c Release
```

## Project-Specific Build Behavior

- **Embedded OCR Models**: `DisableRapidOcrLooseModelCopy` in `ScreenTextNotifier.csproj` prevents loose ONNX model files from being copied to output. Instead, `ch_PP-OCRv5_mobile_det.onnx`, `ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx` (from `$(NuGetPackageRoot)rapidocrnet\4.2.0\models\v5\`), `Models\ocr\ch_PP-OCRv5_rec_mobile.onnx`, and `Models\ocr\ppocrv5_dict.txt` are embedded as `EmbeddedResource`s.
- **Publish Trimming of Static Libs**: `RemoveOnnxRuntimeStaticLibraries` strips `onnxruntime.lib` and `onnxruntime_providers_shared.lib` from the publish output.
- **Runtime Config**: Do not commit `config.json` generated next to the executable (ignored via `.gitignore`).
