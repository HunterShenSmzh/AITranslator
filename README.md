# AITranslator

#### 介绍
使用大语言模型来翻译文件的图形化UI软件，目前支持以下类型文件的翻译
1. MTool导出的json格式的待翻译文件
2. Translator++导出的包含csv文件的文件夹
3. srt字幕文件
4. txt文本文件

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

### llama-server 本地版本预览

保留原来的内置加载器（LLamaSharp 0.21.0）；新版 llama.cpp 通过独立的 llama-server 进程使用，不要把新版 DLL 覆盖到旧加载器目录。

1. 从 [llama.cpp 官方发布页](https://github.com/ggml-org/llama.cpp/releases) 下载适合机器的 Windows CPU、CUDA 或 Vulkan 包。校验下载，完整解压到独立目录。CUDA 按官方说明配齐对应的运行库。
2. 展开加载器面板，点击「llama-server 版本」，导入解压目录中的 `llama-server.exe`，可备注版本号和后端。工具只记路径，不复制、下载或自动运行文件。
3. 选择版本并点击「设为所选版本」，然后「手动启动所选版本…」并选择 GGUF。确认路径和来源后再运行，等服务器窗口显示模型已就绪。
4. 切到「OpenAI 兼容 API」，套用 llama-server 本地预设（`http://127.0.0.1:8080/v1`），然后把模型填成 `local-model`，API 密钥填写启动窗口显示的临时密钥（每次启动不同，不要保存到模板）。使用支持 OpenAI chat completions 的语言模型。
5. 更新时把新包解压到另一个目录再导入。切换或回退前结束翻译并在服务器窗口按 Ctrl+C 停止旧进程；选择记录会保存，但不会自动更换运行中的服务器，也不会重写已保存的 API 模板。若 8080 已占用，请先检查由哪个程序使用，不要停止不认识的进程。

源码检查：`dotnet run --project tests/ApiSmoke`。如已有监听回环地址的本地 llama-server，可加 `-- --llama-port 8080` 测两条日译中请求（模型别名需为 `local-model`，有鉴权时通过 `AIT_LLAMA_API_KEY` 传入测试密钥；不测试字幕文件导出）。CPU、CUDA、Vulkan 的实际可用性取决于对应的发布包、驱动及模型；此预览不包含后端或模型。
