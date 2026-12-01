# 0002 ONNX 适配器：Laya 三项

## 阻塞

0001。

## 范围

- 用 `laya-ts/scripts/export_onnx.py` 导出三个 checkpoint 的 encoder.onnx + head.onnx，产出校验和与版本清单。
- 实现 ONNX 预处理/读出，与 NLaya TorchSharp 做 parity 测试。
- 模型包清单与下载（HF + HF-Mirror）。

## 验收

- 同一 state/questions 下，ONNX 与 TorchSharp 的 choice 标签一致率 ≥ 99%，score 差值 < 0.05。
- 三项模型均可下载、启用、热切换。

## 进展

- 导出脚本已固化：`scripts/export_laya_onnx.py`（基于 laya Apache-2.0 脚本，修补 torch 2.5 兼容）。
- 三个 checkpoint 已在本机导出并通过 torch↔ONNX 1e-4 校验：
  - multilingual：encoder 1.2 GB + head 58 MB + tokenizer 33 MB
  - english：encoder 1.5 GB + head 102 MB + tokenizer 3.5 MB
  - typed-decisions：encoder 1.5 GB + head 102 MB + tokenizer 3.5 MB
- NLaya.Onnx 与 TorchSharp 单例对照：choice `refund` 概率 0.997 vs 0.997。
- 待办：将导出物托管到可下载仓库（HF/GitHub Release），再把 `JudgeModelCatalog` 的 Laya 文件清单填上。

## 运行时接入（2026-12-01）

- Core 引用 `NLaya.Onnx 1.0.0`；`LayaJudge(model, useOnnx: true, modelId)` 走 `o.UseOnnx(model.Directory)`。
- `JudgeService` 增加 Laya English / typed-decisions 分支：检查 `encoder.onnx`、`head.onnx`、`tokenizer.json`、`rl_agent_config.json` 四个文件后加载。
- 目录：`文档\JevChatAnalyzer\models\judge\laya-english` / `laya-typed-decisions`。
- 下载仍未托管；卡片显示“需手动放置 ONNX”（未就绪时禁用）。

## 本地导出完成（2026-12-01）

- 三份 ONNX 已导出到 `文档\JevChatAnalyzer\models\judge\{laya-multilingual,laya-english,laya-typed-decisions}`：
  multilingual 1.2GB+58MB，english/typed 1.5GB+102MB；torch↔ONNX 校验 1e-4 内通过。
- multilingual 的 ONNX 优先生效（4 文件齐时走 `UseOnnx`），Torch 权重保留兼容回退。
- 发现并修复：NLaya.Onnx 批量预测在 3–4 个标签的题目上产生 NaN（urgency/need_reply）；
  改为 ONNX 模式逐题前向，七题结果与 TorchSharp 完全一致（label/值/置信度）。
- 验证：三份 ONNX 均可加载；multilingual 中文七题、english/typed 英文七题正常。

## 本地下载 → 本地导出（2026-12-01）

- Catalog 的 Laya English / typed-decisions 文件清单改为 HF 原始权重（model.safetensors、tokenizer/、rl_agent_config.json、encoder/config.json），应用内下载后落到 `judge/laya-<变体>`。
- 新增 `LayaOnnxExporter`：调用随应用分发的 `scripts/export_laya_onnx.py`，先导出到 `.onnx-export` 再覆盖，避免 Windows 上 shutil.move 目标已存在失败；缺少 torch/laya 时返回安装提示。
- 设置页按钮三态：`下载权重并导出` → `导出 ONNX` → `使用此模型`；导出完成后自动热切换。
- 实测 English：下载 842MB 权重（5/5）→ 本地导出（torch↔ONNX 1e-4 通过）→ 加载判读正常；三张 Laya 卡片显示“已导出”。
- 体积按 spec 修正为原始权重：647 / 804 / 807 MB。

## 应用内加载（2026-12-01）

- TorchSharp 0.107 未绑定 libtorch 的 ONNX 导出器，纯 C# 生成 encoder.onnx/head.onnx 需要重写整个 Laya 图，不可行。
- 改为：Laya English/typed 下载原始权重后，应用内用 NLaya.TorchSharp 直接加载运行，用户无需 Python 或预导出；
  若目录里已有 ONNX 四件套则优先 ONNX。
- Catalog 文件清单含 `config.json`、`model.safetensors`、`tokenizer/`、`rl_agent_config.json`、`encoder/config.json`。
- 实测 English：下载 842MB 权重 → TorchSharp 加载 → 英文判读正常。

## 七模型可用性（2026-12-01）

- Laya multilingual：ONNX/Torch 均实测（七题一致）。
- Laya English：ONNX 七题 + 原始权重 Torch 加载实测。
- Laya typed-decisions：ONNX 一题 + 原始权重 Torch 加载实测。
- Catalog 的原始权重清单已补 `config.json`（NLaya 加载必需），下载 6/6 就绪。

## 最终决策：Laya 只保留 TorchSharp（2026-12-01）

- 移除 Laya 的 ONNX 优先逻辑与 `NLaya.Onnx` 依赖；三项 Laya 统一由 NLaya.TorchSharp 加载原始权重。
- 用户无需 ONNX 文件、无需 Python；下载原始权重即可运行。
- ONNX Runtime 适配器仅保留给 Skejja（模型本体是 ONNX）。
