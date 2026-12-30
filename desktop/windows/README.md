# NewPhoto Windows 离线编辑器

独立 WinForms 客户端，不依赖 Rust 服务，不接入其账号、配额或任务队列。支持调色、裁剪、历史记录、批量导出和框选美颜。默认离线；手动关闭离线模式并确认后，文生图直接调用 OpenAI，可能收费。

## 构建与自检

在 Windows x64、.NET Framework 4.8 上，从本目录运行 PowerShell：

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /codepage:65001 /target:winexe /out:NewPhoto.exe /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Security.dll *.cs Installer\Updates.cs
.\NewPhoto.exe --test | Out-String
```

## 可选智能美颜

准备带 Tcl/Tk 的 Python 3.11，运行 `py -3.11 -m venv .venv` 和 `.\.venv\Scripts\python.exe -m pip install numpy opencv-python pillow onnxruntime`。也可以用环境变量 `NEWPHOTO_PYTHON` 指向已有环境的 Python 可执行文件。将有权使用的 106 点模型放在 `models/2d106det.onnx`，或通过 `NEWPHOTO_LANDMARK_MODEL` 指定绝对路径。模型不随仓库发布，请遵守其使用许可。脚本须与程序同目录。

自动检测正脸，漏检可手动框选。切换时分别保留每张脸的参数和点修记录。单人使用「应用当前」；多人逐个勾选「将当前人脸加入合并」后点击「合并已选」。仅浏览不会加入。单脸选区长边限制为 2400 像素，交叠区域按检测顺序处理。拖动滑块先显示快速预览，停止后细化；应用时按原始选区尺寸处理。临时 PNG 存在用户临时目录，正常退出处理流程后删除；程序异常退出时可能残留。人脸编辑不套用到批量导出。

可选测试：将 `NEWPHOTO_TEST_PHOTO` 设为本机有权使用、能检测到至少两张清晰正脸的样图绝对路径，执行 `.\.venv\Scripts\python.exe -I portrait_local.py test`。测试检查像素变化和应用回读，不评价美颜质量。

## 3.0 本地引擎与安装包

使用 Windows x64、Python 3.11（含 Tk）、PyInstaller 6.16、OpenCV headless 4.12、NumPy 2.2、Pillow 11 和 onnxruntime-directml 1.23。将自行获授权的 `u2netp.onnx`、`gfpgan_1.4.onnx` 与 `2d106det.onnx` 放在同一目录。运行 `./Build.ps1 -Python <python.exe> -Models <模型目录> -Output <全新输出目录>`。本地打包仅供本人使用，不授予模型再分发或商用权。请在重新分发前审查各组件许可。安装包 `--verify` 在当前目录下测试解压、更新和回滚；请使用短路径。

- 「人像」：GPU 用于抠图和换底，无法启用 DirectML 或超时则回退 CPU。GFPGAN 默认走 CPU。高清修复处理最大正脸，生成的细节可能与本人不同。换底与证件照根据最大人脸位置等比居中裁切；仅保证像素尺寸，不保证满足审核规定。人像工具生成新的扁平画布，先保存原作品。
- 「作品」：保存历史仅记录最近 40 个手动导出路径。草稿和路径以当前 Windows 用户身份加密，正常退出将清除本次草稿；异常恢复不包含图层和撤销记录。个人预设仅保存参数。
- 默认离线。关闭离线后首次检查 GitHub `ywy151151/NewPhoto` 的 `desktop-vX.Y.Z` 稳定版。未固定更新公钥时只提示查看发布页面，不执行未验证安装包。详见 Installer/Updates.cs。
