# NewPhoto Windows 离线编辑器

独立 WinForms 客户端，不依赖 Rust 服务，不接入其账号、配额或任务队列。支持调色、裁剪、历史记录、批量导出和框选美颜。默认离线；手动关闭离线模式并确认后，文生图直接调用 OpenAI，可能收费。

## 构建与自检

在 Windows x64、.NET Framework 4.8 上，从本目录运行 PowerShell：

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /codepage:65001 /target:winexe /out:NewPhoto.exe /r:System.Net.Http.dll /r:System.Web.Extensions.dll NewPhoto.cs StudioPlus.cs Face.cs Beauty.cs Portrait.cs
.\NewPhoto.exe --test | Out-String
```

## 可选智能美颜

准备带 Tcl/Tk 的 Python 3.11，运行 `py -3.11 -m venv .venv` 和 `.\.venv\Scripts\python.exe -m pip install numpy opencv-python pillow onnxruntime`。也可以用环境变量 `NEWPHOTO_PYTHON` 指向已有环境的 Python 可执行文件。将有权使用的 106 点模型放在 `models/2d106det.onnx`，或通过 `NEWPHOTO_LANDMARK_MODEL` 指定绝对路径。模型不随仓库发布，请遵守其使用许可。脚本须与程序同目录。

自动检测正脸，漏检可手动框选。切换时分别保留每张脸的参数和点修记录。单人使用「应用当前」；多人逐个勾选「将当前人脸加入合并」后点击「合并已选」。仅浏览不会加入。单脸选区长边限制为 2400 像素，交叠区域按检测顺序处理。拖动滑块先显示快速预览，停止后细化；应用时按原始选区尺寸处理。临时 PNG 存在用户临时目录，正常退出处理流程后删除；程序异常退出时可能残留。人脸编辑不套用到批量导出。

可选测试：将 `NEWPHOTO_TEST_PHOTO` 设为本机有权使用、能检测到至少两张清晰正脸的样图绝对路径，执行 `.\.venv\Scripts\python.exe -I portrait_local.py test`。测试检查像素变化和应用回读，不评价美颜质量。
