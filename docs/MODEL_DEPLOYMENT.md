# 漫画翻译模型部署

应用提供 JMangaTranslator-Fast v1 与 Hy-MT2 漫画日中微调，目标语言固定为简体中文。发行包附推理运行库，模型权重按需准备。升级时保留磁盘上的模型文件。早期官方版的设备策略和 Windows 实跑结果见[漫画推理默认使用 GPU 与 NativeAOT 验证](漫画推理默认GPU与NativeAOT验证-2026-12-05.md)。

1. 打开「设置 → 界面与阅读 → 漫画翻译」，选择 JMangaTranslator-Fast v1 或 Hy-MT2 漫画日中微调。若之前选过已停用的模型，需要重新选择。
2. 选择专用本机模型目录，或手输完整路径后按回车或移开焦点。目录通过校验后即生效，已有文件不会自动搬迁。要获取资源，点击「下载并准备模型」。JMangaTranslator-Fast 需点击「同意许可并准备模型」，其权重许可为 CC BY-NC-SA 4.0，仅限非商用。准备过程下载或复用 PP-OCRv6 Manga 检测器、当前识别器（默认 PaddleOCR-VL 1.8 漫画微调 Q8）和所选翻译权重，完成 SHA-256 校验后才设置就绪。完成必需资源后，同一次主动操作会尝试补齐约 3.75 MB 的 BubblePop 泡外拟声词过滤资源。已准备过模型时，点击「校验并补齐资源」即可尝试补装。BubblePop 缺失或校验未通过时，设置会提示气泡模型未启用，必需资源仍可使用。少量字词、版式和周围画面均符合条件的大号斜排音效仍可跳过翻译。允许取消并保留已完成资源。
3. 打开静态日文页并点击「翻译本页」。也可在阅读器开启自动翻译。明确标为中文且语言信息一致的作品整本跳过自动请求，验证模型时可手动点「翻译本页」。检测、可选 BubblePop 和 JMangaTranslator-Fast 优先使用 DirectML。PaddleOCR-VL 与 Hy-MT2 优先使用 Vulkan。每个阶段遇到 GPU 故障时独立回到 CPU。Windows x64 发行包附原生运行库，无需安装 Python。
4. 阅读器的执行详情会显示设备、后端、耗时和回退原因。恢复显卡或释放显存后可点「重试 GPU」。模型目录中同名文件校验失败时，应用保留该文件，请使用另一专用目录或自行处理冲突文件。

## 选择 OCR 识别器

新安装默认使用 PaddleOCR-VL 1.8 漫画微调 Q8。含检测器约 1.38 GB，官方 BF16 含检测器约 1.82 GB。两套识别权重分目录保存，各自记录与翻译模型组合的校验回执。切换只改变 OCR，复用已校验的检测器、气泡及翻译文件。阅读器「双语文本 → 执行详情」可核对本次使用的识别器。

### 从官方版升级

未指定识别器时，优先使用已校验的 Q8。若同一模型目录、同一翻译模型只有有效的官方版回执，阅读器仍可使用官方版，设置页会提示可准备漫画 Q8。

- 本地已有完整的两份 Q8 文件时，首次翻译会离线核对它们的 SHA-256。通过校验且共用文件仍有效时，应用写入独立回执并切换到 Q8。此过程不会联网下载权重。
- Q8 缺件或校验失败时，继续使用仍有效的官方版。应用会在临时读写失败的 30 秒后随下一次翻译重试，确认哈希不匹配后则在本次运行中等待文件变化再自动校验。要下载 Q8，请在设置中主动准备模型。应用保留已有官方版文件和回执。
- 两版都没有有效回执时，请先在设置中准备所选模型。若遇到同名文件冲突，按前述步骤处理。

### 指定版本

完全退出应用，在 PowerShell 中从发行目录启动。以下设置仅影响当前终端及其子进程。显式指定时仅使用该版本，缺少相应资源或回执时需主动准备。

```powershell
$env:EHVIEWER_MANGA_OCR_MODEL = 'official'
& .\EhViewerForPc.exe
```

要指定漫画 Q8，将上面的值换为 `'manga-ft-q8'`。取值忽略首尾空白和大小写，其他非空值沿用官方版。未设置或仅有空白时使用默认选择。要恢复默认，退出后运行以下命令。

```powershell
Remove-Item Env:EHVIEWER_MANGA_OCR_MODEL -ErrorAction SilentlyContinue
& .\EhViewerForPc.exe
```

## 固定权重

含检测器，默认漫画 Q8 合计 1,381,895,870 字节（约 1.38 GB），官方版合计 1,819,356,254 字节（约 1.82 GB）。以下文件为模型目录内的相对路径，下载源固定并逐文件校验大小和 SHA-256。离线缓存可放入相同结构的 `models/` 子目录，通过 `EHVIEWER_MANGA_TRANSLATION_ASSET_CACHE` 指向缓存根目录。

| 共用资源 | 文件 | 字节数 | 获取渠道 |
| --- | --- | ---: | --- |
| PP-OCRv6 Manga v0.3 检测器 | `manga-det-v6.onnx` | 1,816,958 | 首选 HF 镜像，备用为[作者固定发布版本](https://huggingface.co/Kellenok/PP-OCRv6_manga/tree/d65838996a00ef6b1c73ca3a700d7a8c5fbbef8a) |
| PaddleOCR-VL 1.8 BF16 识别器 | `paddleocr-vl-1.8/PaddleOCR-VL-1.8-GGUF.gguf` | 935,768,736 | 首选官方 [ModelScope 固定提交](https://www.modelscope.cn/api/v1/models/PaddlePaddle/PaddleOCR-VL-1.8-GGUF/repo/files?Revision=c4d04eb93b9ddd7f36bac9343710b4419affeb23)，备用为[官方 HF 固定提交](https://huggingface.co/PaddlePaddle/PaddleOCR-VL-1.8-GGUF/tree/59bac6aaac507c161093befc4172bd51e16b4a22) |
| PaddleOCR-VL 1.8 BF16 视觉投影 | `paddleocr-vl-1.8/PaddleOCR-VL-1.8-GGUF-mmproj.gguf` | 881,770,560 | 与识别器同版本 |
| 漫画微调版 Q8_0 识别器 | `paddleocr-vl-1.8-manga-ft/PaddleOCR-VL-1.8-manga-ft-Q8_0.gguf` | 498,309,152 | 首选 HF 镜像，备用为 [rroke 固定提交](https://huggingface.co/rroke/PaddleOCR-VL-1.8-manga-ft-GGUF/tree/b1dd79235f0565edf769cf6933a34208b59140b3) |
| 漫画微调版 BF16 视觉投影 | `paddleocr-vl-1.8-manga-ft/PaddleOCR-VL-1.8-manga-ft-mmproj-BF16.gguf` | 881,769,760 | 与漫画微调版识别器同版本 |
| BubblePop 泡外拟声词过滤（可选） | `bubblepop.onnx` | 3,752,020 | [作者固定提交](https://github.com/letmutex/bubble-pop/tree/4d061822eb75994f8d9cc9c610d518654a8e4df0) |

共用资源许可为 Apache-2.0。国内检测镜像和官方 ModelScope GGUF 源均支持 HTTPS 字节区间下载。完整校验值、固定提交和备用下载 URL 见 [backend-assets.tsv](../tools/translation/backend-assets.tsv)。

漫画微调版两份 GGUF 合计 1,380,078,912 字节，加上共用检测器为 1,381,895,870 字节（约 1.38 GB）。[rroke 的 GGUF 说明](https://huggingface.co/rroke/PaddleOCR-VL-1.8-manga-ft-GGUF/blob/b1dd79235f0565edf769cf6933a34208b59140b3/README.md)标明来源为 [sorryhyun 的 v1-preview 微调](https://huggingface.co/sorryhyun/paddleocr-vl-1.8-manga-ft/tree/4b4c67e2c87b16fb4917c0cfe731e80331b43c70)，权重采用 Apache-2.0。该版本面向日文、中文、韩文漫画裁块。应用使用 `OCR:` 识别主体文字，漫画 Q8 每框最多生成 128 个词元。官方版保留 512 个词元上限。两版遇到持续循环的输出都会提前中止并标为待复核。

2026-12-19 通过清单首选的 HF 国内镜像（`hf-mirror.com`）下载两份漫画 Q8 资源。此次独立下载按 4 MiB 分段，文字模型 119 段，视觉投影 211 段，均一次成功，最终长度与 SHA-256 符合清单。分段统计仅记录本次下载。使用上述固定转换版评测，[上游微调仓库](https://huggingface.co/sorryhyun/paddleocr-vl-1.8-manga-ft)较新版本的测试数据不能直接套用。

[真实页对照与复核方法](漫画Q8与官方模型真实对照-2026-12-19.md)使用 Windows x64、RTX 5070 Ti、托管 Release 与 JMangaTranslator-Fast。7 张日文页每版各 14 次暖机请求，工作进程整页中位耗时由官方版 1480.9 ms 降至 Q8 的 1029.1 ms，不含阅读器绘制。62 组日文对白中整组识别正确由 54 组增至 60 组，改善集中在同一本低清漫画。920 × 760 DIP 下原文墨迹覆盖至少 95% 的组数由 36 增至 39。该次对照使用旧版语言判断，两版当时都有中文重译和小窗显示不全，Q8 在中文样本上显示了更多音效。后续改动见[语言判断实测](自动翻译语言判断实测-2026-12-19.md)与[原位排版复测](真实漫画自动翻译与原位排版复测-2026-12-19.md)。这组结果不能推断其他书库的准确率或冷启动表现。复核时请选择已获授权的本地图片，将原图、转录和响应保留在隔离目录。

指定离线缓存后，缺失或校验失败的必需文件会中止准备。可补全 `models/` 下对应文件，或清除 `EHVIEWER_MANGA_TRANSLATION_ASSET_CACHE` 后重启应用，再主动联网准备。BubblePop 可随必需权重放进离线缓存的 `models/bubblepop.onnx`。已有通过校验的同名文件可以直接使用。文件冲突时，安装器保留原文件。BubblePop 的可用性会更新工作进程与译文缓存的身份，必需资源的校验回执仍可复用。

ONNX 图使用固定的 ONNX Runtime DirectML 1.23.0 原生包。DirectML 需要可用的 Direct3D 12 硬件显卡。识别和 GGUF 翻译共用 llama.cpp b12650 的 Windows x64 运行库。准备原生资产时从同一个 Vulkan 发行归档提取 mtmd、通用 x64 CPU 和 Haswell CPU 插件。满足 AVX2、FMA、F16C、BMI2 和 SSE4.2 条件时可使用 Haswell 插件。基础 CPU 运行库齐全时，缺少 DirectML、Vulkan 或 Haswell 可选组件仍可准备模型。 [DirectML 运行要求](https://onnxruntime.ai/docs/execution-providers/DirectML-ExecutionProvider.html) · [llama.cpp 固定发行包](https://github.com/ggml-org/llama.cpp/releases/tag/b12650)

已有 b12650 原生资产的开发环境，请用 PowerShell 7 重新运行 `tools/translation/Prepare-NativeAssets.ps1` 补齐同一归档中的 mtmd 和 Haswell 插件。默认准备到 `artifacts/translation-native`。`dotnet build`、`dotnet run` 和 `dotnet publish` 从准备好的目录复制文件。也可传入 `-p:MangaTranslationNativeDirectory=<完整资产目录>`。缺件时，发布会指向准备脚本，运行中的设置页会提示使用完整的 Windows x64 发行包。

| 模型 ID | 作者仓库与固定版本 | 权重文件 | 获取与适用范围 |
| --- | --- | --- | --- |
| `jmanga-fast-v1` | [muscgab，151ceba](https://huggingface.co/muscgab/JMangaTranslator-Fast/tree/151cebac786f262a9144fc109ac5341a94c3da12) | 两张 FP32 ONNX 图及分词和运行资源，约 1.55 GB | 应用内主动准备，仅限非商用。日语 → 简体中文，单气泡 |
| `qwen3-4b-context` | [Qwen，bc64014](https://huggingface.co/Qwen/Qwen3-4B-GGUF/tree/bc640142c66e1fdd12af0bd68f40445458f3869b) | `Qwen3-4B-Q4_K_M.gguf`，2,497,280,256 字节 | 历史评测，Apache 2.0，日语 → 简体中文，Vulkan |
| `hy-mt2-manga-zh-hans` | [fumetodev，e5c4591](https://huggingface.co/fumetodev/Hy-MT2-1.8B-JP-Manga-Finetune-chinese-zh-Hans-v1-GGUF/tree/e5c4591e678ad7a0e46a305a02468d6da4e90fb9) | `manga-zh-Hans-v1-Q4_K_M.gguf`，1,133,080,416 字节 | 应用内准备，优先 Hugging Face 镜像，失败回退原站。Apache 2.0，日语 → 简体中文 |
| `qwen2.5-7b-ja2zh` | [enet45，8d8bd26](https://huggingface.co/enet45/qwen2.5-7b-ja2zh-gguf-v1.1/tree/8d8bd267d5c260af36d8c757a92566eb319a1705) | `qwen2.5-7b-ja2zh-q4_k_m.gguf`，4,683,073,440 字节 | 历史评测，Apache 2.0，日中字幕用微调 |
| `qwen3-4b-ja2zh-eval` | [enet45，48a25d6](https://huggingface.co/enet45/qwen3-4b-ja2zh-gguf-v1.1/tree/48a25d6ac650ef1a81937f33afac8ce0c7021573) | `qwen3-4b-ja2zh-q4_k_m.gguf`，2,497,278,784 字节 | Apache 2.0，作者要求用户接受访问条件，手动下载后用于评测 |
| `qwen3-8b-ja2zh-eval` | [enet45，b46f43f](https://huggingface.co/enet45/qwen3-8b-ja2zh-gguf-v1.1/tree/b46f43f522d343e1d2a6e0c4dc5a75100b99c5cd) | `qwen3-8b-ja2zh-q4_k_m.gguf`，5,027,783,392 字节 | Apache 2.0，同作者量化对照，用户授权下载后评测 |

Hy-MT2 漫画微调的两个下载入口使用同一发布提交和同一 SHA-256。网络传输发生临时中断时，应用可从该分段已写入的位置重试。验证中两个入口均能返回字节区间，且都可能重定向到同一个 Hugging Face CDN。

早期验证记录在 `.qa/hymt-mirror-check/`。2026-12-05 在 Windows 11 x64 通过生产安装器从镜像下载完整 1,133,080,416 字节，经过分段重试后通过 SHA-256 校验。两份官方 GGUF 与检测镜像的字节区间和完整文件亦已核对。

2026-12-05 的官方版隔离验证从已有 JManga 翻译权重、旧 OCR 文件及旧版回执的目录开始。应用重新准备时只补装三份 OCR 资源，保留原有文件的内容与修改时间，生成涵盖全部 12 份实际权重和辅助文件的新回执。重复准备复用新回执，切到 Hy-MT2 时复用三份共用资源并生成该翻译模型的独立回执。共用视觉权重的时间戳发生变化后，两种模型均重新要求校验。模型子目录指向联接时拒绝写入，目标目录保持为空。切换验证日志保存在 `.qa/ocr-upgrade-assets-1205/switch-hy-proof.txt`。

enet45 的 4B 和 8B 评测模型先在作者页面登录并取得访问权，再将原名 GGUF 放入本机专用目录。评测命令接受对应 ID，不需要在应用中保存 Hugging Face Token。全文 SHA-256 列在 `tools/translation/backend-assets.tsv`。另有 [8B Safetensors 合并仓](https://huggingface.co/enet45/qwen3-8b-ja2zh-merged-v1.1)，不直接传给 GGUF 评测入口。

```powershell
$app = (Resolve-Path '<发布目录>/EhViewerForPc.exe').Path
$native = Join-Path (Split-Path -Parent $app) 'manga-native'
$cases = (Resolve-Path 'tools/translation/quality-cases.tsv').Path
$models = (Resolve-Path '<存放权重的目录>').Path
& $app --manga-translation-worker --evaluate $cases $models $native hy-mt2-manga-zh-hans
```

JSONL 每行包含样本 ID、模型 ID、上下文模式、输出、耗时、状态和该行的实际执行记录。评测入口只运行 `ja → zh-CN`，校验固定权重和模型所需文件，全程离线。JMangaTranslator-Fast 的模型 ID 为 `jmanga-fast-v1`，页和跨页样本记为不支持上下文。语料和结果对比分别见[基准报告](BENCHMARK_REPORT.md)及[翻译候选评估](TRANSLATION_MODEL_EVALUATION.md)。
