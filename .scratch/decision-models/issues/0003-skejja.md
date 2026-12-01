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

## 完成（2026-12-01）

- `SkejjaRuntime : IJudgeRuntime`：choice/score 直接用官方 GLiClass 标签；风险题走中英文关键词规则。
- `JudgeModelInstaller` 解包后展平 tar.gz 顶层目录（`skejja-edge32k-ft6_onnx-int8/`）。
- 实测：官方 int8 tar.gz → 解包 4/4 就绪 → 七题判读（`push_urgent`，急迫 1.4/3）→ 热切换后状态“已加载”。
- 卡片：Skejja 显示“下载并使用 / 使用此模型”。
