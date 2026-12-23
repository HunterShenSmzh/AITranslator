using AITranslator.Translator.Communicator;
using AITranslator.Translator.Models;
using AITranslator.Translator.Persistent;
using AITranslator.Translator.PostData;
using AITranslator.Translator.TranslateData;
using AITranslator.Translator.Translation;
using AITranslator.View.Models;
using System.Text;

internal static class TranslationRecoverySmoke
{
    private static void Check(bool value, string what)
    {
        if (!value) throw new Exception("Translation recovery: " + what);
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
            Kv();
            Txt();
            AutomaticRetry();
            EmptyTasks();
            LargeSummary();
            Console.WriteLine("CSV/KV/TXT actual translator retry, checkpoint and export passed.");
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
            Directory.Delete(root, true);
        }
    }

    private static TranslationTask TaskFor(TranslateDataType type, string folder, string fileName)
    {
        Directory.CreateDirectory(PublicParams.GetDicName(folder));
        var config = new ConfigSave_DefaultTemplate
        {
            TemplateDic = "smoke", PromptTemplate = "test", VerificationTemplate = "test",
            ReplaceTemplate = "test", CleanTemplate = "test", HistoryCount = 10
        };
        config.VerifyData();
        return new TranslationTask { DicName = folder, FileName = fileName, TranslateType = type, TemplateConfigParams = config };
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
        const string text = "駅";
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
        Check(retry._history.First().content!.EndsWith("駅") && !retry._history.First().content!.Contains(".csv"), "CSV resume history uses source text, not file identity");
        Translate(retry, "OK second");
        retry.MergeData();
        var final = CsvPersister.LoadMergeDicFromFolder(FileFor(task, GenerateFileType.Merged));
        Check(final[keys[0]] == "OK first" && final[keys[1]] == "OK second", "CSV retry preserves verified text and exports both files");
        CheckSummary(task, true, 2, 0, 0);
    }

    private static void Kv()
    {
        var task = TaskFor(TranslateDataType.KV, "kv", "out.json");
        var raw = new Dictionary<string, string> { ["駅"] = "駅", ["橋"] = "橋" };
        JsonPersister.Save(raw, FileFor(task, GenerateFileType.Source));
        KVTranslateData.Clear(task.DicName, PublicParams.GetTemplateFilePath("smoke", TemplateType.Clean, "test"), default);
        var translator = new KVTranslator(task);
        Translate(translator, "bad first\nbad second", "OK first", "bad final");
        var saved = new KVTranslateData(task.DicName, task.FileName);
        Check(saved.Dic_Successful!.Count == 1 && saved.Dic_Successful["駅"] == "OK first", "KV corrected retry preserved");
        Check(saved.Dic_Failed!.Count == 1 && saved.Dic_Failed["橋"] == "bad final", "KV rejected retry preserved as failed only");
        Check(translator._history.Where(x => x.role == "assistant").Select(x => x.content).SequenceEqual(new[] { "OK first" }), "KV rejected replies not in history");
        CheckSummary(task, false, 1, 1, 0);
        translator.MergeData();
        CheckSummary(task, true, 1, 1, 0);
        var merged = JsonPersister.Load<Dictionary<string, string>>(FileFor(task, GenerateFileType.Merged));
        Check(merged["駅"] == "OK first" && merged["橋"] == "bad final", "KV explicit export");
        saved.ClearFailedData();
        JsonPersister.Save(saved.Dic_Failed, FileFor(task, GenerateFileType.Failed));
        var retry = new KVTranslator(task);
        Translate(retry, "OK second");
        retry.MergeData();
        merged = JsonPersister.Load<Dictionary<string, string>>(FileFor(task, GenerateFileType.Merged));
        Check(merged["駅"] == "OK first" && merged["橋"] == "OK second", "KV retry preserves earlier validated entry");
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
            }
        };
        RunWorker(new KVTranslator(task), mock, 1);
        CheckSummary(task, true, 2, 0, 0);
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
                task.ProgressSummary!.StatusText == "没有待翻译内容", "empty input has finite inline state, no requests");
        }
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

    private sealed class Mock(string[] replies) : ICommunicator
    {
        private readonly Queue<string> _replies = new(replies);
        public int Remaining => _replies.Count;
        public Action<int>? BeforeReply { get; set; }
        public string Translate(PostDataBase postData, ExampleDialogue[] headers, ExampleDialogue[] histories,
            string inputText, out double speed)
        {
            speed = 1;
            BeforeReply?.Invoke(_replies.Count);
            Check(_replies.Count > 0, "unexpected extra request");
            return _replies.Dequeue();
        }
        public void Cancel() { }
        public void Dispose() { }
    }
}
