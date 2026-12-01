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
