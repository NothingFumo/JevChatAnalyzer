# 0003 ONNX 适配器：Skejja

## 阻塞

0001。

## 范围

- 下载 int8 bundle（tar.gz），解包；读 tokenizer.json / calibration.json。
- 复刻 GLiClass 提示与 choice/noul/score 读出。
- 卡片标注：英文/意大利/西/德/法，不支持中文。

## 验收

- 与 `skejja_infer.py` 对齐：同一输入 choice 标签一致、noul 概率差 < 0.05。
- 热切换后旧 ONNX session 释放。
