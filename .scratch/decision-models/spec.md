# 本地判读模型市场

## 目标

在设置页提供七个判读模型的下载、镜像源选择、启用与热切换，全部在本机进程内运行，不依赖 HTTP 服务。

## 模型清单

| id | 模型 | 运行时 | 体积 |
|---|---|---|---|
| laya-multilingual | Laya multilingual | ONNX Runtime | 647 MB |
| laya-english | Laya English | ONNX Runtime | 804 MB |
| laya-typed | Laya typed-decisions | ONNX Runtime | 807 MB |
| skejja | Skejja | ONNX Runtime | 199 MB |
| decision-0.8b | Chinese Decision 0.8B | llama.cpp | 812 MB |
| decision-2b | Chinese Decision 2B | llama.cpp | 2.01 GB |
| decision-4b | Chinese Decision 4B | llama.cpp | 4.48 GB |

## 已定决策

- 两个运行时适配器：ONNX Runtime（Laya + Skejja）、llama.cpp（Chinese Decision）。
- 镜像源为全局开关：官方 Hugging Face / HF-Mirror；Chinese Decision 额外支持 ModelScope。
- 七张卡片全部展示；运行时不可用时显示原因与启动/安装指引，不隐藏。
- 同一时刻只加载一个判读模型；切换为热切换（不重启），先排空在飞判读。
- 已下载模型全部保留；设置页显示总占用，可逐项删除。

## 行为

- 下载：逐文件断点/重试；Skejja 为 tar.gz，应用内解包。
- 就绪判定：按每个模型的必需文件清单实查。
- 启用：保存 `JudgeModelId`，调用 `IJudgeRuntime.Unload` → 新模型 `Load`。
- 失败：保留旧模型继续可用；错误展示在卡片与 InfoBar。

## 契约

```csharp
interface IJudgeRuntime : IAsyncDisposable
{
    string ModelId { get; }
    Task<JudgeVerdict> JudgeAsync(JudgeRequest request, CancellationToken ct);
    Task<IReadOnlyList<DraftSuggestion>> RerankAsync(JudgeRequest request, IReadOnlyList<DraftSuggestion> candidates, CancellationToken ct);
    Task UnloadAsync();
}
```

下载/目录/镜像由 `JudgeModelInstaller` 统一负责，运行时只接收模型目录。

## 非目标

- 不做 BF16 / PyTorch 路径；
- 不做 HTTP sidecar（仅作为 Chinese Decision 失败时的降级选项，不在本期）；
- 不做自动 LRU 删除。
