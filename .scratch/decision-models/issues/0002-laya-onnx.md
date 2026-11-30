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
