# 漫画推理默认使用 GPU 与 NativeAOT 验证

后续的 JManga 首张加载变化与新测量见[首张延迟验证](漫画翻译首张延迟验证-2026-12-05.md)。本文保留该版本的设备与回退验证。

2026-12-05。两个漫画翻译模型共用 GPU 优先策略。已校验的模型文件和目录可继续使用。阅读器在「本页翻译」的「执行详情」显示各阶段实际使用的后端、显卡、用时和回退原因。出现回退时可点「重试 GPU」，用新的工作进程重新尝试当前页。 [模型与运行库部署](MODEL_DEPLOYMENT.md) · [上轮 OCR 替换记录](漫画OCR替换与NativeAOT验证-2026-12-05.md)

## 设备策略

| 阶段 | 首选 | 回退 |
| --- | --- | --- |
| PP-OCRv6 Manga 检测、可选 BubblePop 气泡分组 | ONNX Runtime DirectML | ONNX Runtime CPU |
| PaddleOCR-VL 1.8 BF16 文字识别 | llama.cpp Vulkan | ggml CPU |
| JMangaTranslator-Fast v1 翻译 | ONNX Runtime DirectML | ONNX Runtime CPU |
| Hy-MT2 漫画日中微调翻译 | llama.cpp Vulkan | ggml CPU |

DirectML 按 Windows 的高性能偏好枚举显卡，通过 DXGI LUID 确认 ORT 实际指定的适配器。ONNX 会话禁止自动向 CPU 分配计算节点，并在实际推理完成后记录 GPU。Vulkan 选择硬件设备，核对语言模型请求的全部可卸载层和非零设备权重缓冲，并核对 PaddleOCR-VL 视觉组件的 Vulkan 放置记录。 [DirectML 的会话要求](https://onnxruntime.ai/docs/execution-providers/DirectML-ExecutionProvider.html) · [固定 llama.cpp b12650](https://github.com/ggml-org/llama.cpp/releases/tag/b12650)

可归因于 GPU 的初始化、显存或执行失败只降低受影响阶段的后端，设备丢失时换工作进程重试。有效的其他阶段继续使用 GPU。取消和模型校验失败沿各自路径处理。CPU 回退结果不会进入页面翻译缓存，正常缓存命中会注明是原执行记录。页面内容和模型文件仍在本机处理。

## JManga 与 ONNX 实测

正式权重为作者发布的 FP32 编码器、解码器及运行资源。CPU 按实际源长度运行。DirectML 编码器固定为 128 token，右侧使用作者的 pad ID 3，两路均保留两个前置空位，解码掩码取实际源长度。测试的 ORT profile 只来自隔离探针，正式工作进程无需生成 profile。 [上游导出与输入掩码](https://github.com/muscgab/JMangaTranslator-Fast/blob/main/jmt_fast/torch_model.py#L151-L217) · [固定模型版本](https://huggingface.co/muscgab/JMangaTranslator-Fast/tree/151cebac786f262a9144fc109ac5341a94c3da12)

Windows 11 x64 26300、Core i5-13600KF、RTX 5070 Ti 16 GB、驱动 617.14、.NET SDK 11.0.100、ONNX Runtime 1.23.0。隔离的严格模式 profile 中，编码器 14 次、单步解码器 102 次执行各只有完整的 `DmlFusedNode`，没有 CPU 节点。去掉固定长度后，严格模式拒绝该编码器，应用识别为 GPU 不可用。移除 `DirectML.dll` 的隔离副本也走同一路径，两例随后均成功用 CPU 完成对照。生产调用的 PP-OCRv6 三个输入尺寸与 BubblePop 的 768 × 1024 输入均通过严格 DirectML 验证，报告同一块 NVIDIA 显卡。

25 条合成输入各运行三遍，CPU 与 GPU 的译文及截断状态逐项一致，共 75/75。覆盖 3–128 源 token，包含 126、127、128 与超限输入。七条公开短句的后二轮各 14 次，时间包含分词、编码、所有解码步与还原译文，权重加载单计。两个进程串行运行，首句只表示模型加载后的第一次调用。

| JManga | 权重加载 | 首句 | 七条短句 P50 / P95 |
| --- | ---: | ---: | ---: |
| DirectML | 2150.70 ms | 31.22 ms | 13.18 / 15.56 ms |
| CPU | 2040.57 ms | 59.24 ms | 53.06 / 86.64 ms |

解码的大矩阵计算和词表投影在 GPU 图内执行。分词、候选选择与解码 KV 管理仍在主机，每步最多向图提供约 3.02 MiB 的 KV。试验中直接绑定显存的跨会话 KV 数据时出现译文差异，因此保留验证过的主机缓冲方案。

## NativeAOT 整页与界面

新发布的 R3 Windows x64 NativeAOT 产物通过 25 个原生资产 SHA-256 核对。两个翻译模式各跑两张合成页，检测和气泡分组使用 DirectML，识别使用 Vulkan，翻译分别使用 DirectML 和 Vulkan。以 IoU ≥ 0.5 一对一匹配，每页 15 个真值均匹配。对文本做 NFKC 和首尾空白清理，转写 15/15 完全一致。计时从发送工作进程请求到收到完整响应。首个页面含本次工作进程的模型和运行时初次加载。复用时使用另一张页面，两个数值反映当次交互。

| 模型 | 首页 / 复用页 | 两页接纳译文 | 确认取消 |
| --- | ---: | ---: | ---: |
| JMangaTranslator-Fast | 15.849 / 1.084 s | 15/15、15/15 | 2.56 ms |
| Hy-MT2 | 10.081 / 1.424 s | 14/15、13/15 | 2.46 ms |

两次取消均在工作进程报告进入 Vulkan 识别阶段后发送，随后同一进程完成复用页并正常退出。按约 0.5 秒采样的整块 NVIDIA 显卡占用中，JManga 的基线与采样峰值为 3931 / 8248 MiB，Hy-MT2 为 4178 / 8008 MiB。该口径包含其他进程和驱动的占用。

在隔离的 R3 发行副本移除 Vulkan 插件后，Hy-MT2 的识别和翻译因设备不可用自动转至 CPU，检测与气泡分组仍走 DirectML。该页 OCR 仍为 15/15，耗时 28.646 秒。从完整发行包恢复插件并重开工作进程后，四阶段都回到 GPU，该次为 3.860 秒，驱动及文件缓存已经使用过。较早的 R2 发行副本缺少 `DirectML.dll` 时，检测和气泡分组转至 CPU，识别与 Hy-MT2 翻译仍走 Vulkan。

实际桌面在 540 × 420 DIP 浅色窗口展开 R3 的「执行详情」，看到四阶段的 GPU 后端、同一显卡名称和各自耗时。深色 R2 的隔离副本同时缺少两种 GPU 组件，详情显示各阶段 CPU 后端及回退原因，「重试 GPU」可触发并取消。图像来自合成页。桌面截图和交互记录见 `.qa/ocr-gpu-default-20261205-trial/desktop/`。

生产服务空闲阈值为 GPU 60 秒、全 CPU 30 秒。Hy-MT2 GPU 实测停顿 35 秒后复用同一进程，继续空闲 62 秒后原进程已退出，下一页创建新进程。释放服务时新进程也退出。证据见 `.qa/ocr-gpu-priority-20261205/idle-result.json`。

R3 的 `--ui-smoke` 通过，覆盖 31 部合成作品和 194 页。`--ui-audit` 无错误，生成 140 张截图，其中漫画翻译设置对应深浅主题和六种窗口尺寸共 12 张。复看浅色 540 × 420 DIP 与深色 740 × 760 DIP，GPU 优先、CPU 回退及执行详情文案完整并正常换行。证据见 `.qa/ocr-gpu-priority-20261205/` 的 `ui-smoke-r3/ui-smoke.json` 和 `ui-audit-r3/audit.json`。

开启真实权重后，聚焦测试 117/117 通过，无跳过。覆盖 CPU 与 Vulkan OCR、JManga 双后端、运行库缺失分类和阅读器重试。测试结果见 `.qa/ocr-gpu-priority-20261205/focused-final.xml`。

## 复现

用 PowerShell 7，先按[部署文档](MODEL_DEPLOYMENT.md)准备已校验权重和完整运行库，再在仓库根目录构建新的 Windows x64 NativeAOT 产物。测量使用合成页，UI 诊断数据目录与用户目录隔离。

```powershell
$q = (New-Item -ItemType Directory -Path '.qa/gpu-priority-verify' -Force).FullName
$env:TEMP = $env:TMP = (New-Item -ItemType Directory -Path "$q/temp" -Force).FullName
$native = (Resolve-Path -LiteralPath 'artifacts/translation-native').Path
$models = (Resolve-Path -LiteralPath '<包含两种已校验模型的目录>').Path
dotnet restore src/EhViewerForPc -r win-x64 --artifacts-path "$q/build" -p:PublishAot=true
dotnet publish src/EhViewerForPc -c Release -r win-x64 --no-restore --artifacts-path "$q/build" -m:1 -p:PublishAot=true -p:MangaTranslationNativeDirectory="$native" -p:UseSharedCompilation=false -o "$q/publish"
$exe = "$q/publish/EhViewerForPc.exe"
& $exe --ui-smoke --data-dir "$q/smoke-data" --out "$q/smoke"
& $exe --ui-audit --data-dir "$q/audit-data" --out "$q/audit"

python -B tools/translation/ocr-benchmark/benchmark.py generate "$q/synthetic"
$workerProbe = '.qa/ocr-gpu-priority-20261205/probe-native.py'
foreach ($model in 'jmanga-fast-v1','hy-mt2-manga-zh-hans') {
    python -B $workerProbe $exe $models $model "$q/synthetic/pages" "$q/synthetic/truth.json" --cancel
}

$jmangaProbe = '.qa/jmanga-gpu-20261205/production/Probe.csproj'
foreach ($backend in 'dml','cpu','pp','bubble','unsupported') {
    dotnet run --project $jmangaProbe -c Release -- $native $models $backend
}
```

整页和 GPU 回退证据位于 `.qa/ocr-gpu-priority-20261205/` 的 `r3-native-*.json` 与 `native-fallback-no-directml.json`。JManga 对照探针与结果位于 `.qa/jmanga-gpu-20261205/` 的 `production/`、`production-*.tsv`、`fixed128-strict-*.json` 和 `summary.json`。`production-no-dml.tsv` 使用不含 `ort/DirectML.dll` 的隔离运行库副本。原生 Vulkan 与 CPU 共驻探针及摘要位于 `.qa/ocr-gpu-default-20261205-trial/`。临时权重、构建目录和原始本地证据由 Git 忽略，使用相同锁定的运行库与权重可重建。

BubblePop 探针需要将[锁定的可选模型](漫画竖排气泡分组模型对照-2026-11-27.md)放到 `manga-det-v6.onnx` 同一目录。复现完整 DirectML profile 时使用 `.qa/jmanga-gpu-20261205/baseline/Probe.csproj`，将 `JMANGA_PROBE_DML`、`JMANGA_PROBE_STRICT` 设为 `1`，`JMANGA_PROBE_FIXED` 设为 `128`，`JMANGA_PROBE_PROFILES` 指向验证目录，并向探针传入原生库路径与模型根目录下的 `jmanga-v1`。

复现 Vulkan 回退时复制一份发布目录，在副本移除 `manga-native/gguf/ggml-vulkan.dll`，使用副本可执行文件和 Hy-MT2，去掉 `--cancel` 并添加 `--fallback recognition --fallback translation --single-page`。模型资产、托管聚焦测试与原生 fixture 参数见 `.qa/ocr-gpu-priority-20261205/README.md`。

## 验证边界

当前性能与兼容性数据来自一台 NVIDIA Windows 11 工作站。AMD、Intel、混合显卡、较低显存、无 AVX2 的设备、Windows 10、物理断开 GPU 以及 MSIX 安装仍需分别实机验证。缩短编码和翻译耗时的结论只覆盖所列合成输入。短句基准未采样显存，主机工作集不能替代显存数据。
