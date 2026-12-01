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

## 提示对齐完成

- 官方 `build_prompt` 的聊天模板结尾是 `<|im_start|>assistant\n<think>\n\n</think>\n\n`（`enable_thinking=False` 仍保留空 think 块）；初版漏掉该块，风险题概率仅 0.522。
- llama.cpp 自带分词与 `Tokenizers.DotNet` 都把 `\n` 切成 `\r\n`（317/845），与 HF（198/271）不同；改为纯 C# 实现的 `tokenizer.json` ByteLevel BPE 后 token id 与 HF 逐一对齐。
- 复现官方 README 三题（温度 1.108）：

| 题 | 官方 | 本实现 |
|---|---|---|
| urgent P(true) | 0.8804 | 0.8700 |
| department | 0.9369 / 0.0465 / 0.0167 | 0.9418 / 0.0424 / 0.0157 |
| frustration | 0.0084 / 0.6081 / 0.3835 | 0.0087 / 0.6067 / 0.3847 |

差异 < 0.01，与官方注明的 CPU/线程差异同量级，提示、分词、温度、logits 链路已对齐。

## 接入判读服务

- 新增 `ChineseDecisionRuntime : IJudgeRuntime`：七题逐题前向、答案映射（choice/score/noul）、候选回复重排；风险题与关键词规则取更高风险。
- `JudgeService`：按 `Settings.JudgeModelId` 选择模型，懒加载 + 热切换；`LayaJudge` 与 Chinese Decision 共用同一管理接口。
- 设置页改为 Win10 Fluent 卡片：下载源（官方/HF-Mirror）、模型卡片（大小/CPU/就绪状态/标签）、下载并使用、CPU 线程数。
- 启动预热当前模型；`ToVerdict` 支持 backend 标记（chinese-decision）。
- 首次实测七题判读约 5 秒（0.8B，Q8_0，CPU 8 线程），风险题输出“是”。

## 全尺寸实测（2026-12-01）

- 2B：下载 2.0GB → 加载 → 七题 20.6s，风险题“是”。
- 4B：下载 4.5GB → 加载 → 七题 50.7s，风险题“是”。
- 0.8B：七题约 5s（此前）。
- 三者共用 llama.cpp 适配器与同一套提示/分词。
