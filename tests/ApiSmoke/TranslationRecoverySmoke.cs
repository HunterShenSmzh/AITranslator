using AITranslator.Translator.Communicator;
using AITranslator.Translator.Models;
using AITranslator.Translator.Persistent;
using AITranslator.Translator.PostData;
using AITranslator.Translator.TranslateData;
using AITranslator.Translator.Translation;
using AITranslator.View.Models;
using System.Text;
using Newtonsoft.Json.Linq;

internal static class TranslationRecoverySmoke
{
    private static void Check(bool value, string what)
    {
        if (!value) throw new Exception("Translation recovery: " + what);
    }

    // Run from the fresh unpacked Windows folder with the cross-platform
    // ApiSmoke DLL, not from the repository. This exercises the shipped
    // scripts through the actual worker; it is not a native WPF launch.
    internal static void RunPublishedTemplates()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Check(File.Exists("AITranslator.exe"), "published Windows executable present");
        const string templateName = "字幕 日→中 ChatML";
        string templatePath = PublicParams.GetTemplateFilePath(TemplateType.TemplateConfig, templateName);
        var config = TaskRequestOverrides.LoadForRun(templatePath, null);
        Check(config.TemplateDic == "日文→中文" && config.CleanTemplate == "默认" &&
              config.VerificationTemplate == "字幕", "shipped subtitle template selects real scripts");
        string clean = PublicParams.GetTemplateFilePath(config.TemplateDic!, TemplateType.Clean, config.CleanTemplate!);
        string validator = PublicParams.GetTemplateFilePath(config.TemplateDic!, TemplateType.Verification, config.VerificationTemplate!);
        string loader = PublicParams.GetTemplateFilePath(TemplateType.Communicator, "TGW");
        foreach (var path in new[] { templatePath, clean, validator, loader })
        {
            Check(File.Exists(path), "missing shipped asset " + path);
            Console.WriteLine("Shipped asset: " + Path.GetFullPath(path));
        }
        Console.WriteLine("Resolved app config path (not written by headless fixture): " +
                          Path.GetFullPath(PublicParams.ConfigPath_LoadModel));
        string job = "发布 验证 " + Guid.NewGuid().ToString("N");
        string jobDir = PublicParams.GetDicName(job);
        Directory.CreateDirectory(jobDir);
        const string first = "駅はどこですか？\n北口です。";
        const string second = "橋を渡ってください。";
        var task = new TranslationTask
        {
            DicName = job, FileName = "译文.srt", TranslateType = TranslateDataType.Srt,
            TemplateConfigParams = config, PreserveSrtIds = true, StructuredSrt = true
        };
        try
        {
            Console.WriteLine("Task path: " + Path.GetFullPath(jobDir));
            string input = Path.Combine(jobDir, "输入.srt");
            File.WriteAllText(input,
                "7\n00:00:01,000 --> 00:00:03,000\n" + first +
                "\n\n19\n00:00:04,250 --> 00:00:06,000\n" + second + "\n");
            var source = SrtPersister.Load(input);
            Check(source.Count == 2, "real SRT import");
            SrtPersister.Save(source, FileFor(task, GenerateFileType.Source));
            JsonPersister.Save(new ConfigSave_Translate
            {
                FileName = task.FileName, TemplateConfig = templateName,
                TranslateType = task.TranslateType, PreserveSrtIds = true, StructuredSrt = true
            }, FileFor(task, GenerateFileType.Config));

            var worker = new SrtTranslator(task);
            Check(!worker.Verification(first, "", out _) && !worker.Verification(first, first, out _),
                "published validator rejects empty and unchanged source");
            using var replies = new BodyHandler(
                """{"cue_id":7,"lines":[{"line":1,"text":"駅はどこですか？"},{"line":2,"text":"北口です。"}]}""",
                """{"cue_id":7,"lines":[{"line":1,"text":"车站在哪里？"},{"line":2,"text":"在北口。"}]}""",
                """{"cue_id":19,"lines":[{"line":1,"text":"请过桥。"}]}""");
            using var api = new OpenAICommunicator("http://127.0.0.1:9999", null, "mock", null, replies);
            RunHttpWorker(worker, api, pauseExpected: false);
            Check(task.State == TaskState.Completed, "worker completes and exports");
            Check(replies.Bodies.Count == 3, "unchanged first response triggers exactly one retry");
            Check(replies.Bodies.All(body => (string?)body["response_format"]?["type"] == "json_schema"),
                "structured payload sent");
            Check(replies.Bodies.Select(b => b["temperature"]!.Value<double>()).SequenceEqual(
                new[] { config.TranslatePrams_FirstSingle.Temperature, config.TranslatePrams_Retry.Temperature,
                        config.TranslatePrams_FirstSingle.Temperature }), "actual retry uses shipped retry parameters");

            var saved = JsonPersister.Load<ConfigSave_Translate>(FileFor(task, GenerateFileType.Config));
            Check(saved.PreserveSrtIds && saved.StructuredSrt && saved.TemplateConfig == templateName,
                "reopen saved task configuration");
            var data = new SrtTranslateData(job, saved.FileName);
            Check(data.Dic_Cleaned!.Keys.SequenceEqual(new[] { 7, 19 }) &&
                data.Dic_Cleaned[7].Text == first && data.Dic_Cleaned[19].Text == second,
                "shipped cleanup preserves subtitle cues and newlines");
            Check(data.Dic_Successful!.Count == 2 && data.Dic_Failed!.Count == 0, "reopened task has both verified cues");
            var exported = SrtPersister.Load(FileFor(task, GenerateFileType.Merged));
            Check(exported.Keys.SequenceEqual(new[] { 7, 19 }) &&
                exported[7].Text == "车站在哪里？\n在北口。" && exported[19].Text == "请过桥。" &&
                exported.All(pair => pair.Value.Time == source[pair.Key].Time), "export keeps timestamps and line boundaries");
            var reopened = SrtWorkbenchSnapshot.ReadSaved(job, saved.FileName, true, true);
            Check(reopened.VerifiedCount == 2 && reopened.FailedCount == 0 && reopened.Exported,
                "workbench reads saved output");
            Console.WriteLine("Published template smoke passed: actual cleanup and validator, retry, export and reopen.");
        }
        finally { Directory.Delete(jobDir, recursive: true); }
    }

    internal static void Run()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string previous = Directory.GetCurrentDirectory();
        string root = Path.Combine(Path.GetTempPath(), "ait-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Directory.SetCurrentDirectory(root);
            Directory.CreateDirectory("模板/smoke/提示词");
            Directory.CreateDirectory("模板/smoke/校验规则");
            Directory.CreateDirectory("模板/smoke/名词替换");
            Directory.CreateDirectory("模板/smoke/清理规则");
            JsonPersister.Save(new[] { ExampleDialogue.System("translate"), new ExampleDialogue("user", "") },
                PublicParams.GetTemplateFilePath("smoke", TemplateType.Prompt, "test"));
            JsonPersister.Save(new Dictionary<string, string>(), PublicParams.GetTemplateFilePath("smoke", TemplateType.Replace, "test"));
            File.WriteAllText(PublicParams.GetTemplateFilePath("smoke", TemplateType.Verification, "test"),
                "return (Translated.StartsWith(\"OK\"), \"bad translation\");");
            File.WriteAllText(PublicParams.GetTemplateFilePath("smoke", TemplateType.Clean, "test"),
                "Strs.RemoveAll(s => s == \"IGNORE\"); return Strs;");
            File.WriteAllText(PublicParams.GetTemplateFilePath("smoke", TemplateType.Clean, "all-filtered"),
                "Strs.Clear(); return Strs;");
            Csv(false);
            Csv(true);
            Kv(false);
            Kv(true);
            MToolMetadata();
            TaskCardExportState();
            Txt();
            AutomaticRetry();
            PauseResume();
            EmptyTasks();
            BatchBoundaries();
            LargeSummary();
            LargeWorkbench();
            QuickSettings();
            PromptSwitching();
            Console.WriteLine("CSV/KV/TXT actual translator retry, checkpoint and export passed.");
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
            Directory.Delete(root, true);
        }
    }

    private static void QuickSettings()
    {
        string templatePath = PublicParams.GetTemplateFilePath(TemplateType.TemplateConfig, "quick");
        var a = TaskFor(TranslateDataType.Txt, "quick-a", "out.txt");
        var b = TaskFor(TranslateDataType.Txt, "quick-b", "out.txt");
        var template = a.TemplateConfigParams;
        template.TranslatePrams_FirstSingle = new() { Temperature = .6, TopP = .91, MaxTokens = 111, Stops = ["stop"], FrequencyPenalty = .2 };
        template.TranslatePrams_FirstMult = new() { Temperature = .7, TopP = .92, MaxTokens = 222, Stops = [] };
        template.TranslatePrams_Retry = new() { Temperature = .2, TopP = .93, MaxTokens = 333, Stops = [] };
        JsonPersister.Save(template, templatePath);
        a.TemplateConfig = b.TemplateConfig = new Template { Name = "quick" };
        a.Replaces.Add(new("駅", "原词"));
        string configPath = FileFor(a, GenerateFileType.Config);
        void Persist() => JsonPersister.Save(new ConfigSave_Translate
        {
            TemplateConfig = a.TemplateConfig?.Name, RequestOverrides = a.RequestOverrides,
            Replaces = a.Replaces.ToDictionary(x => x.Key, x => x.Value!)
        }, configPath);
        Persist();
        var before = File.ReadAllBytes(configPath);
        var templateBefore = File.ReadAllBytes(templatePath);
        var discard = ViewModel_TaskConfigView.Create(a);
        Check(discard.Single.TemplateTemperature == "0.6", "template preview");
        discard.Replaces[0].Value = "不应写入";
        discard.Single.Temperature = "1";
        Check(discard.ValidateError() && a.Replaces[0].Value == "原词" && a.RequestOverrides is null &&
              File.ReadAllBytes(configPath).SequenceEqual(before), "cancel retains live values and saved bytes");
        var edit = ViewModel_TaskConfigView.Create(a);
        edit.Single.Temperature = "NaN";
        Check(!edit.ValidateError(), "reject nonfinite draft");
        edit.Single.Temperature = "0";
        edit.Single.MaxTokens = "123";
        edit.Batch.Temperature = "0.8";
        edit.Batch.TopP = "0.66";
        edit.Retry.MaxTokens = "345";
        edit.Retry.Temperature = "0.15";
        edit.HistoryCount = "0";
        edit.Replaces[0].Value = "确认词";
        Check(edit.ValidateError(), "valid zero and independent stages");
        edit.CopyTo(a);
        Persist();
        var saved = JsonPersister.Load<ConfigSave_Translate>(configPath);
        Check(saved.RequestOverrides?.Single?.Temperature == 0 && saved.RequestOverrides.HistoryCount == 0
              && saved.Replaces["駅"] == "确认词" && a.Replaces[0].Value == "确认词",
              "confirmed draft persisted including explicit zero");
        Check(File.ReadAllBytes(templatePath).SequenceEqual(templateBefore) && b.RequestOverrides is null, "template and other task unchanged");
        var old = Newtonsoft.Json.JsonConvert.DeserializeObject<ConfigSave_Translate>("{}")!;
        Check(old.RequestOverrides is null, "old config inherits");

        // Template can change while a task waits; resolution occurs when the
        // actual worker is constructed, not while the dialog is open.
        template.TranslatePrams_FirstSingle.Temperature = .4;
        JsonPersister.Save(template, templatePath);
        var newTemplateBytes = File.ReadAllBytes(templatePath);
        a.RequestOverrides = saved.RequestOverrides;
        a.TemplateConfigParams = TaskRequestOverrides.LoadForRun(templatePath, a.RequestOverrides);
        b.TemplateConfigParams = TaskRequestOverrides.LoadForRun(templatePath, b.RequestOverrides);
        TxtPersister.Save(["駅", "橋"], FileFor(a, GenerateFileType.Source));
        TxtTranslateData.Clear(a.DicName, PublicParams.GetTemplateFilePath("smoke", TemplateType.Clean, "test"), default);
        TxtPersister.Save(["駅"], FileFor(b, GenerateFileType.Source));
        TxtTranslateData.Clear(b.DicName, PublicParams.GetTemplateFilePath("smoke", TemplateType.Clean, "test"), default);

        // Actual translator: wrong batch size -> single -> rejected retry -> next
        // single. The real communicator serializes the HTTP body into our handler.
        var worker = new TxtTranslator(a);
        using var capture = new BodyHandler("wrong row count", "bad first", "OK one", "OK two") { FailAt = 4 };
        using var api = new OpenAICommunicator("http://127.0.0.1:9999", null, "mock", null, capture);
        RunHttpWorker(worker, api, pauseExpected: true);
        Check(capture.Bodies.Count == 4, "three-stage request count");
        AssertPayload(capture.Bodies[0], .8, 222, .66);
        AssertPayload(capture.Bodies[1], 0, 123, .91);
        AssertPayload(capture.Bodies[2], .15, 345, .93);
        AssertPayload(capture.Bodies[3], 0, 123, .91);
        Check(capture.Bodies[1]["frequency_penalty"]!.Value<double>() == .2
              && capture.Bodies[1]["stop"]![0]!.Value<string>() == "stop", "unexposed parameters inherited");
        Check(capture.Bodies[1]["messages"]!.Last!["content"]!.Value<string>()!.Contains("确认词") &&
              worker._history.Count == 0, "confirmed glossary and zero history applied");
        var checkpoint = File.ReadAllBytes(FileFor(a, GenerateFileType.Successful));

        var other = new TxtTranslator(b);
        using var inherited = new BodyHandler("OK b");
        using var otherApi = new OpenAICommunicator("http://127.0.0.1:9999", null, "mock", null, inherited);
        other._communicator = otherApi;
        other.TranslateData.GetUntranslatedData();
        other.Translate();
        AssertPayload(inherited.Bodies.Single(), .4, 111, .91);

        // An extra-JSON profile remains the final authority for request fields.
        using var extras = new BodyHandler("OK extra");
        using var extraApi = new OpenAICommunicator("http://127.0.0.1:9999", null, "mock",
            """{"temperature":0.1,"max_tokens":null}""", extras);
        worker._communicator = extraApi;
        worker.TryTranslate("text", "", false, TryTranslateType.Single);
        Check(extras.Bodies.Single()["temperature"]!.Value<double>() == .1 &&
            !extras.Bodies.Single().ContainsKey("max_tokens"), "final extra JSON precedence");

        // Pause/edit/restart boundary: saved override is not a live template
        // mutation. A completed row remains complete after resetting overrides.
        a.State = TaskState.Pause;
        var reset = ViewModel_TaskConfigView.Create(a);
        reset.ResetRequestOverrides();
        Check(reset.TemplateHistoryCount == "10" && reset.ValidateError(), "reset preview");
        reset.CopyTo(a);
        Persist();
        Check(JsonPersister.Load<ConfigSave_Translate>(configPath).RequestOverrides is null, "reset persists inheritance");
        Check(a.TemplateConfigParams.TranslatePrams_FirstSingle.Temperature == 0, "old run snapshot not changed");
        a.TemplateConfigParams = TaskRequestOverrides.LoadForRun(templatePath, a.RequestOverrides);
        var resumed = new TxtTranslator(a);
        resumed.TranslateData.GetUntranslatedData();
        Check(resumed.Data.Dic_NotTranslated.Count == 1 && resumed.Data.Dic_NotTranslated.ContainsKey(1) &&
            resumed.Data.Dic_Successful[0] == "OK one" &&
            File.ReadAllBytes(FileFor(a, GenerateFileType.Successful)).SequenceEqual(checkpoint), "resume preserves verified rows");
        using var final = new BodyHandler("OK next");
        using var finalApi = new OpenAICommunicator("http://127.0.0.1:9999", null, "mock", null, final);
        RunHttpWorker(resumed, finalApi, pauseExpected: false);
        AssertPayload(final.Bodies.Single(), .4, 111, .91);
        Check(TxtPersister.Load(FileFor(a, GenerateFileType.Merged)).SequenceEqual(new[] { "OK one", "OK next" }),
            "actual resumed worker sends only pending row, keeps prior export");
        Check(File.ReadAllBytes(templatePath).SequenceEqual(newTemplateBytes), "template never rewritten by override or reset");

        // Exercise structured request path in actual TranslatorBase, not just
        // the serializer; the separate SRT full pipeline smoke remains intact.
        using var structured = new BodyHandler("""{"cue_id":7,"lines":[{"line":1,"text":"OK"}]}""");
        using var structuredApi = new OpenAICommunicator("http://127.0.0.1:9999", null, "mock",
            """{"response_format":{"type":"json_object"},"stop":["bad"]}""", structured);
        resumed._communicator = structuredApi;
        resumed._history.Enqueue(new("assistant", "unwanted history"));
        resumed.TryTranslate(StructuredSubtitle.Input(7, ["原文"]), "", true, TryTranslateType.Single, StructuredSubtitle.Format());
        var schema = structured.Bodies.Single();
        Check(schema["response_format"]?["type"]?.Value<string>() == "json_schema" &&
              !schema.ContainsKey("stop") && schema["messages"]!.Count() == 2, "structured request keeps schema and strips stop and history");
        Console.WriteLine("Task quick settings drafts, persistence, inheritance, final HTTP payloads and resume passed.");
    }

    private static void PromptSwitching()
    {
        const string folder = "smoke";
        const string otherFolder = "smoke-other";
        string ConfigPath(string name) => PublicParams.GetTemplateFilePath(TemplateType.TemplateConfig, name);
        string PromptPath(string f, string n) => PublicParams.GetTemplateFilePath(f, TemplateType.Prompt, n);
        void WritePrompt(string f, string n, string tag)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PromptPath(f, n))!);
            JsonPersister.Save(new[] { ExampleDialogue.System(tag + "-system"), ExampleDialogue.Input(tag + "-example-user"),
                ExampleDialogue.Output(tag + "-example-assistant"), ExampleDialogue.Input(tag + "-prefix:") }, PromptPath(f, n));
        }
        var a = TaskFor(TranslateDataType.Txt, "prompt-a", "out.txt");
        var b = TaskFor(TranslateDataType.Txt, "prompt-b", "out.txt");
        var template = a.TemplateConfigParams;
        template.PromptTemplate = "base-prompt";
        WritePrompt(folder, "base-prompt", "BASE");
        WritePrompt(folder, "alternate", "SELECTED");
        WritePrompt(otherFolder, "alternate", "WRONGFOLDER");
        WritePrompt(otherFolder, "base-prompt", "OTHERBASE");
        JsonPersister.Save(template, ConfigPath("promptconfig"));
        template.TemplateDic = otherFolder;
        JsonPersister.Save(template, ConfigPath("promptconfig-other"));
        template.TemplateDic = folder;
        a.TemplateConfig = b.TemplateConfig = new Template { Name = "promptconfig" };
        string savePath = FileFor(a, GenerateFileType.Config);
        void Persist() => JsonPersister.Save(new ConfigSave_Translate { TemplateConfig = a.TemplateConfig!.Name,
            RequestOverrides = a.RequestOverrides }, savePath);
        Persist();
        var before = File.ReadAllBytes(savePath);
        var sharedBefore = File.ReadAllBytes(ConfigPath("promptconfig"));

        var canonical = PromptPath(folder, "alternate");
        WritePrompt(folder, "alternate_bak", "RECOVERED");
        var backup = PromptPath(folder, "alternate_bak");
        byte[] canonicalBefore = File.ReadAllBytes(canonical), backupBefore = File.ReadAllBytes(backup);
        var discard = ViewModel_TaskConfigView.Create(a);
        Check(discard.SelectedPrompt!.Override is null && discard.PromptPreview.Contains("BASE-system"),
            "prompt defaults to inheritance");
        discard.SelectedPrompt = discard.PromptChoices.Single(o => o.Override?.Name == "alternate");
        Check(discard.PromptChoices.All(o => o.Override?.Name != "alternate_bak") &&
              discard.PromptPreview.Contains("SELECTED-prefix") && !discard.PromptPreview.Contains("RECOVERED") &&
              discard.ValidateError(), "preview uses canonical, no backup choice");
        Check(a.RequestOverrides is null && File.ReadAllBytes(savePath).SequenceEqual(before) &&
              File.ReadAllBytes(canonical).SequenceEqual(canonicalBefore) && File.ReadAllBytes(backup).SequenceEqual(backupBefore),
              "preview/cancel preserves canonical, backup and task");
        var edit = ViewModel_TaskConfigView.Create(a);
        edit.SelectedPrompt = edit.PromptChoices.Single(o => o.Override?.Name == "alternate");
        edit.Single.Temperature = "0";
        edit.CopyTo(a); Persist();
        var persisted = JsonPersister.Load<ConfigSave_Translate>(savePath);
        Check(persisted.RequestOverrides?.Prompt == new TaskPromptOverride(folder, "alternate") &&
              persisted.RequestOverrides.Single?.Temperature == 0 && b.RequestOverrides is null,
              "prompt and request parameter override persisted, isolated");
        a.RequestOverrides = persisted.RequestOverrides;
        var reopen = ViewModel_TaskConfigView.Create(a);
        Check(reopen.SelectedPrompt?.Override == persisted.RequestOverrides.Prompt &&
              reopen.PromptPreview.Contains("SELECTED-system"), "prompt selection reload");
        reopen.ResetRequestOverrides();
        Check(reopen.SelectedPrompt?.Override == persisted.RequestOverrides.Prompt, "reset request parameters retains prompt choice");
        reopen.TemplateConfig = new Template { Name = "promptconfig-other" };
        Check(!reopen.ValidateError() && reopen.PromptNote.Contains("文件夹") &&
              !reopen.PromptPreview.Contains("WRONGFOLDER"), "same basename in different folder requires explicit choice");
        reopen.SelectedPrompt = reopen.PromptChoices.Single(o => o.Override is null);
        Check(reopen.ValidateError() && reopen.PromptPreview.Contains("OTHERBASE-system"), "inheritance resolves changed directory");

        // Shared config changes while queued. Even a same-name file in the
        // newly selected directory must not silently receive the override.
        template.TemplateDic = otherFolder;
        JsonPersister.Save(template, ConfigPath("promptconfig"));
        bool mismatch = false;
        try { TaskRequestOverrides.LoadForRun(ConfigPath("promptconfig"), a.RequestOverrides); }
        catch (AITranslator.Exceptions.KnownException) { mismatch = true; }
        Check(mismatch, "queued folder mismatch stops before translator");
        template.TemplateDic = folder;
        JsonPersister.Save(template, ConfigPath("promptconfig"));
        a.TemplateConfigParams = TaskRequestOverrides.LoadForRun(ConfigPath("promptconfig"), a.RequestOverrides);
        b.TemplateConfigParams = TaskRequestOverrides.LoadForRun(ConfigPath("promptconfig"), b.RequestOverrides);
        Check(a.TemplateConfigParams.PromptTemplate == "alternate" &&
              b.TemplateConfigParams.PromptTemplate == "base-prompt" &&
              a.TemplateConfigParams.CleanTemplate == template.CleanTemplate &&
              a.TemplateConfigParams.VerificationTemplate == template.VerificationTemplate &&
              a.TemplateConfigParams.ReplaceTemplate == template.ReplaceTemplate, "override only selected prompt");

        TxtPersister.Save(["駅", "橋"], FileFor(a, GenerateFileType.Source));
        TxtTranslateData.Clear(a.DicName, PublicParams.GetTemplateFilePath(folder, TemplateType.Clean, "test"), default);
        TxtPersister.Save(["駅"], FileFor(b, GenerateFileType.Source));
        TxtTranslateData.Clear(b.DicName, PublicParams.GetTemplateFilePath(folder, TemplateType.Clean, "test"), default);
        var worker = new TxtTranslator(a);
        Check(!File.Exists(backup) && File.ReadAllBytes(canonical).SequenceEqual(backupBefore),
              "real worker preserves existing backup recovery behavior");
        void Plain(JObject body, string tag, string excluded)
        {
            var messages = (JArray)body["messages"]!;
            Check(messages.Any(m => (string?)m["role"] == "system" && (string?)m["content"] == tag + "-system") &&
                  messages.Any(m => (string?)m["role"] == "assistant" && (string?)m["content"] == tag + "-example-assistant") &&
                  (string?)messages.Last!["role"] == "user" && ((string?)messages.Last!["content"])!.StartsWith(tag + "-prefix:") &&
                  !messages.ToString().Contains(excluded), "plain HTTP has selected roles and live prefix");
        }
        using var paused = new BodyHandler("wrong row count", "OK first", "unused") { FailAt = 3 };
        using var api = new OpenAICommunicator("http://127.0.0.1:9999", null, "mock", null, paused);
        RunHttpWorker(worker, api, pauseExpected: true);
        Check(paused.Bodies.Count == 3, "expected batch/single/interruption");
        foreach (var body in paused.Bodies) Plain(body, "RECOVERED", "BASE-");
        var checkpoint = File.ReadAllBytes(FileFor(a, GenerateFileType.Successful));

        using var other = new BodyHandler("OK B");
        using var otherApi = new OpenAICommunicator("http://127.0.0.1:9999", null, "mock", null, other);
        RunHttpWorker(new TxtTranslator(b), otherApi, pauseExpected: false);
        Plain(other.Bodies.Single(), "BASE", "RECOVERED-");

        var reset = ViewModel_TaskConfigView.Create(a);
        reset.SelectedPrompt = reset.PromptChoices.Single(o => o.Override is null);
        reset.CopyTo(a); Persist();
        Check(JsonPersister.Load<ConfigSave_Translate>(savePath).RequestOverrides?.Prompt is null &&
              a.RequestOverrides?.Single?.Temperature == 0, "restore prompt inheritance retains independent parameters");
        Check(a.TemplateConfigParams.PromptTemplate == "alternate", "old run snapshot untouched");
        a.TemplateConfigParams = TaskRequestOverrides.LoadForRun(ConfigPath("promptconfig"), a.RequestOverrides);
        var resumed = new TxtTranslator(a);
        resumed.TranslateData.GetUntranslatedData();
        Check(resumed.Data.Dic_NotTranslated.Count == 1 &&
              File.ReadAllBytes(FileFor(a, GenerateFileType.Successful)).SequenceEqual(checkpoint),
              "pause and restart only pending text");
        using var final = new BodyHandler("OK next");
        using var finalApi = new OpenAICommunicator("http://127.0.0.1:9999", null, "mock", null, final);
        RunHttpWorker(resumed, finalApi, pauseExpected: false);
        Plain(final.Bodies.Single(), "BASE", "RECOVERED-");
        Check(TxtPersister.Load(FileFor(a, GenerateFileType.Merged)).SequenceEqual(new[] { "OK first", "OK next" }),
              "prompt switching preserves verified translation");

        // Missing override must be shown in settings and rejected at start.
        var missing = new TaskRequestOverrides(Prompt: new(folder, "missing"));
        a.RequestOverrides = missing;
        var bad = ViewModel_TaskConfigView.Create(a);
        Check(!bad.ValidateError() && bad.PromptNote.Contains("不存在"), "missing selection retained and recoverable");
        bool missingAtStart = false;
        try { TaskRequestOverrides.LoadForRun(ConfigPath("promptconfig"), missing); }
        catch (AITranslator.Exceptions.KnownException) { missingAtStart = true; }
        Check(missingAtStart && Newtonsoft.Json.JsonConvert.DeserializeObject<ConfigSave_Translate>("{}")!.RequestOverrides is null,
              "missing override rejected; old config remains inherited");
        Check(File.ReadAllBytes(ConfigPath("promptconfig")).SequenceEqual(sharedBefore),
              "task selection never writes shared config");

        // Actual SRT worker + real HTTP serialization, two cues to create
        // history; both requests keep selected system/prefix but not examples/history.
        var srt = TaskFor(TranslateDataType.Srt, "prompt-srt", "out.srt", true);
        srt.StructuredSrt = true;
        srt.RequestOverrides = persisted.RequestOverrides;
        srt.TemplateConfigParams = TaskRequestOverrides.LoadForRun(ConfigPath("promptconfig"), srt.RequestOverrides);
        SrtPersister.Save(new Dictionary<int,SrtData>
        {
            [7] = new(["00:00:01,000 --> 00:00:02,000", "駅"]),
            [19] = new(["00:00:03,000 --> 00:00:04,000", "橋"])
        }, FileFor(srt, GenerateFileType.Source));
        using var srtHandler = new BodyHandler(
            """{"cue_id":7,"lines":[{"line":1,"text":"OK first"}]}""",
            """{"cue_id":19,"lines":[{"line":1,"text":"OK second"}]}""");
        using var srtApi = new OpenAICommunicator("http://127.0.0.1:9999", null, "mock", null, srtHandler);
        RunHttpWorker(new SrtTranslator(srt), srtApi, pauseExpected: false);
        Check(srtHandler.Bodies.Count == 2, "actual structured SRT requests");
        foreach (var body in srtHandler.Bodies)
        {
            var messages = (JArray)body["messages"]!;
            Check(body["response_format"]?["type"]?.Value<string>() == "json_schema" &&
                  messages.Count == 2 && (string?)messages[0]["role"] == "system" &&
                  ((string?)messages[0]["content"])!.Contains("RECOVERED-system") &&
                  (string?)messages[1]["role"] == "user" &&
                  ((string?)messages[1]["content"])!.StartsWith("RECOVERED-prefix:") &&
                  !messages.ToString().Contains("example-assistant") &&
                  !messages.ToString().Contains("OK first") && !messages.ToString().Contains("BASE-"),
                  "structured SRT uses selected system and live prefix, no examples/history");
        }
        var exported = SrtPersister.Load(FileFor(srt, GenerateFileType.Merged));
        Check(exported[7].Text == "OK first" && exported[19].Text == "OK second", "structured SRT export through real worker");
        Console.WriteLine("Task prompt selection, canonical preview, backup recovery, folder mismatch, saved draft and plain/SRT HTTP payloads passed.");
    }

    private static void RunHttpWorker(TranslatorBase worker, OpenAICommunicator api, bool pauseExpected)
    {
        using var finished = new ManualResetEventSlim();
        bool? paused = null;
        worker.Stoped += (_, e) => { paused = e.IsPause; finished.Set(); };
        CommunicatorFactory.Next = api;
        try
        {
            worker.Start();
            Check(finished.Wait(TimeSpan.FromSeconds(30)), "HTTP worker finished");
            Check(paused == pauseExpected, "HTTP worker pause/complete");
        }
        finally { CommunicatorFactory.Next = null; }
    }

    private static void AssertPayload(Newtonsoft.Json.Linq.JObject body, double t, int m, double p)
    {
        Check(body["temperature"]!.Value<double>() == t && body["max_tokens"]!.Value<int>() == m &&
              body["top_p"]!.Value<double>() == p, "request stage final payload");
    }

    private sealed class BodyHandler(params string[] replies) : HttpMessageHandler
    {
        internal List<Newtonsoft.Json.Linq.JObject> Bodies { get; } = new();
        internal int FailAt { get; init; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(Newtonsoft.Json.Linq.JObject.Parse(await request.Content!.ReadAsStringAsync(ct)));
            if (Bodies.Count > replies.Length) throw new Exception("Unexpected request");
            if (Bodies.Count == FailAt) return new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized);
            var body = new Newtonsoft.Json.Linq.JObject { ["choices"] = new Newtonsoft.Json.Linq.JArray(
                new Newtonsoft.Json.Linq.JObject { ["finish_reason"] = "stop",
                    ["message"] = new Newtonsoft.Json.Linq.JObject { ["content"] = replies[Bodies.Count - 1] } }) };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body.ToString()) };
        }
    }

    private static TranslationTask TaskFor(TranslateDataType type, string folder, string fileName, bool preserveSrtIds = false)
    {
        Directory.CreateDirectory(PublicParams.GetDicName(folder));
        var config = new ConfigSave_DefaultTemplate
        {
            TemplateDic = "smoke", PromptTemplate = "test", VerificationTemplate = "test",
            ReplaceTemplate = "test", CleanTemplate = "test", HistoryCount = 10
        };
        config.VerifyData();
        return new TranslationTask { DicName = folder, FileName = fileName, TranslateType = type, TemplateConfigParams = config, PreserveSrtIds = preserveSrtIds };
    }
    private static string FileFor(TranslationTask task, GenerateFileType type) =>
        PublicParams.GetFileName(task.DicName, task.FileName, task.TranslateType, type);

    private static void Translate(TranslatorBase translator, params string[] replies)
    {
        using var mock = new Mock(replies);
        translator._communicator = mock;
        translator.TranslateData.GetUntranslatedData();
        translator.Translate();
        Check(mock.Remaining == 0, "all expected mocked replies used");
    }

    private static void Csv(bool matchingBatch)
    {
        var task = TaskFor(TranslateDataType.Tpp, matchingBatch ? "csv-matching" : "csv-fallback", "out");
        const string text = "駅||入口";
        string a = Path.Combine("maps", "a.csv"), b = Path.Combine("events", "b.csv");
        var raw = new Dictionary<string, Dictionary<string, string?>>
        {
            [a] = new() { [text] = "" }, [b] = new() { [text] = "" }
        };
        CsvPersister.SaveToFolder(FileFor(task, GenerateFileType.Source), raw);
        TppTranslateData.Clear(task.DicName, PublicParams.GetTemplateFilePath("smoke", TemplateType.Clean, "test"), default);
        var translator = new TppTranslator(task);
        // Use the actual dictionary enumeration order, independent of filesystem directory order.
        var keys = translator.Data.Dic_Cleaned!.Keys.ToArray();
        Translate(translator, matchingBatch
            ? ["bad first\nbad second", "OK first", "bad final"]
            : ["wrong batch row count", "bad first", "OK first", "bad second", "bad final"]);
        var saved = new TppTranslateData(task.DicName, task.FileName);
        Check(saved.Dic_Successful!.Count == 1 && saved.Dic_Successful[keys[0]] == "OK first", "CSV corrected retry saved under original key");
        Check(saved.Dic_Failed!.Count == 1 && saved.Dic_Failed[keys[1]] == "bad final", "CSV final rejection saved under separate file key");
        Check(translator._history.Where(x => x.role == "assistant").Select(x => x.content).SequenceEqual(new[] { "OK first" }), "CSV rejected replies excluded from history");
        Check(task.Progress == 100, "CSV processed progress after two attempts");
        CheckSummary(task, false, 1, 1, 0);
        CheckRows(task, keys[0], keys[1], text, text);
        var csvPreview = ReadRows(task);
        Check(csvPreview.Single(row => row.Key == keys[0]).Location == keys[0].Split("||", 2)[0] &&
            csvPreview.Single(row => row.Key == keys[1]).Location == keys[1].Split("||", 2)[0],
            "CSV workbench splits only the first separator for file location");
        // Explicit merge still includes failed attempts, with the original keys and their respective paths.
        translator.MergeData();
        var merged = CsvPersister.LoadMergeDicFromFolder(FileFor(task, GenerateFileType.Merged));
        Check(merged.Count == 2 && merged[keys[0]] == "OK first" && merged[keys[1]] == "bad final", "CSV explicit export correct paths");
        CheckSummary(task, true, 1, 1, 0);
        saved.ClearFailedData();
        JsonPersister.Save(saved.Dic_Failed.ToSeparateDic(), FileFor(task, GenerateFileType.Failed));
        var retry = new TppTranslator(task);
        CheckSummary(task, false, 1, 0, 1);
        retry.LoadHistory();
        Check(retry._history.First().content!.EndsWith(text) && !retry._history.First().content!.Contains(".csv"), "CSV resume history uses source text, not file identity");
        Translate(retry, "OK second");
        retry.MergeData();
        var final = CsvPersister.LoadMergeDicFromFolder(FileFor(task, GenerateFileType.Merged));
        Check(final[keys[0]] == "OK first" && final[keys[1]] == "OK second", "CSV retry preserves verified text and exports both files");
        CheckSummary(task, true, 2, 0, 0);
        Check(task.TextWorkbench!.ReadSince(-1).Rows.All(row => row.Status == TextRowStatus.Verified), "CSV retry workbench verified");
    }

    private static void Kv(bool distinctKey)
    {
        var task = TaskFor(TranslateDataType.KV, distinctKey ? "kv-distinct-key" : "kv", "out.json");
        const string first = "駅Ａへ";
        string second = distinctKey ? "別の鍵" : "駅Aへ";
        var raw = new Dictionary<string, string> { [first] = "駅Ａへ", [second] = "駅Aへ" };
        JsonPersister.Save(raw, FileFor(task, GenerateFileType.Source));
        KVTranslateData.Clear(task.DicName, PublicParams.GetTemplateFilePath("smoke", TemplateType.Clean, "test"), default);
        var translator = new KVTranslator(task);
        Translate(translator, "bad first\nbad second", "OK first", "bad final");
        var saved = new KVTranslateData(task.DicName, task.FileName);
        Check(saved.Dic_Successful!.Count == 1 && saved.Dic_Successful[first] == "OK first", "KV corrected retry preserved");
        Check(saved.Dic_Failed!.Count == 1 && saved.Dic_Failed[second] == "bad final", "KV rejected retry preserved as failed only");
        Check(translator._history.Where(x => x.role == "assistant").Select(x => x.content).SequenceEqual(new[] { "OK first" }), "KV rejected replies not in history");
        CheckSummary(task, false, 1, 1, 0);
        CheckRows(task, first, second, "駅Aへ", "駅Aへ");
        Check(ReadRows(task).Single(row => row.Key == second).Location == second, "KV key and cleaned display value separate");
        translator.MergeData();
        CheckSummary(task, true, 1, 1, 0);
        var merged = JsonPersister.Load<Dictionary<string, string>>(FileFor(task, GenerateFileType.Merged));
        Check(merged[first] == "OK first" && merged[second] == "bad final", "KV explicit export");
        string failedPath = FileFor(task, GenerateFileType.Failed);
        string backup = Path.Combine(Path.GetDirectoryName(failedPath)!, Path.GetFileNameWithoutExtension(failedPath) + "_bak.json");
        if (distinctKey)
        {
            File.WriteAllText(backup, Newtonsoft.Json.JsonConvert.SerializeObject(new Dictionary<string,string> { [second] = "backup attempt" }));
            byte[] primaryBytes = File.ReadAllBytes(failedPath), backupBytes = File.ReadAllBytes(backup);
            for (int i = 0; i < 2; i++)
            {
                Check(ReadRows(task).Single(row => row.Key == second).Translation == "bad final", "preview reads primary only");
                Check(File.ReadAllBytes(failedPath).SequenceEqual(primaryBytes) && File.ReadAllBytes(backup).SequenceEqual(backupBytes), "preview never mutates checkpoint");
            }
            var resumed = new KVTranslator(task);
            Check(task.TextWorkbench!.ReadSince(-1).Rows.Single(row => row.Key == second).Translation == "backup attempt",
                "actual worker replaces preview with resolved checkpoint");
            File.Move(failedPath, backup);
            bool unavailable = false;
            try { ReadRows(task); } catch (IOException) { unavailable = true; }
            Check(unavailable && File.Exists(backup), "backup-only preview unavailable without recovery");
            File.Move(backup, failedPath);
        }
        saved.ClearFailedData();
        JsonPersister.Save(saved.Dic_Failed, FileFor(task, GenerateFileType.Failed));
        var retry = new KVTranslator(task);
        Check(task.TextWorkbench!.ReadSince(-1).Rows.Single(row => row.Key == second).Status == TextRowStatus.Pending, "manual retry pending row");
        Translate(retry, "OK second");
        retry.MergeData();
        merged = JsonPersister.Load<Dictionary<string, string>>(FileFor(task, GenerateFileType.Merged));
        Check(merged[first] == "OK first" && merged[second] == "OK second", "KV retry preserves earlier validated entry");
    }

    private static void MToolMetadata()
    {
        const string meta = "MTool_Meta_DO_NOT_REMOVE_fixture";
        const string opaque = "MTool_Meta_DO_NOT_REMOVE_object";
        const string first = "駅Ａへ";
        const string second = "mtool_meta_do_not_remove_dialogue"; // case-sensitive, ordinary key
        const string literal = """
            {
                "MTool_Meta_DO_NOT_REMOVE_fixture": "　Ａ  2026-01-01T00:00:00Z　",
                "駅Ａへ": "駅Ａへ",
                "MTool_Meta_DO_NOT_REMOVE_object": {"precision": 1.12345678901234567890123456789012345678, "huge": 123456789012345678901234567890, "date": "2026-01-01T00:00:00Z", "items": [null, false, "　"]},
                "mtool_meta_do_not_remove_dialogue": "橋"
            }
            """;
        const string marker = "MTool_Meta_DO_NOT_REMOVE";
        string external = Path.GetFullPath("mtool-external.json");
        File.WriteAllText(external, literal);
        var task = TaskFor(TranslateDataType.KV, "mtool", "out.json");
        // Same literal-file load / source save as the WPF constructor.
        KVSourceJson.Load(external).Save(FileFor(task, GenerateFileType.Source));
        void CheckExport(string path, params string[] expectedKeys)
        {
            using var original = System.Text.Json.JsonDocument.Parse(literal);
            using var output = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var input = original.RootElement;
            var result = output.RootElement;
            Check(result.EnumerateObject().Select(x => x.Name).SequenceEqual(expectedKeys),
                "MTool exact original relative key order");
            foreach (var key in new[] { meta, opaque })
                Check(result.GetProperty(key).ValueKind == input.GetProperty(key).ValueKind &&
                    result.GetProperty(key).GetRawText() == input.GetProperty(key).GetRawText(),
                    "MTool raw metadata token (including precise numbers, nested types, whitespace and date string) preserved");
        }
        CheckExport(FileFor(task, GenerateFileType.Source), meta, first, opaque, second);

        File.WriteAllText(PublicParams.GetTemplateFilePath("smoke", TemplateType.Clean, "mtool"),
            "if (Strs.Exists(s => s.StartsWith(\"MTool_Meta_DO_NOT_REMOVE\"))) throw new System.Exception(\"Metadata reached cleaner\"); return Strs;");
        task.TemplateConfigParams.CleanTemplate = "mtool";
        int requests = 0;
        using var mock = new Mock(["OK first\nbad second", "bad final", "OK second"]);
        mock.InspectRequest = (input, history) =>
        {
            requests++;
            Check(!input.Contains(marker) && !input.Contains("precision") &&
                !history.Any(x => (x.content ?? "").Contains(marker) || (x.content ?? "").Contains("precision")),
                "metadata never in model request or history");
        };
        mock.BeforeReply = remaining =>
        {
            if (remaining != 1) return;
            var persisted = new KVTranslateData(task.DicName, task.FileName);
            Check(persisted.Dic_Successful!.Count == 1 && persisted.Dic_Successful[first] == "OK first" &&
                persisted.Dic_Failed!.Count == 0, "MTool auto retry keeps only verified dialogue");
            CheckSummary(task, false, 1, 0, 1);
            Check(ReadRows(task).Select(x => x.Key).SequenceEqual(new[] { first, second }), "MTool saved workbench excludes metadata");
        };
        var worker = new KVTranslator(task);
        RunWorker(worker, mock, 1);
        Check(requests == 3, "MTool exactly expected requests");
        CheckSummary(task, true, 2, 0, 0);
        Check(worker._history.All(x => !(x.content ?? "").Contains(marker)), "MTool history excludes metadata");
        CheckExport(FileFor(task, GenerateFileType.Merged), meta, first, opaque, second);
        var merged = JObject.Parse(File.ReadAllText(FileFor(task, GenerateFileType.Merged)));
        Check((string?)merged[first] == "OK first" && (string?)merged[second] == "OK second", "MTool dialogue keys and translations");

        // Old checkpoints may contain erroneously normalized/translated markers; original source wins.
        File.WriteAllText(FileFor(task, GenerateFileType.Cleaned),
            "{\"MTool_Meta_DO_NOT_REMOVE_fixture\":\"stale normalized\",\"駅Ａへ\":\"駅Aへ\",\"mtool_meta_do_not_remove_dialogue\":\"橋\"}");
        JsonPersister.Save(new Dictionary<string,string> { [meta] = "stale translation", [first] = "OK first" },
            FileFor(task, GenerateFileType.Successful));
        JsonPersister.Save(new Dictionary<string,string> { [opaque] = "stale failure" },
            FileFor(task, GenerateFileType.Failed));
        Check(!KVTranslateData.HasFailedData(task.DicName), "marker-only saved failures do not warn on manual merge");
        JsonPersister.Save(new Dictionary<string,string> { [opaque] = "stale failure", [second] = "bad final" },
            FileFor(task, GenerateFileType.Failed));
        Check(KVTranslateData.HasFailedData(task.DicName), "dialogue failure still warns on manual merge");
        var resumed = new KVTranslator(task);
        CheckSummary(task, false, 1, 1, 0);
        CheckRows(task, first, second, "駅Aへ", "橋");
        resumed.LoadHistory();
        Check(resumed._history.Count == 2 && resumed._history.All(x => !(x.content ?? "").Contains("stale")),
            "old metadata removed from resume history");
        resumed.MergeData();
        CheckExport(FileFor(task, GenerateFileType.Merged), meta, first, opaque, second);
        CheckSummary(task, true, 1, 1, 0);
        resumed.Data.ClearFailedData();
        resumed.SaveFailedFile();
        var retry = new KVTranslator(task);
        Translate(retry, "OK second");
        retry.MergeData();
        CheckExport(FileFor(task, GenerateFileType.Merged), meta, first, opaque, second);
        CheckSummary(task, true, 2, 0, 0);

        // Metadata-only and metadata plus a filtered ordinary entry: not one model request.
        foreach (bool filtered in new[] { false, true })
        {
            var empty = TaskFor(TranslateDataType.KV, "mtool-empty-" + filtered, "out.json");
            File.WriteAllText(external, filtered
                ? "{\"MTool_Meta_DO_NOT_REMOVE_fixture\":\"　Ａ  \",\"IGNORE\":\"IGNORE\"}"
                : "{\"MTool_Meta_DO_NOT_REMOVE_fixture\":\"　Ａ  \"}");
            KVSourceJson.Load(external).Save(FileFor(empty, GenerateFileType.Source));
            using var zero = new Mock([]);
            RunWorker(new KVTranslator(empty), zero, 0);
            CheckSummary(empty, true, 0, 0, 0);
            Check(double.IsFinite(empty.Progress) && empty.TextWorkbench!.ReadSince(-1).Rows.Count == 0,
                "empty MTool task zero dialogue, finite progress");
            var result = JObject.Parse(File.ReadAllText(FileFor(empty, GenerateFileType.Merged)));
            Check(result.Count == 1 && (string?)result[meta] == "　Ａ  ", "metadata preserved even when no dialogue survives");
        }

        // A stale marker in a legacy checkpoint cannot manufacture source metadata.
        var missing = TaskFor(TranslateDataType.KV, "mtool-no-source-marker", "out.json");
        JsonPersister.Save(new Dictionary<string,string> { [first] = "駅Ａへ" }, FileFor(missing, GenerateFileType.Source));
        JsonPersister.Save(new Dictionary<string,string> { [first] = "駅Aへ", [meta] = "stale" }, FileFor(missing, GenerateFileType.Cleaned));
        JsonPersister.Save(new Dictionary<string,string> { [first] = "OK first", [meta] = "stale" }, FileFor(missing, GenerateFileType.Successful));
        using var none = new Mock([]);
        RunWorker(new KVTranslator(missing), none, 0);
        var noMarker = JObject.Parse(File.ReadAllText(FileFor(missing, GenerateFileType.Merged)));
        Check(noMarker.Count == 1 && (string?)noMarker[first] == "OK first", "no invented marker");
        Console.WriteLine("MTool literal import, exact raw metadata, worker retries, legacy checkpoints, filtered/empty export passed.");
    }

    private static void TaskCardExportState()
    {
        var rows = Enumerable.Range(0, 10).ToDictionary(i => $"駅{i}", i => $"駅{i}");
        foreach (bool failed in new[] { true, false })
        {
            var task = TaskFor(TranslateDataType.KV, "card-" + failed, "out.json");
            JsonPersister.Save(rows, FileFor(task, GenerateFileType.Source));
            string batch = string.Join('\n', Enumerable.Range(0, 10).Select(i => failed && i == 9 ? "bad" : $"OK {i}"));
            using var mock = new Mock(failed ? [batch, "bad final"] : [batch]);
            var worker = new KVTranslator(task);
            using var finished = new ManualResetEventSlim();
            bool? paused = true;
            mock.BeforeReply = remaining =>
            {
                Check(task.State == TaskState.Translating, "active card receives worker state");
                if (remaining == (failed ? 2 : 1))
                    Check(task.ProgressSummary!.CardHeadline == "已校验 0/10" &&
                        task.ProgressSummary.CardDetails.Contains("尚未导出"), "active unprocessed card");
                else
                    Check(task.ProgressSummary!.Retrying && task.ProgressSummary.CardDetails.Contains("重试中"),
                        "active retry detail");
            };
            worker.Stoped += (_, e) => { paused = e.IsPause; finished.Set(); };
            CommunicatorFactory.Next = mock;
            try
            {
                worker.Start();
                Check(finished.Wait(TimeSpan.FromSeconds(30)) && mock.Remaining == 0 &&
                    paused == (failed ? (bool?)null : false), "worker reports needs-merge vs completed");
            }
            finally { CommunicatorFactory.Next = null; }
            if (failed)
            {
                // The desktop stop handler maps null to WaitMerge; the headless
                // test exercises its actual worker and the same saved summary path.
                task.State = TaskState.WaitMerge;
                CheckSummary(task, false, 9, 1, 0);
                Check(task.Progress == 100 && task.ProgressSummary!.VerifiedPercent == 90 &&
                    task.ProgressSummary.CardHeadline == "待修正 1 条 · 已校验 9/10" &&
                    task.ProgressSummary.CardDetails == "已处理 10/10 · 待处理 0 · 尚未导出" &&
                    !File.Exists(FileFor(task, GenerateFileType.Merged)), "WaitMerge is not fully validated or exported");
                Check(NonSrtProgress.ReadSaved(task.DicName, task.FileName, task.TranslateType, false) == task.ProgressSummary,
                    "WaitMerge reloaded");
                // The existing confirmed Merge command calls this worker method.
                worker.MergeData();
                Check(task.State == TaskState.Completed, "manual merge completed state");
                CheckSummary(task, true, 9, 1, 0);
                var reopened = NonSrtProgress.ReadSaved(task.DicName, task.FileName, task.TranslateType, true);
                Check(reopened.CardHeadline == "待修正 1 条 · 已校验 9/10" &&
                    reopened.CardDetails == "已处理 10/10 · 待处理 0 · 已导出" &&
                    reopened.VerifiedPercent == 90 && reopened.HasFailures, "exported with unresolved failure on reopen");
                Check(JsonPersister.Load<Dictionary<string,string>>(FileFor(task, GenerateFileType.Merged))["駅9"] == "bad final",
                    "explicit merge still exports rejected attempt by design");
            }
            else
            {
                CheckSummary(task, true, 10, 0, 0);
                var reopened = NonSrtProgress.ReadSaved(task.DicName, task.FileName, task.TranslateType, true);
                Check(reopened.CardHeadline == "已校验 10/10" && reopened.CardDetails.Contains("已导出") &&
                    !reopened.HasFailures && reopened.VerifiedPercent == 100, "clean export has no false warning");
            }
        }
        var unclean = new NonSrtProgress(false, 0, 0, 0);
        Check(unclean.CardHeadline == "清理完成后显示进度" && unclean.VerifiedPercent == 0 &&
            !unclean.HasFailures && unclean.CardDetails == "尚未导出", "unclean card no fabricated progress");
        Console.WriteLine("Task card validated progress, WaitMerge, manual export, reopen and clean export passed.");
    }

    private static void Txt()
    {
        var task = TaskFor(TranslateDataType.Txt, "txt", "out.txt");
        TxtPersister.Save(["IGNORE", "駅", "駅"], FileFor(task, GenerateFileType.Source));
        TxtTranslateData.Clear(task.DicName, PublicParams.GetTemplateFilePath("smoke", TemplateType.Clean, "test"), default);
        var translator = new TxtTranslator(task);
        Translate(translator, "bad first\nbad second", "OK first", "bad final");
        var saved = new TxtTranslateData(task.DicName, task.FileName);
        Check(saved.List_Cleaned!.Count == 2 && saved.List_Cleaned[0] == "駅" && saved.List_Cleaned[1] == "駅", "TXT cleaned sequence duplicate identity");
        Check(saved.Dic_Successful!.Count == 1 && saved.Dic_Successful[0] == "OK first" &&
            saved.Dic_Failed!.Count == 1 && saved.Dic_Failed[1] == "bad final", "TXT duplicate rows verified separately after reload");
        Check(translator._history.Where(x => x.role == "assistant").Select(x => x.content).SequenceEqual(new[] { "OK first" }), "TXT rejected replies excluded from history");
        CheckSummary(task, false, 1, 1, 0);
        CheckRows(task, "0", "1", "駅", "駅");
        Check(ReadRows(task).Select(row => row.Location).SequenceEqual(new[] { "第 1 行", "第 2 行" }), "TXT cleaned line locations");
        saved.ClearFailedData();
        JsonPersister.Save(saved.Dic_Failed, FileFor(task, GenerateFileType.Failed));
        var retry = new TxtTranslator(task);
        CheckSummary(task, false, 1, 0, 1);
        Translate(retry, "OK second");
        retry.MergeData();
        Check(TxtPersister.Load(FileFor(task, GenerateFileType.Merged)).SequenceEqual(new[] { "OK first", "OK second" }), "TXT retry preserves first duplicate");
    }

    private static void CheckSummary(TranslationTask task, bool exported, int verified, int failed, int pending)
    {
        var live = task.ProgressSummary!;
        var saved = NonSrtProgress.ReadSaved(task.DicName, task.FileName, task.TranslateType, exported);
        Check((live with { Retrying = false }) == saved && live.Verified == verified && live.Failed == failed && live.Pending == pending && live.Exported == exported,
            task.TranslateType + " live/saved processed, validated, unresolved and export counts");
    }

    private static void RunWorker(TranslatorBase translator, Mock mock, int retries)
    {
        using var finished = new ManualResetEventSlim();
        bool? paused = null;
        translator.Stoped += (_, e) => { paused = e.IsPause; finished.Set(); };
        var settings = ViewModelManager.ViewModel.SetView_ViewModel;
        settings.TranslateFailedAgain = retries > 0;
        settings.TranslateFailedTimes = retries;
        CommunicatorFactory.Next = mock;
        try
        {
            translator.Start();
            Check(finished.Wait(TimeSpan.FromSeconds(30)), "worker finished");
            Check(paused == false && mock.Remaining == 0, "worker completed successfully with expected requests");
        }
        finally
        {
            CommunicatorFactory.Next = null;
            settings.TranslateFailedAgain = false;
        }
    }

    private static void AutomaticRetry()
    {
        var task = TaskFor(TranslateDataType.KV, "auto", "out.json");
        var raw = new Dictionary<string, string> { ["駅"] = "駅", ["橋"] = "橋" };
        JsonPersister.Save(raw, FileFor(task, GenerateFileType.Source));
        using var mock = new Mock(["OK first\nbad first", "bad final", "OK second"]);
        mock.BeforeReply = count =>
        {
            if (count == 1)
            {
                // The auto retry must clear persisted failures before the next request, not only in memory.
                var checkpoint = new KVTranslateData(task.DicName, task.FileName);
                Check(checkpoint.Dic_Failed!.Count == 0 && checkpoint.Dic_Successful!["駅"] == "OK first", "auto-retry persisted cleared failures");
                CheckSummary(task, false, 1, 0, 1);
                Check(task.ProgressSummary!.Retrying, "automatic retry badge active before request");
                var rows = task.TextWorkbench!.ReadSince(-1).Rows;
                Check(rows.Single(row => row.Key == "駅").Status == TextRowStatus.Verified &&
                    rows.Single(row => row.Key == "橋").Status == TextRowStatus.Retrying, "automatic retry row active, verified peer preserved");
            }
        };
        RunWorker(new KVTranslator(task), mock, 1);
        CheckSummary(task, true, 2, 0, 0);
    }

    private static void PauseResume()
    {
        var task = TaskFor(TranslateDataType.Txt, "pause-resume", "out.txt");
        TxtPersister.Save(["駅", "橋"], FileFor(task, GenerateFileType.Source));
        using var mock = new Mock(["OK first\nbad second", "unused"]);
        mock.BeforeReply = count =>
        {
            if (count == 1)
            {
                var rows = task.TextWorkbench!.ReadSince(-1).Rows;
                Check(rows[0].Status == TextRowStatus.Verified && rows[1].Status == TextRowStatus.Retrying, "active retry before interruption");
                throw new AITranslator.Exceptions.KnownException("mock pause");
            }
        };
        using var finished = new ManualResetEventSlim();
        bool? paused = null;
        var translator = new TxtTranslator(task);
        translator.Stoped += (_, e) => { paused = e.IsPause; finished.Set(); };
        CommunicatorFactory.Next = mock;
        try
        {
            translator.Start();
            Check(finished.Wait(TimeSpan.FromSeconds(30)) && paused == true, "worker interruption recorded");
            var card = task.ProgressSummary!;
            Check(card.CardHeadline == "已校验 1/2" && card.VerifiedPercent == 50 &&
                card.CardDetails.Contains("待处理 1") && card.CardDetails.Contains("尚未导出") &&
                !card.Retrying, "paused card retains verified progress");
            var rows = task.TextWorkbench!.ReadSince(-1).Rows;
            Check(rows.SequenceEqual(ReadRows(task)) && rows[0].Status == TextRowStatus.Verified &&
                rows[1].Status == TextRowStatus.Pending, "pause clears active row without losing successful checkpoint");
        }
        finally { CommunicatorFactory.Next = null; }
        var resume = new TxtTranslator(task);
        Translate(resume, "OK second");
        resume.MergeData();
        Check(TxtPersister.Load(FileFor(task, GenerateFileType.Merged)).SequenceEqual(new[] { "OK first", "OK second" }), "pause and resume retry only pending row");
    }

    private static void EmptyTasks()
    {
        foreach (var type in new[] { TranslateDataType.Txt, TranslateDataType.KV, TranslateDataType.Tpp })
        {
            var task = TaskFor(type, "empty-" + type, type == TranslateDataType.Tpp ? "out" : "out.txt");
            task.TemplateConfigParams.CleanTemplate = "all-filtered";
            var source = FileFor(task, GenerateFileType.Source);
            TranslatorBase translator;
            switch (type)
            {
                case TranslateDataType.Txt: TxtPersister.Save(["IGNORE"], source); translator = new TxtTranslator(task); break;
                case TranslateDataType.KV: JsonPersister.Save(new Dictionary<string, string> { ["IGNORE"] = "IGNORE" }, source); translator = new KVTranslator(task); break;
                default: CsvPersister.SaveToFolder(source, new() { ["test.csv"] = new() { ["IGNORE"] = "" } }); translator = new TppTranslator(task); break;
            }
            using var mock = new Mock([]);
            RunWorker(translator, mock, 0);
            CheckSummary(task, true, 0, 0, 0);
            Check(task.Progress == 100 && translator.TranslateData.GetProgress() == 100 &&
                task.ProgressSummary!.StatusText == "没有待翻译内容" &&
                task.ProgressSummary.CardHeadline == "没有待翻译内容" &&
                task.ProgressSummary.CardDetails == "已导出" && task.ProgressSummary.VerifiedPercent == 0 &&
                !task.ProgressSummary.HasFailures, "empty input has finite inline state, no requests");
        }
    }

    private static void BatchBoundaries()
    {
        const string prefix = "input:";
        JsonPersister.Save(new[] { ExampleDialogue.System("batch test"), new ExampleDialogue("user", prefix) },
            PublicParams.GetTemplateFilePath("smoke", TemplateType.Prompt, "batch-boundary"));
        foreach (var type in new[] { TranslateDataType.Txt, TranslateDataType.KV, TranslateDataType.Tpp })
        foreach (bool single in new[] { false, true })
        {
            // Deliberately expand the short source markers in the replacement
            // stage, so batching must still use the replaced lengths.
            bool txt = type == TranslateDataType.Txt;
            int half = txt ? 100 : 50;
            string[] source = single ? ["{A}"] : ["{A}", "{B}", "c", "d"];
            string[] input = single ? [new string('A', half * 2)]
                : [new string('A', half), new string('B', half), "c", "d"];
            var task = TaskFor(type, $"batch-{type}-{single}", type == TranslateDataType.Tpp ? "out" : "out.txt");
            task.TemplateConfigParams.PromptTemplate = "batch-boundary";
            task.TemplateConfigParams.HistoryCount = 10;
            task.TemplateConfigParams.TranslatePrams_FirstSingle.MaxTokens = 111;
            task.TemplateConfigParams.TranslatePrams_FirstMult.MaxTokens = 222;
            task.Replaces.Add(new("{A}", input[0]));
            if (!single) task.Replaces.Add(new("{B}", input[1]));
            string path = FileFor(task, GenerateFileType.Source);
            switch (type)
            {
                case TranslateDataType.Txt: TxtPersister.Save(source.ToList(), path); break;
                case TranslateDataType.KV:
                    JsonPersister.Save(source.ToDictionary(x => x), path); break;
                default:
                    CsvPersister.SaveToFolder(path, new() { ["lines.csv"] = source.ToDictionary(x => x, _ => (string?)"") }); break;
            }
            TranslatorBase worker = type switch
            {
                TranslateDataType.Txt => new TxtTranslator(task),
                TranslateDataType.KV => new KVTranslator(task),
                _ => new TppTranslator(task)
            };
            string[] translated = Enumerable.Range(1, source.Length).Select(i => "OK " + i).ToArray();
            // TXT uses >200 and thus includes c in the first batch; the
            // other formats use >=100. Exact threshold-only single rows
            // must still flush using the single request parameters.
            int first = single ? 1 : txt ? 3 : 2;
            string[] expected = single ? [prefix + input[0]] :
                [prefix + (txt ? "" : "\n") + string.Join('\n', input.Take(first)),
                 prefix + (!txt ? "\n" : "") + string.Join('\n', input.Skip(first))];
            string[] replies = single ? translated :
                [string.Join('\n', translated.Take(first)), string.Join('\n', translated.Skip(first))];
            using var handler = new BodyHandler(replies);
            using var api = new OpenAICommunicator("http://127.0.0.1:9999", null, "mock", null, handler);
            RunHttpWorker(worker, api, pauseExpected: false);
            Check(handler.Bodies.Count == expected.Length, type + " exact batch request count");
            for (int i = 0; i < expected.Length; i++)
            {
                var body = handler.Bodies[i];
                Check((string?)body["messages"]!.Last!["content"] == expected[i], type + " exact ordered request and newline");
                bool multi = !single && (i == 0 || !txt);
                Check((int?)body["max_tokens"] == (multi ? 222 : 111), type + " correct single/multi request parameters");
                if (i == 1)
                {
                    var history = ((JArray)body["messages"]!).Where(m => (string?)m["role"] == "assistant").Select(m => (string?)m["content"]);
                    Check(history.SequenceEqual(translated.Take(first)), type + " history retains previous verified rows");
                }
            }
            CheckSummary(task, true, source.Length, 0, 0);
            var saved = ReadRows(task);
            Check(saved.Select(r => r.Original).SequenceEqual(source) &&
                  saved.Select(r => r.Translation).SequenceEqual(translated) &&
                  saved.All(r => r.Status == TextRowStatus.Verified), type + " all rows persisted in order");
            switch (type)
            {
                case TranslateDataType.Txt:
                    Check(TxtPersister.Load(FileFor(task, GenerateFileType.Merged)).SequenceEqual(translated), "TXT exact batch export");
                    break;
                case TranslateDataType.KV:
                    var kv = JsonPersister.Load<Dictionary<string, string>>(FileFor(task, GenerateFileType.Merged));
                    Check(source.Select(x => kv[x]).SequenceEqual(translated), "KV exact batch export");
                    break;
                default:
                    var csv = CsvPersister.LoadMergeDicFromFolder(FileFor(task, GenerateFileType.Merged));
                    Check(source.Select(x => csv["lines.csv||" + x]).SequenceEqual(translated), "CSV exact batch export");
                    break;
            }
        }
        Console.WriteLine("TXT/KV/CSV exact batch boundaries, replacements, history, single/multi HTTP payloads and exports passed.");
    }

    private static void LargeSummary()
    {
        // 10,000 rows. Only 100 result refreshes, no row copies, even when nothing is displayed.
        var cleaned = Enumerable.Range(0, 10000).ToDictionary(x => x, _ => "source");
        var successful = Enumerable.Range(0, 9000).ToDictionary(x => x, _ => "OK");
        var failed = Enumerable.Range(9000, 500).ToDictionary(x => x, _ => "bad");
        failed[1] = "stale duplicate"; failed[55555] = "orphan";
        var first = NonSrtProgress.Capture(cleaned.Count, cleaned.ContainsKey, successful, failed);
        Check(first.Verified == 9000 && first.Failed == 500 && first.Pending == 500, "counts exclude stale/duplicate results");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            Check(NonSrtProgress.Capture(cleaned.Count, cleaned.ContainsKey, successful, failed) == first, "large summary stable");
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(bytes < 100_000, "aggregate refresh avoids row snapshot allocations: " + bytes);
        Console.WriteLine($"10,000-row progress, 100 refreshes allocated {bytes} bytes.");
    }

    private static IReadOnlyList<TextWorkbenchRow> ReadRows(TranslationTask task) =>
        TextWorkbench.ReadSaved(task.DicName, task.FileName, task.TranslateType).ReadSince(-1).Rows;

    private static void CheckRows(TranslationTask task, string okKey, string failedKey, string okSource, string failedSource)
    {
        var live = task.TextWorkbench!.ReadSince(-1).Rows;
        var saved = ReadRows(task);
        Check(live.SequenceEqual(saved) && live.Count == 2, task.TranslateType + " live and saved workbench agree");
        var ok = live.Single(row => row.Key == okKey);
        var bad = live.Single(row => row.Key == failedKey);
        Check(ok.Original == okSource && ok.Status == TextRowStatus.Verified && ok.Translation == "OK first" &&
            bad.Original == failedSource && bad.Status == TextRowStatus.NeedsReview && bad.Translation == "bad final",
            task.TranslateType + " exact stable identities, source and status");
    }

    private static void LargeWorkbench()
    {
        var cleaned = Enumerable.Range(0, 10000).ToDictionary(i => i, i => "row " + i);
        var failed = new Dictionary<int,string> { [100] = "bad", [9800] = "bad" };
        var store = TextWorkbench.FromRows(TranslateDataType.Txt, cleaned, new Dictionary<int,string>(), failed);
        var projection = new TextWorkbenchProjection();
        var first = store.ReadSince(-1);
        projection.Apply(first);
        projection.SetFilter(1);
        var selected = projection.FindVisible("9800");
        Check(projection.Visible.Count == 2 && selected is not null, "failed filter");
        int rebuilds = projection.Rebuilds;
        store.Commit("100", true, "OK");
        var delta = store.ReadSince(first.Version);
        projection.Apply(delta);
        Check(!delta.Reset && delta.Rows.Count == 1 && projection.LastVisited == 1 &&
            projection.Rebuilds == rebuilds && projection.Visible.Count == 1 &&
            ReferenceEquals(selected, projection.FindVisible("9800")), "failed-to-verified incremental filter and stable selection");
        projection.SetFilter(0);
        rebuilds = projection.Rebuilds;
        long cursor = delta.Version;
        for (int i = 0; i < 100; i++)
        {
            store.MarkActive([TextWorkbench.TxtKey(i)], false);
            store.Commit(TextWorkbench.TxtKey(i), true, "OK");
            delta = store.ReadSince(cursor);
            cursor = delta.Version;
            projection.Apply(delta);
            Check(!delta.Reset && projection.LastVisited == 1 && projection.Rebuilds == rebuilds, "10k single-row publication avoids a full projection");
        }
        Check(projection.Visible.Count == 10000, "large all filter preserves rows");
        for (int i = 0; i < 5000; i++) store.Commit("0", true, i.ToString());
        Check(store.ReadSince(cursor).Reset, "bounded journal recovers from slow reader");
        Console.WriteLine("10,000-row workbench: 100 single-row updates visited 100 rows, zero full projection rebuilds; filter transition preserves other selected row.");
    }

    private sealed class Mock(string[] replies) : ICommunicator
    {
        private readonly Queue<string> _replies = new(replies);
        public int Remaining => _replies.Count;
        public Action<int>? BeforeReply { get; set; }
        public Action<string, ExampleDialogue[]>? InspectRequest { get; set; }
        public string Translate(PostDataBase postData, ExampleDialogue[] headers, ExampleDialogue[] histories,
            string inputText, out double speed)
        {
            speed = 1;
            InspectRequest?.Invoke(inputText, histories);
            BeforeReply?.Invoke(_replies.Count);
            Check(_replies.Count > 0, "unexpected extra request");
            return _replies.Dequeue();
        }
        public void Cancel() { }
        public void Dispose() { }
    }
}
