# 漫画 OCR 替换与 NativeAOT 验证

设备策略与下文工作进程协议已由[漫画推理默认使用 GPU 与 NativeAOT 验证](漫画推理默认GPU与NativeAOT验证-2026-12-05.md)更新。下文保留 OCR 更换当天的实测记录。

2026-12-05，Windows 11 x64。阅读器采用 PP-OCRv6 Manga v0.3 检测、PaddleOCR-VL 1.8 BF16 识别。首次升级后在「设置 → 界面与阅读 → 漫画翻译」的「本地模型」准备共用识别资源，约 1.82 GB。Hy-MT2 使用「下载并准备模型」，JMangaTranslator-Fast 使用「同意许可并准备模型」。校验通过的翻译权重和当前选择可继续使用。 [权重、许可证与目录](MODEL_DEPLOYMENT.md) · [替换前对照](PaddleOCR-VL-1.8-漫画识别对照-2026-12-05.md)

## 架构决策

- 保留检测、裁块识别和气泡分组独立。PP-OCRv6 Manga 输出检测结果，生产代码保留原页四边形、阅读顺序、气泡归组与译文坐标关系。PaddleOCR-VL 对保留方向的 RGB 裁块使用固定 `OCR:` 提示。本次替换移除 PP-OCRv5 检测器、CTC 识别器与词表依赖。上次整页 `Spotting:` 只有单页证据，产品用专用检测器保留这些几何关系。
- 识别与翻译均在原有无窗工作进程运行。JManga 模式使用 ONNX Runtime CPU 检测与翻译，ggml CPU 识别。Hy-MT2 模式使用 DirectML 检测，Vulkan 识别及翻译。语言模型、视觉投影与原生 ABI 均固定，发行包使用同一 llama.cpp `b12650` 归档中的 mtmd 与 CPU 插件。优化 CPU 插件选择基于实际 CPUID、Windows 可用的扩展寄存器状态及原生插件注册。运行过程中只使用本地页面和权重。 [原生版本与模型来源](MODEL_DEPLOYMENT.md)
- 第 2 版进程响应分别记录实际检测和识别后端。空读数以及输入或输出达到模型资源上限的区域标为待复核，正常区域继续翻译。位置、待复核状态和译文沿现有双语文本及气泡覆盖层传递。取消时先等待当前原生调用结束，再回收临时输入或清空本块上下文。
- 配置沿用原模型目录和翻译选项。新识别资源使用独立文件名及子目录，回执以新清单中全部资源的路径、长度及时间戳为准。替换识别权重会使两个翻译模式的旧回执失效。实际验证从旧 OCR 文件与已有 JManga 权重开始，只补装三份 OCR，收到完整响应并校验后提交文件。16 项安装、切换与路径检查通过。 [安装验证与回执](MODEL_DEPLOYMENT.md)

## 实测范围与计时

主机为 Windows 11 x64 26300、Core i5-13600KF、GeForce RTX 5070 Ti 16 GB、NVIDIA 驱动 617.14，使用 .NET SDK 11.0.100、ONNX Runtime 1.23.0、llama.cpp b12650 与官方 BF16 GGUF。上次对照的 300 个 CUDA 裁块使用 Transformers/Safetensors，这里的原生结果独立统计。

| 原生探针 | 样本 | 结果 | 时间口径 |
| --- | --- | --- | --- |
| CPU Haswell 识别 | 19 个合成裁块 | 19/19 完全匹配，CER 0% | 预载原生会话、读 RGB 后计单框识别，P50 1395.30 ms、P95 1866.69 ms |
| Vulkan 识别 | 同一合成框，先冷后复用 | 两次输出一致 | 加载 1882 ms，首次识别 8279 ms，同会话第二次 58 ms。首次包含驱动初始化开销 |
| Vulkan 识别与 Hy-MT2 共驻 | 同一进程各运行一次合成 OCR 与翻译，再次调用 OCR | Hy-MT2 33 层卸载至 Vulkan，重复 OCR 与首次一致 | 进程峰值工作集 2,317,549,568 B。该数值为进程 RAM，显存未单独测量 |

识别准确率沿用 NFKC、首尾空白清理及逐框 Unicode 码位编辑距离。模型加载、单框识别、整页检测与翻译的统计边界分开。真实样本及其文本保留在原有授权 QA 内，报告仅列汇总。

独立 C# 整页 OCR 基准走生产检测与识别，两张合成页的 30 个真值框均匹配，30/30 完全匹配，无误检与 OCR 待复核，CER 为 0%。两张真实 QA 页的三个既有气泡按位置汇总，实际识别链的编辑数从 PP-OCRv5 的 14/48 降至 3/48。去标点后从 4/38 降至 0/38。新版各泡保留一个对白组，未跨泡，观察框从 9 个减至 8 个。真实裁块单独识别的结果另见[替换前对照](PaddleOCR-VL-1.8-漫画识别对照-2026-12-05.md)。 [合成基准](../tools/translation/ocr-benchmark/benchmark.py)

## NativeAOT 与阅读器

从全新 Windows x64 NativeAOT 输出执行测试，25 个原生资产的 SHA-256 校验一致。用生产持久工作进程完成首张合成页，发出后一请求并在视觉编码开始时取消，随后在同一进程完成另一张合成页。

| R4 工作进程 | 观察区 | OCR 待复核 | 已接纳译文 | OCR / 翻译模型加载 / 翻译 | IPC 墙钟时间 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Hy-MT2 首个页面 | 15 | 0 | 14/15 | 13859 / 1761 / 6395 ms | 22.059 s |
| Hy-MT2 复用后页面 | 15 | 0 | 13/15 | 882 / 0 / 498 ms | 1.381 s |
| JManga 首个页面 | 15 | 0 | 15/15 | 30924 / 2572 / 672 ms | 34.180 s |
| JManga 复用后页面 | 15 | 0 | 15/15 | 21665 / 0 / 684 ms | 22.351 s |

Vulkan 路径的取消在视觉编码开始后发出，29 ms 内收到取消确认，进程继续复用并正常退出。三个分阶段数字来自工作进程内部计时，OCR 包含页面解码、检测、裁块识别及按需加载。IPC 墙钟时间从发出请求到收到完整响应。首个与复用后页面内容不同，CPU、GPU 冷步部分重叠，计时用于确认该次交互范围。已接纳译文为通过应用输出检查的区域数。包内真实工作进程未采样显存。

R2 的 CPU 验证发现 NativeAOT 的托管指令集探测会受编译目标限制，在实机支持 AVX2 的情况下选到了通用插件。该诊断单框的视觉编码耗时 30.126 秒。改为直接核对 CPUID 与 Windows 保存的扩展状态后，R4 日志确认加载 Haswell 插件，JManga 全链实际使用 `CPUExecutionProvider`、`CPU`、`OnnxRuntimeCpu`。

R4 产物的 `--ui-smoke` 通过。`--ui-audit` 无错误，共生成 140 张截图，其中漫画翻译设置页深浅主题各六张。视口分别为 1240 × 760、920 × 760、740 × 760、640 × 760、540 × 760、540 × 420 DIP。设置页无横向溢出，抽查浅色最小窗口可见新版文案正常换行、按钮可纵向滚动访问，深色 740 DIP 文案完整。

定向托管回归 88/88 通过，包含启用真实权重的 CPU 和 Vulkan 原生线程取消与复用检查，并覆盖设置、安装取消、进程回包及阅读器叠层。测试结果见 `ui-r4.xml`。

## 复现

使用 PowerShell 7，在仓库根目录准备模型以及运行库。模型目录应含[部署文档](MODEL_DEPLOYMENT.md)列出的权重。用 `tools/translation/Prepare-NativeAssets.ps1` 按脚本注明的固定归档和 SHA-256 生成完整目录，已有 b12650 旧目录也需补齐 mtmd 和 Haswell 插件。以下 `.qa/` 路径独立于用户图库和数据目录。

```powershell
$q = (New-Item -ItemType Directory -Path '.qa/ocr-vl-verify' -Force).FullName
$scratch = (New-Item -ItemType Directory -Path "$q/temp" -Force).FullName
$env:TMP = $env:TEMP = $scratch
$native = (Resolve-Path -LiteralPath '<已准备的原生库目录>').Path
$models = (Resolve-Path -LiteralPath '<已校验的 Hy-MT2 和新版共用模型目录>').Path
$cpuModels = (Resolve-Path -LiteralPath '<已校验的 JManga 和新版共用模型目录>').Path
$suite = "$q/synthetic"
python -B tools/translation/ocr-benchmark/benchmark.py generate $suite

dotnet restore src/EhViewerForPc -r win-x64 --artifacts-path "$q/build" -p:PublishAot=true
dotnet publish src/EhViewerForPc -c Release -r win-x64 --no-restore --artifacts-path "$q/build" -m:1 -p:PublishAot=true -p:MangaTranslationNativeDirectory="$native" -p:UseSharedCompilation=false -o "$q/publish"

$exe = "$q/publish/EhViewerForPc.exe"
$probe = '.qa/ocr-vl-integration-20261205/probe-worker.py'
python -B $probe $exe $models hy-mt2-manga-zh-hans "$suite/pages/05.png" "$suite/pages/16.png" "$q/worker-events.txt" --cancel > "$q/worker-summary.json"
python -B $probe $exe $cpuModels jmanga-fast-v1 "$suite/pages/05.png" "$suite/pages/16.png" "$q/cpu-worker-events.txt" > "$q/cpu-worker-summary.json"
& $exe --ui-audit --data-dir "$q/audit-data" --out "$q/audit"
& $exe --ui-smoke --data-dir "$q/smoke-data" --out "$q/smoke"
```

定向回归可使用 xUnit v3 进程内 runner，依次传入 `-class '*MangaTranslation*' -class '*MangaOcr*' -class '*JMangaDialogueRecoveryTests' -class '*ReaderAutoTranslationTests' -class '*PaddleOcrVlNativeTests' -parallel none`。将 `EHVIEWER_PADDLEOCR_NATIVE_FIXTURE` 指向含 `paddleocr-vl-1.8/`、`prepared-native/` 和合成样本 `05-01.rgb` 的目录，并设置 `EHVIEWER_PADDLEOCR_NATIVE_VULKAN=1`。

持久进程探针及 Hy-MT2、JManga 两个前缀的 `*-r4.summary.json`、`*-r4-events.txt`，整页 OCR 汇总 `synthetic-gpu.metrics.json`、`authorized-gpu.metrics.json`，界面报告 `ui-audit-r4/audit.json`、`ui-smoke-r4/ui-smoke.json` 均位于 `.qa/ocr-vl-integration-20261205/`。原生单框及共驻探针源文件和输出位于 `.qa/ocr-native-vl18-20261205/`。本地探针及输出由 Git 忽略。也可手动用阅读器打开生成的两页，验证「翻译本页」及双语文字。权重、AOT 产物和中间构建可重建。

## 剩余验证边界

两张真实 QA 原页只适合做同位置回归。真实漫画覆盖范围、不同字号下的振假名、8 GB 显存、AMD/Intel 显卡、长批次内存和速度、Windows 10 实机及 MSIX 安装过程仍需独立验证。通用 x64 插件在本机试跑过，尚未在无 AVX2 的老机器上验证。
