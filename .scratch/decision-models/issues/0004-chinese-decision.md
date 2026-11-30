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
