# 0001 判读运行时框架与模型目录

## 阻塞

无。

## 范围

- `IJudgeRuntime` 契约与 `JudgeRuntimeManager`（单活动模型、热切换、失败回退）。
- `JudgeModelCatalog`：七项元数据、必需文件清单、仓库与镜像 URL。
- `JudgeModelInstaller`：模型目录、就绪判定、逐文件下载、镜像选择、Skejja tar.gz 解包。
- 设置项：`JudgeModelId`、`ModelMirror`（auto/official/mirror）。
- 单元测试：目录/就绪/镜像 URL 选择/单活动切换。

## 验收

- 给定模型目录，`Status` 返回 Present/Total；缺文件不可启用。
- 切换模型先 Unload 再 Load；旧模型失败时保持可用。
- 镜像开关只影响新发起下载。
