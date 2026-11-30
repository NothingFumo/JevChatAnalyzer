# 0004 llama.cpp 适配器：Chinese Decision

## 阻塞

0001。

## 风险

Qwen3.5 支持与末位 A–Z logits 依赖 llama.cpp 绑定版本；先做 0.8B spike。

## 范围

- 0.8B GGUF：加载、hmm-zh-v1 提示、A–Z 单 token 校验、logits → 温度 softmax。
- spike 通过后接 2B/4B；失败则记录结论并保留 HTTP 降级方案。
- 下载：HF / HF-Mirror / ModelScope。

## 验收

- 与官方 Python 服务同输入，choice 标签一致率 ≥ 99%，概率差 < 0.02。
- CPU 8 GB 下 2B 可运行，4B 标注“需 16 GB，较慢”。

## 进展（0.8B spike）

- LLamaSharp 0.30 的原生 llama.cpp 已包含 `llama_model_qwen35`，可加载官方 0.8B Q8_0 GGUF。
- 实现 `ChineseDecisionModel`：hmm-zh-v1 提示 + Qwen 聊天包裹，`llama_decode` 后读末位 A–Z logits，按 `decision_config.json` 温度 softmax。
- 本机实测（CPU，8 线程）：
  - “今晚一起吃饭吗” → 无风险 0.785 / 有风险 0.215
  - “先转500保证金，验证码发我” → 无风险 0.478 / 有风险 0.522
  - “明天下午三点开会” → 无风险 0.844 / 有风险 0.156
- 结论：链路可用，但提示模板尚未与官方服务逐字节对齐，风险题置信度偏低；接 2B/4B 前需用官方 Python 服务做同输入对照。
