# PaddleOCR-VL 1.8 漫画识别对照

> 本文保留生产替换前的对照结果与当时的建议。现行识别及实际验收见[漫画 OCR 替换与 NativeAOT 验证](漫画OCR替换与NativeAOT验证-2026-12-05.md)，权重与升级入口见[模型部署](MODEL_DEPLOYMENT.md)。

日期 2026-12-05。对照基线为阅读器的 PP-OCRv5 mobile 检测与识别。代码基于 Git 提交 `4c8ae3a84379de89f2e26f7e99bf889b7b8308bd`。

## 结论

保留 PP-OCRv5 为默认。PaddleOCR-VL 1.8 在 300 个合成真值框全对，多数基线字符错误集中在韩语。CUDA 单框中位耗时约 202 ms，基线 DirectML 为 6.63 ms。两张真实页的八个单列裁块中，六个较长的全部识别正确，两个较短的总编辑数与基线相同。现有证据支持继续评估本地 GPU 的可选裁块识别，全面替换还需扩大真实页和 Windows 分发验证。

## 同框识别

复用既有 QA 的 20 张合成页、300 个真值 PNG 裁块，15 个类别各 20 框，含 84 条不同的标准化文本。横排、竖排和倾斜分别有 260、20 和 20 框。小假名来自独立渲染，倾斜与仿斜体沿用系统字体。真值框只测识别，跳过检测和气泡合并。PP-OCRv5 调用生产 CTC 代码及原有竖排行列修复，VL 用原方向的 RGB 裁块和模型卡规定的裁块提示。 [官方模型卡](https://huggingface.co/PaddlePaddle/PaddleOCR-VL-1.8#paddleocr-vl-18-09b-usage-with-transformers)

字符错误率 CER 是逐框 Unicode 码位编辑距离之和除以参考字符总数。两侧都做 NFKC 和首尾空白清理，标点、内部空白和换行仍计分。完全匹配须整框相同。推理请求只含图像和固定任务提示，评分阶段才按唯一的 PNG 文件名把预测和真值配对。裁块 CER 计入待复核框的读数。整页则按真值框和预测外接矩形的 IoU ≥ 0.50 贪心一对一匹配，整页 CER 将未匹配区和待复核文字计作删除。

| 同一组输入 | 后端 | 字符编辑 / 真值字符 | 完全匹配 | P50 / P95 每框 |
| --- | --- | ---: | ---: | ---: |
| 合成真值裁块 300 框 | PP-OCRv5 DirectML | 196/2233（8.78%） | 248/300 | 6.63 / 43.85 ms |
| 合成真值裁块 300 框 | PP-OCRv5 CPU | 196/2233（8.78%） | 248/300 | 15.48 / 45.55 ms |
| 合成真值裁块 300 框 | VL 1.8 CUDA BF16 | 0/2233（0%） | 300/300 | 201.81 / 276.99 ms |
| 合成抽样 19 框 | PP-OCRv5 DirectML | 11/135（8.15%） | 16/19 | 31.47 / 748.39 ms |
| 合成抽样 19 框 | VL 1.8 CUDA BF16 | 0/135（0%） | 19/19 | 191.44 / 305.01 ms |
| 合成抽样 19 框 | VL 1.8 CPU FP32 | 0/135（0%） | 19/19 | 2088.04 / 3504.98 ms |
| 合成页生产实际检测裁块 28 框 | PP-OCRv5 生产读数 | 20/213（9.39%） | 22/28 | — |
| 合成页生产实际检测裁块 28 框 | VL 1.8 CUDA BF16 | 0/213（0%） | 28/28 | 125.55 / 161.93 ms |

基线的 196 次编辑中有 160 次来自 20 个韩语框。去掉韩语后，基线已达 248/280 完全匹配、CER 1.74%，日语竖排、中文和混排各 20/20。合成集覆盖混排、反白、低对比和拟声词，真实漫画的连写、复杂线稿和随文振假名仍需验证。

另将两张合成页中与真值匹配的 28 个 PP-OCRv5 生产框按同一透视几何无损导出。基线在 CPU 重读后，首次和最终读数、复核标记均与生产整页输出一致。VL 在这些框中修正了基线的 20 次编辑，排除韩语后修正 4/197。两组极小字框均正确。两个独立小假名框的实际边界 IoU 未达 0.50，未进入同框识别比较。

## 真实漫画和整页定位

真实案例仅取自既有本地 QA 的两张漫画页、三个气泡。单列裁剪与整泡裁剪取自相同位置，两组结果分别说明逐列转写和整泡转写表现。去标点得分仅用于区分标点差异与文字差异。

| 真实输入 | PP-OCRv5 编辑 / 真值字符（完全匹配） | VL 1.8 编辑 / 真值字符（完全匹配） |
| --- | ---: | ---: |
| 双列气泡的两个单列裁块 | 4/9（0/2） | 4/9（0/2） |
| 同一双列气泡的整泡裁剪 | 5/9（0/1） | 6/9（0/1） |
| 另外两泡的六个单列裁块 | 9/39（2/6） | 0/39（6/6） |
| 上述两泡的整泡裁剪 | 9/39（1/2） | 6/39（1/2） |

整泡基线运行现有气泡裁剪内的检测、识别及分组，VL 直接识别整泡。单列与整泡复用同样的文字，分组结果不可相加。部分短停顿的点数存在标注歧义。追加六列的基线去标点仍有 3/33 次编辑，VL 无正文编辑。双列整泡去标点后，基线有 2/5 次编辑，VL 为 0/5。

### 待复核回退

用原 PP-OCRv5 的 `RequiresReview` 标记做离线回算，只替换本来会触发复核的读数。300 个真值框中仅 20 框触发，占 6.67%，全是韩语。回算后为 268/300 完全匹配、CER 1.61%（36/2233），仍有 32 个高置信错误框未覆盖。真实八列一次也未触发，已有的三处正文错误均会漏过。结果来自保存读数的回放，未测量产品实际回退的延迟或覆盖。仅依赖现有低置信标记，只适合补救部分错误。

### 整页 Spotting

整页独立实验使用一张 1360 × 1040 的合成页。CUDA BF16 用 `Spotting:` 直接生成文本和坐标，此路径独立于 `PP-DocLayoutV4`。按官方规则将两边均小于 1500 像素的图以 Lanczos 放大 2 倍，视觉像素面积范围 112,896–1,605,632。保留坐标特殊 token，每八个位置值形成一个文字四边形，按原页宽高的千分比映射。15/15 框匹配、无误检，13/15 完全匹配，CER 8.11%。一次预热后，从读图到解码为 5.60 秒，坐标解析另在计时之后执行。生成 217/2048 token，未触及上限。这项输出未提供方向、气泡 ID 或分数，单页结果无法判断整页定位表现的稳定性。 [官方后处理](https://github.com/PaddlePaddle/PaddleX/blob/release/3.8/paddlex/inference/pipelines/paddleocr_vl/utils.py#L968-L1036)

## 运行环境与计时口径

- Windows 11 x64 开发版 26300，Core i5-13600KF，RTX 5070 Ti 16 GB（16,303 MiB），驱动 617.14。基线用 .NET SDK 11.0.100、ONNX Runtime 1.23.0。 [基线模型与哈希](../tools/translation/backend-assets.tsv)
- PaddleOCR-VL-1.8 于 2026-12-03 发布，识别器 0.9B，Apache-2.0。实跑使用 Paddle 官方 BOS 推理包，归档 1,930,455,040 B，MD5 为 `4e62469079a494feef6912fd482c0d1e`。其中 `model.safetensors` 为 1,917,255,968 B，SHA-256 为 `f81de9c1db9fa5efcc0e7b330ae139303293706c071bbaeea2b0e8cd21c66b61`，与官方 HF 版本相同。 [BOS 推理包](https://paddle-model-ecology.bj.bcebos.com/paddlex/official_inference_model/paddle3.0.0/PaddleOCR-VL-1.8_infer.tar) · [HF 固定提交](https://huggingface.co/PaddlePaddle/PaddleOCR-VL-1.8/tree/ca6cbfe01cd8f7a226fdc4d0fcfed35f81695e0f)
- VL 用 Python 3.11.8、Transformers 5.25.0。GPU 采用 PyTorch 2.11.0+cu128、torchvision 0.26.0 及 BF16，CPU 采用 PyTorch 2.15.0+cpu 及 FP32。裁块推理启用 KV 缓存，贪心生成，最多 512 个新 token，视觉像素面积上限 1,003,520。
- 两侧按文件名顺序单进程单请求运行。逐框时间含 PNG 解码、预处理、推理和文字解码。PP-OCRv5 将首张按需创建 ORT 会话计入，排除运行时库和词表加载。VL 单列报告模型加载和首框预热，生成 token 回传 CPU 并解码后才结束计时。进程工作集峰值含加载和预热。PyTorch 显存峰值在预热后重新计数，分别报告活跃分配和缓存分配器保留量，驱动及 CUDA 上下文用量未纳入。基线没有同口径的内存测量。

| VL 1.8 运行 | 加载 / 预热 | 进程工作集峰值 | PyTorch 显存分配 / 保留峰值 |
| --- | ---: | ---: | ---: |
| CUDA 300 框 | 1.77 / 1.33 s | 2.42 GiB | 1.74 / 1.79 GiB |
| CUDA 19 框 | 2.22 / 16.11 s | 2.42 GiB | 1.74 / 1.79 GiB |
| CPU 19 框 | 2.62 / 3.43 s | 3.84 GiB | — |
| CUDA 实际检测裁块 28 框 | 1.70 / 1.15 s | 2.42 GiB | 1.74 / 1.79 GiB |
| CUDA 一页 Spotting | 1.62 / 6.15 s | 2.42 GiB | 2.42 / 2.63 GiB |

本轮 CUDA 19 框为首次完整生成的运行，预热明显更长。各轮为单独启动的进程，载入和预热数据说明交互延迟的测量范围，未用于推算其他机器的启动耗时。

## 接入边界

保持现有文字框、BubblePOP 气泡归属、日漫阅读顺序和译文挂接。优先在现有翻译工作进程内独立接入识别器，再用同一组框对比原方向竖排与现有识别结果。生成文本没有可直接映射到 CTC 阈值的置信度。正式接入前需验证失配、生成截断、取消与重启，以及模型与翻译同时驻留时的内存和延迟。

官方 BF16 GGUF 的语言权重约 936 MB，视觉投影约 882 MB，发布提交用 llama.cpp `b12927` 导出。本项目翻译引擎固定 `b12650` 的文本 ABI，若接入原生 Windows x64 多模态推理，需验证同版多模态库、CPU/Vulkan 和模型兼容。此轮实际推理使用 Safetensors，未验证 GGUF、Vulkan、集成到阅读器或 AOT 发布产物。 [官方 GGUF](https://huggingface.co/PaddlePaddle/PaddleOCR-VL-1.8-GGUF/tree/main) · [导出记录](https://huggingface.co/PaddlePaddle/PaddleOCR-VL-1.8-GGUF/commits/main)

## 复现与证据

从仓库根目录用 PowerShell 7 和 Python 3.11 执行。基线运行、19 框抽样及 28 个生产框的导出命令在 `.qa/ocr-compare-1205-base/README.md`，其中 `crop-runner/` 直接引用生产识别源码。合成图由仓库基准生成器重建，真实案例依赖此前已获授权的本地 QA。真实临时裁剪、真值和原始输出已清理，只保存聚合统计。`.qa/` 下的脚本、合成预测、运行报告和聚合证据均由 Git 忽略。推理只读取本地文件，模型与运行依赖下载后可离线运行。

```powershell
$base = '.qa/ocr-compare-1205-base'
$vl = (Resolve-Path '.qa/ocr-compare-1205-vl').Path
$synthetic = '.qa/ocr-candidates-20261126/synthetic'
$score = 'tools/translation/ocr-benchmark/benchmark.py'
if (-not (Test-Path -LiteralPath "$synthetic/truth.json")) {
    python -B $score generate $synthetic
}
# 依照基线 README 运行选样、PP-OCRv5 对照及生产框导出。

python -B -m pip install --no-cache-dir --target "$vl/runtime" 'transformers[torch,vision]==5.25.0' 'torch==2.15.0' 'torchvision==0.29.2' 'psutil==7.2.2'
python -B -m pip install --no-cache-dir --no-deps --target "$vl/runtime-cuda" 'torch==2.11.0+cu128' 'torchvision==0.26.0+cu128' --index-url https://download.pytorch.org/whl/cu128
curl.exe -fL 'https://paddle-model-ecology.bj.bcebos.com/paddlex/official_inference_model/paddle3.0.0/PaddleOCR-VL-1.8_infer.tar' -o "$vl/paddle-vl18.tar"
if ((Get-FileHash "$vl/paddle-vl18.tar" -Algorithm MD5).Hash -ne '4e62469079a494feef6912fd482c0d1e') {
    throw 'PaddleOCR-VL 推理包 MD5 不符。'
}
tar -xf "$vl/paddle-vl18.tar" -C $vl
$checkpoint = "$vl/PaddleOCR-VL-1.8_infer"
if ((Get-FileHash "$checkpoint/model.safetensors" -Algorithm SHA256).Hash -ne 'f81de9c1db9fa5efcc0e7b330ae139303293706c071bbaeea2b0e8cd21c66b61') {
    throw 'PaddleOCR-VL 权重 SHA-256 不符。'
}

$env:PYTHONPATH = "$vl/runtime-cuda;$vl/runtime"
$env:CUDA_CACHE_PATH = "$vl/cuda-cache"
python -B -S "$vl/measure_vl.py" $checkpoint "$synthetic/crops" "$vl/vl18-synth300-cuda.jsonl" --device cuda --use-cache
python -B -S "$vl/measure_vl.py" $checkpoint "$base/shared/detected-crops" "$vl/vl18-detected-crops-cuda.jsonl" --device cuda --use-cache
python -B -S "$vl/measure_vl.py" $checkpoint "$base/shared/pages/05.png" "$vl/vl18-spotting-cuda.jsonl" --device cuda --task spotting --use-cache
python -B -S $score score "$synthetic/truth.json" "$vl/vl18-synth300-cuda.jsonl" --crops
python -B -S $score score "$base/shared/detected-crops-truth.json" "$vl/vl18-detected-crops-cuda.jsonl" --crops
python -B -S "$base/compare_fallback.py" "$synthetic/truth.json" "$base/crops-all-dml.jsonl" "$vl/vl18-synth300-cuda.jsonl"
```

CPU 19 框用 `$env:PYTHONPATH = "$vl/runtime"`、`--device cpu`、输入 `$base/shared/crops`，其余同裁块 CUDA。合成整页评分可直接用 `benchmark.py score` 对保留的 `vl18-spotting-truth.json` 与 `vl18-spotting-cuda.score-input.jsonl` 重算。重新生成评分输入时，将预测的 `Regions` 写入 `Result.Observations`，把 `Quad` 变为含 `X`、`Y` 的 `Polygon`，用 `Text` 填充首次和最终文字，`RequiresReview` 置为 `false`，方向字段留空。

重点证据在基线目录的 `crops-all-dml.metrics.json`、`vl18-synth300-cuda.comparison.json`、`vl18-detected-crops-cuda.comparison.json`、`vl18-real-cuda.comparison.json`，以及 VL 目录的 `vl18-synth300-cuda`、`vl18-detected-crops-cuda`、`vl18-spotting-cuda` 同名前缀 `.jsonl`、`.metrics.json` 和 `.run.json`。
