# AITranslator

#### 介绍
使用大语言模型来翻译文件的图形化UI软件，目前支持以下类型文件的翻译
1. MTool导出的json格式的待翻译文件
2. Translator++导出的包含csv文件的文件夹
3. srt字幕文件
4. txt文本文件

#### 运行环境
- 当前开发版本使用 .NET 10 LTS。Windows x64 桌面版（框架依赖发布）需安装 [Microsoft .NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0)，仅安装普通 .NET Runtime 不够。
- 解压完整发布文件夹后运行 AITranslator.exe，保留同目录下的模板和加载器文件夹；本地 llama.cpp 后端独立管理。
- 开发时使用 .NET 10 SDK。原有的 .NET 8 构建请使用对应旧分支；无需卸载已有运行时。
- 自动化回归：`dotnet run --project tests/ApiSmoke`。发布包脚本验收：在新解压的 Windows 发布文件夹作为工作目录运行 `dotnet <ApiSmoke.dll 的绝对路径> --published-template-smoke`，可在 Linux 上进行无界面的模板、模拟翻译和保存/重开测试，并不能替代原生 Windows 界面测试。

#### 使用说明
1.  打开此软件
2.  使用内置加载器加载GGUF模型 Or 设置好OpenAI接口参数
3.  新建翻译任务
4.  配置翻译任务的翻译选项
5.  开始翻译，并等待任务完成
6.  如果存在翻译失败的文本，请手动翻译失败部分，并合并翻译结果

#### 参与贡献
1.  Fork 本仓库
2.  新建 Develop_xxx 分支
3.  提交代码
4.  新建 Pull Request

#### 感谢
感谢smzh提供的python翻译脚本用于学习

#### 开源声明
项目使用到了以下开源库
- [LLamaSharp](https://github.com/SciSharp/LLamaSharp)
- [CommunityToolkit](https://github.com/CommunityToolkit/dotnet)
- [Microsoft.Xaml.Behaviors.Wpf](https://github.com/Microsoft/XamlBehaviorsWpf)
- [roslyn](https://github.com/dotnet/roslyn)
- [Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json)
- [CsvHelper](https://github.com/JoshClose/CsvHelper)
- [H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon)
- [CalcBinding](https://github.com/Alex141/CalcBinding)

## License
本项目基于[GPL-3.0 License](LICENSE)发布，您如果基于此项目进行修改和分发，必须保持开源

### 配置 OpenAI 兼容 API

在模型加载器切到 **OpenAI 兼容 API**，选中服务后点 **套用预设**，再填该服务的 API 密钥和模型 ID。也可以直接填写任意兼容服务的地址。套用不同地址时，界面会清除旧密钥、模型和额外参数，避免把上一家的配置发给新服务；旧模板只有在手动保存时才会被覆盖。无鉴权的本地服务可留空密钥。不要把带密钥的模板提交到 Git。

| 服务 | 基础地址 |
| --- | --- |
| [OpenAI](https://platform.openai.com/docs/api-reference/chat) | `https://api.openai.com/v1` |
| [DeepSeek](https://api-docs.deepseek.com/) | `https://api.deepseek.com/v1` |
| [OpenRouter](https://openrouter.ai/developers) | `https://openrouter.ai/api/v1` |
| [Gemini 兼容接口](https://ai.google.dev/gemini-api/docs/openai) | `https://generativelanguage.googleapis.com/v1beta/openai` |
| [Ollama](https://ollama.com/blog/openai-compatibility) | `http://localhost:11434/v1` |
| [LM Studio](https://lmstudio.ai/docs/developer/openai-compat) | `http://localhost:1234/v1` |
| [llama-server](https://github.com/ggml-org/llama.cpp/tree/master/tools/server) | `http://localhost:8080/v1` |

地址可以带自定义前缀，也可以直接填写完整的 `/chat/completions` 地址。只填主机和端口时，默认使用 `/v1/chat/completions`。本表指各服务的 **Chat Completions 兼容接口**，不是原生 Gemini、Anthropic、Ollama 等协议，也不是 Responses API。

不同模型接受的字段不一定相同。额外参数支持 JSON 对象，旧模板省略外层花括号的写法也能继续使用。键对应的值为 `null` 时不发送该字段，例如 `{"frequency_penalty":null,"presence_penalty":null}`。模型、消息列表和流式模式不能在这里覆盖。

运行离线接口回归测试（无需 Windows、API 密钥或模型）：

```sh
dotnet run --project tests/ApiSmoke
```

### 内置 llama-server

从左栏进入「模型」，选择「内置 llama-server」。把 [llama.cpp 官方 Windows 包](https://github.com/ggml-org/llama.cpp/releases) 完整解压到独立目录，在模型页导入 `llama-server.exe`。选择 GGUF 后点「加载模型」，等界面显示就绪即可直接做手动或批量翻译。地址、进程和本次加载的密钥由程序管理，不需要切去 API 页。独立的「OpenAI 兼容 API」和旧 LLamaSharp 内置加载器仍然可用。

升级时把新版本解压到另一个目录再导入。切换或回退前先在模型页卸载；换版本不会覆盖旧目录或改动外部 API 配置。CPU、CUDA、Vulkan 需要匹配的官方包和运行库。应用自身的检查更新仍指向原项目，不是 fork 预览或 llama-server 的更新渠道。

自动验证：`dotnet run --project tests/ApiSmoke`；如有可信解压包和 GGUF，可加 `-- --managed-llama <llama-server.exe完整路径> <模型完整路径>` 验证加载、取消、实译、卸载和重载。此检查不启动 Windows 界面，也不花在线 API 额度。

### SRT 保留换行（可选）

新建 SRT 任务，在任务卡片的设置里勾选「保留字幕换行（JSON Schema）」后再开始。程序保留原字幕编号、顺序和时间轴，模型只翻译逐行文字。格式不对会按模板的重试参数重试；再次失败会保留原字幕作为待修正内容，不会把错误 JSON 写入字幕。旧任务及旧产物不迁移。

内置 llama-server 或其他支持 Chat Completions JSON Schema 的接口可使用此模式。DeepSeek 的 Chat Completions JSON 对象模式不是同一个接口能力；不支持时取消勾选，按旧方式继续。结构化模式会忽略分段停止词，并使用模板的输出令牌上限；长字幕若被截断，可以调大单句/重试上限。不保证播放器专有标记或文件原始换行编码完全不变。

回归检查：`dotnet run --project tests/ApiSmoke`，包含非连续编号、清理、重试、失败文件载入和合并。也可使用上面的 `--managed-llama` 参数运行本地真实字幕请求。

### SRT 字幕工作台（fork 开发预览）

在翻译任务或已完成任务的卡片内点击「字幕工作台」，可查看字幕编号、时间轴、原文与译文，以及待处理、已校验、待修正、已过滤的数量。已处理比例含待修正项；紫色进度条只统计校验通过的条目，导出单独标识。翻译中可跟随正在处理的字幕，也可筛选待修正等状态。旧任务用清理后的编号，不按编号猜测原始字幕对应。TXT、MTool JSON、Translator++ CSV 也可在任务卡片内打开翻译工作台，查看清理后原文、译文与校验状态。已保存的失败项仍是待修正内容，不代表校验通过。

MTool JSON 中以 `MTool_Meta_DO_NOT_REMOVE` 开头的保留键不会参与清理、翻译或进度统计；合并时按照原始导入文件保留这些键及其 JSON 值，不使用旧翻译记录中的元数据覆盖原值。旧任务要重新合并才能生成修正后的文件；如果其原始数据文件已丢失元数据，请从原始 MTool 导出文件重新导入。


### 任务级快速参数（fork 开发预览）

在未开始或已暂停的任务卡片点击设置，选择翻译模板。快速参数区分别列出单句、批量和校验重试的温度、最大输出及 Top P，并显示当前模板的值。历史轮数也可以单独调整。留空表示继承；显式填 0 与留空不同（温度、Top P、历史轮数）。点击「恢复继承」仅清除本任务这些覆盖值，不改模板或名词替换；点击「确认」才保存，下次实际开始翻译时采用最新模板与任务覆盖，已校验译文不重翻。旧任务默认全部继承。

同一任务设置中的「本任务提示词」可直接选用当前模板文件夹中的其他提示词模板，或选择「继承模板」。展开下方只读预览可查看模板各角色和实时输入前缀（实际发送时仍追加原文、结构化规则等）。保存仅作用于当前任务，下次开始时生效；不会修改共享文件、清理规则或已校验译文。如果原提示词已删除或其所属模板文件夹已经变更，重新选择或恢复继承即可。快速请求参数的「恢复继承」按钮只恢复参数，不改变独立提示词选择。

OpenAI 兼容 API 的额外 JSON 保持原有优先级，同名值可覆盖快捷参数，`null` 可移除字段。界面会提示当前连接存在的同名额外字段。参数发送不意味着每个模型都支持或遵循它们。结构化 SRT 仍按原规则发送 JSON Schema，不附带普通历史或停止词。

### 日志页（fork 开发预览）

日志仍只在本机内存保存，不新增日志文件。保留最近最多 1000 条、约 200 万字符；单条超长日志完整保留，后续新消息到来时按上限淘汰旧记录。后台写入不再等待界面逐条刷新，日志页每批更新一次跟随滚动。

默认「跟随最新」；取消勾选或选中日志即可暂停跟随。Ctrl/Shift 多选后点击「复制选中」或按 Ctrl+C，按日志出现顺序复制完整文字。重新勾选恢复跟随。切换页面或隐藏至托盘仍接收日志，不主动滚动；再次显示时尊重原跟随选项。「清空」同时清空待刷新和已显示日志，之后新日志正常进入列表。

自动回归 `dotnet run --project tests/ApiSmoke` 包含大量合成日志、并发、有界保留、清空、关闭、顺序和复制文本。Windows 交互验收时请用测试日志切换页面/托盘，在暂停跟随时选中两条日志（含重复文字或换行），追加两条而不淘汰选中行，核对选中高亮和 Ctrl+C 文本；重新打开跟随应回到最新。跨平台构建与离线回归不等同原生 WPF 交互验证。
