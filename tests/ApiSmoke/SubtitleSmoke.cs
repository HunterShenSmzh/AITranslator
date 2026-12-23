using System.Net;
using AITranslator.Translator.Communicator;
using AITranslator.Translator.Models;
using AITranslator.Translator.Persistent;
using AITranslator.Translator.PostData;
using AITranslator.Translator.TranslateData;
using AITranslator.Translator.Translation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class SubtitleSmoke
{
    private const string Fixture = """
        7
        00:00:01,000 --> 00:00:03,000
        駅はどこですか？
        北口です。

        19
        00:00:04,250 --> 00:00:06,000
        橋を渡ってください。

        """;

    private static string Request(ICommunicator api, int id, string[] lines) => api.Translate(
        new PostDataBase { StructuredFormat = StructuredSubtitle.Format(), max_tokens = 150,
            temperature = 0, top_p = 1, stop = ["\n\n"] },
        [ExampleDialogue.System("Translate Japanese into Simplified Chinese.\n\n" + StructuredSubtitle.Instruction)],
        [], StructuredSubtitle.Input(id, lines), out _);

    internal static void Run()
    {
        Check(DecodeBad("""{"cue_id":7,"lines":[{"line":2,"text":"乙"},{"line":1,"text":"甲"}]}"""), "out-of-order lines rejected");
        Check(DecodeBad("""{"cue_id":7,"lines":[{"line":1,"text":"甲"},{"line":1,"text":"乙"}]}"""), "duplicate line rejected");
        Check(DecodeBad("""{"cue_id":7,"cue_id":7,"lines":[{"line":1,"text":"甲"},{"line":2,"text":"乙"}]}"""), "duplicate keys rejected");
        Check(DecodeBad("""{"cue_id":7,"lines":[{"line":1,"text":"甲\n乙"},{"line":2,"text":"乙"}]}"""), "embedded newline rejected");
        Check(DecodeBad("""{"cue_id":7,"lines":[{"line":1,"text":"甲"}]}"""), "line count rejected");
        var legacyPayload = JObject.Parse(OpenAIConnection.BuildPayload(new PostDataBase(), JObject.Parse("""{"response_format":{"type":"json_object"}}""")));
        Check((string?)legacyPayload["response_format"]?["type"] == "json_object", "legacy extras unchanged");
        var oldConfig = JsonConvert.DeserializeObject<ConfigSave_Translate>("{}")!;
        Check(!oldConfig.PreserveSrtIds && !oldConfig.StructuredSrt, "old saved tasks default to legacy");
        WorkbenchSnapshots();
        RunScenario(false);
        RunScenario(true);
        Console.WriteLine("SRT import, actual cleanup, request schema, retries, checkpoint reload and export passed.");
    }

    private static void WorkbenchSnapshots()
    {
        using var fixture = new SubtitleFixture();
        var data = fixture.Data;
        var source = data.Dic_Source!;
        source[31] = new SrtData(["00:00:09,000 --> 00:00:10,000", "filtered"]);
        var good = data.Dic_Successful!;
        var bad = data.Dic_Failed!;
        var cleaned = data.Dic_Cleaned!;
        var first = source[7].Clone(); first.Text = "车站在哪？\n北口。"; good[7] = first;
        var fallback = source[19].Clone(); bad[19] = fallback;
        SrtWorkbenchSnapshot Capture(int? current = null, bool retry = false, bool exported = false) =>
            SrtWorkbenchSnapshot.Capture(source, cleaned, good, bad, true, exported, current, retry);

        var failed = Capture();
        Check(failed.SourceCount == 3 && failed.EligibleCount == 2 && failed.FilteredCount == 1 &&
            failed.VerifiedCount == 1 && failed.FailedCount == 1 && failed.PendingCount == 0, "separate workbench counts");
        Check(failed.ProcessedPercent == 100 && failed.VerifiedPercent == 50 && !failed.Exported, "processed is not verified/exported");
        Check(failed.Rows.Single(r => r.Id == 31).Status == SrtCueStatus.Filtered, "filtered cue visible");
        Check(failed.Rows.Single(r => r.Id == 19).Status == SrtCueStatus.NeedsReview, "fallback not verified");
        var queuedRetry = failed.ForRetry();
        Check(queuedRetry.VerifiedCount == 1 && queuedRetry.FailedCount == 0 && queuedRetry.PendingCount == 1 &&
            queuedRetry.Rows.Single(r => r.Id == 19).Translation == "", "manual retry clears stale failed result while queued");
        data.ClearFailedData();
        var retrying = Capture(19, true);
        Check(retrying.PendingCount == 1 && retrying.FailedCount == 0 && retrying.VerifiedCount == 1 &&
            retrying.Rows.Single(r => r.Id == 19).Status == SrtCueStatus.Retrying, "retry clears stale failure before response");
        Check(retrying.WithoutActive().Rows.Single(r => r.Id == 19).Status == SrtCueStatus.Pending, "pause resets active cue");
        Check(failed.FailedCount == 1 && failed.Rows.Single(r => r.Id == 19).Status == SrtCueStatus.NeedsReview, "old snapshot immutable");
        var second = source[19].Clone(); second.Text = "请过桥。"; good[19] = second;
        var success = Capture();
        Check(success.VerifiedCount == 2 && success.VerifiedPercent == 100 && !success.Exported, "success distinct from export");
        Check(Capture(exported: true).Exported, "export indicator explicit");
        second.Text = "new text";
        Check(success.Rows.Single(r => r.Id == 19).Translation == "请过桥。", "no mutable cue in snapshot");
        good.Clear(); bad.Clear(); cleaned.Clear();
        var empty = Capture();
        Check(empty.FilteredCount == 3 && empty.EligibleCount == 0 && empty.ProcessedPercent == 100 &&
            empty.VerifiedPercent == 0 && data.GetProgress() == 100, "all-filtered denominator is finite");
        var legacySource = new Dictionary<int, SrtData> { [1] = source[7], [2] = source[19] };
        var legacyCleaned = new Dictionary<int, SrtData> { [1] = source[19] };
        var legacyResult = new Dictionary<int, SrtData> { [1] = new SrtData([source[19].Time, "请过桥。"]) };
        var legacy = SrtWorkbenchSnapshot.Capture(legacySource, legacyCleaned, legacyResult, bad, false);
        Check(legacy.Rows.Count == 1 && legacy.Rows[0].Original == source[19].Text && legacy.FilteredCount == 1,
            "legacy reindexed cue never joined to original ID");
        Console.WriteLine("SRT workbench count, immutable snapshots, retry transitions, legacy mapping passed.");
    }

    private static bool DecodeBad(string json)
    {
        try { StructuredSubtitle.Decode(json, 7, 2); return false; }
        catch (InvalidSubtitleReplyException) { return true; }
    }

    private static void RunScenario(bool failed)
    {
        using var fixture = new SubtitleFixture();
        int calls = 0;
        using var api = new OpenAICommunicator("http://127.0.0.1:9999", null, "fake",
            """{"response_format":{"type":"json_object"},"stop":["bad"]}""",
            new FakeHttp(async (req, ct) =>
            {
                calls++;
                var body = JObject.Parse(await req.Content!.ReadAsStringAsync(ct));
                Check((string?)body["response_format"]?["type"] == "json_schema"
                    && (bool?)body["response_format"]?["json_schema"]?["strict"] == true
                    && body["stop"] == null, "effective payload has schema, not legacy stop or extras");
                var input = JObject.Parse((string)body["messages"]!.Last!["content"]!);
                int id = (int)input["cue_id"]!;
                Check(id == (calls <= 2 ? 7 : 19), "outgoing stable cue id");
                Check(((JArray)input["lines"]!).Count == (id == 7 ? 2 : 1), "outgoing source line count");
                // First response is valid JSON but truncated; force a retry before acceptance.
                string answer = id == 7
                    ? """{"cue_id":7,"lines":[{"line":1,"text":"车站在哪里？"},{"line":2,"text":"在北口。"}]}"""
                    : failed ? """{"cue_id":99,"lines":[{"line":1,"text":"DO NOT EXPORT"}]}"""
                    : """{"cue_id":19,"lines":[{"line":1,"text":"请过桥。"}]}""";
                var reply = new JObject { ["choices"] = new JArray(new JObject {
                    ["finish_reason"] = calls == 1 ? "length" : "stop", ["message"] = new JObject { ["content"] = answer }
                }) };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply.ToString(Formatting.None)) };
            }), _ => { });
        fixture.Process(api, firstOnly: true);
        fixture.Reload();
        Check(fixture.Data.Dic_Successful!.ContainsKey(7), "successful checkpoint reloaded");
        fixture.Process(api);
        fixture.Reload();
        Check(calls == (failed ? 4 : 3), "bounded retries including after reload");
        Check(fixture.Data.Dic_Successful!.ContainsKey(19) != failed && fixture.Data.Dic_Failed!.ContainsKey(19) == failed, "failure not success");
        if (failed)
            Check(fixture.Data.Dic_Failed![19].Text == "橋を渡ってください。", "failed file stores original, not invalid JSON");
        var beforeExport = SrtWorkbenchSnapshot.ReadSaved("job", "translated.srt", true, false);
        Check(beforeExport.VerifiedCount == (failed ? 1 : 2) && beforeExport.FailedCount == (failed ? 1 : 0)
            && !beforeExport.Exported, "preview counts reflect actual saved files");
        var successfulFile = PublicParams.GetFileName("job", "translated.srt", TranslateDataType.Srt, GenerateFileType.Successful);
        var backup = Path.Combine(Path.GetDirectoryName(successfulFile)!, Path.GetFileNameWithoutExtension(successfulFile) + "_bak.srt");
        File.WriteAllText(backup, "not a subtitle");
        SrtWorkbenchSnapshot.ReadSaved("job", "translated.srt", true, false);
        Check(File.ReadAllText(backup) == "not a subtitle", "preview does not invoke destructive backup recovery");
        File.Delete(backup);
        var final = fixture.Export();
        Check(SrtWorkbenchSnapshot.ReadSaved("job", "translated.srt", true, true).Exported, "saved export flag confirmed independently");
        Check(final[7].Text == "车站在哪里？\n在北口。" && final[19].Text == (failed ? "橋を渡ってください。" : "请过桥。"), "merged edited text/repair placeholder");
        if (failed)
        {
            // Simulate an inactive workbench opened after restart, then a queued manual retry.
            // The task publishes ForRetry from the saved checkpoint and deletes only the failed file.
            var queued = SrtWorkbenchSnapshot.ReadSaved("job", "translated.srt", true, false).ForRetry();
            File.Delete(PublicParams.GetFileName("job", "translated.srt", TranslateDataType.Srt, GenerateFileType.Failed));
            var reopened = SrtWorkbenchSnapshot.ReadSaved("job", "translated.srt", true, false);
            Check(queued.Rows.SequenceEqual(reopened.Rows) && queued.VerifiedCount == 1 &&
                queued.PendingCount == 1 && queued.FailedCount == 0 && queued.Rows.Single(r => r.Id == 19).Translation == "",
                "saved manual retry and reopened view agree while queued");
        }
    }

    internal static async Task RunLive(string executable, string modelPath)
    {
        using var fixture = new SubtitleFixture();
        using var server = new ManagedLlamaServer();
        await server.LoadAsync(executable, modelPath, 0, 2048, CancellationToken.None);
        using var api = server.Connect();
        fixture.Process(api);
        fixture.Reload();
        Check(fixture.Data.Dic_Failed!.Count == 0, "no failed live cues");
        var final = fixture.Export();
        Check(final[7].Text.Split('\n').Length == 2 && final[19].Text.Split('\n').Length == 1, "real export preserves line boundaries");
        Console.WriteLine($"LLAMA SRT 7: {final[7].Text}");
        Console.WriteLine($"LLAMA SRT 19: {final[19].Text}");
    }

    private sealed class SubtitleFixture : IDisposable
    {
        private readonly string cwd = Directory.GetCurrentDirectory();
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("ait-srt-");
        internal SrtTranslateData Data { get; private set; }
        internal SubtitleFixture()
        {
            Directory.SetCurrentDirectory(root.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath(GenerateFileType.Source))!);
            File.WriteAllText("input.srt", Fixture);
            File.WriteAllText("clean.csx", "return Strs;");
            SrtPersister.Save(SrtPersister.Load("input.srt"), FilePath(GenerateFileType.Source));
            File.WriteAllText(FilePath(GenerateFileType.Config), JsonConvert.SerializeObject(new ConfigSave_Translate {
                TranslateType = TranslateDataType.Srt, PreserveSrtIds = true, StructuredSrt = true
            }));
            var mode = JsonConvert.DeserializeObject<ConfigSave_Translate>(File.ReadAllText(FilePath(GenerateFileType.Config)))!;
            SrtTranslateData.Clear("job", "clean.csx", default, mode.PreserveSrtIds);
            Data = new SrtTranslateData("job", "translated.srt");
            Check(Data.Dic_Cleaned!.Keys.SequenceEqual([7,19]), "cleaned IDs survive persisted mode");
        }

        private static string FilePath(GenerateFileType kind) =>
            PublicParams.GetFileName("job", "translated.srt", TranslateDataType.Srt, kind);

        internal void Process(ICommunicator api, bool firstOnly = false)
        {
            Data.GetUntranslatedData();
            foreach (var (id, original) in Data.Dic_NotTranslated)
            {
                var lines = StructuredSubtitle.Split(original.Text);
                var result = StructuredSubtitle.Translate(id, lines, original.Text, _ => Request(api, id, lines),
                    result => result == original.Text ? "文本未翻译" : null, _ => { });
                var cue = original.Clone();
                cue.Text = result.Text;
                var target = result.Success ? Data.Dic_Successful! : Data.Dic_Failed!;
                target.Add(id, cue);
                SrtPersister.Save(target, FilePath(result.Success ? GenerateFileType.Successful : GenerateFileType.Failed));
                if (firstOnly) break;
            }
        }

        internal void Reload()
        {
            var mode = JsonConvert.DeserializeObject<ConfigSave_Translate>(File.ReadAllText(FilePath(GenerateFileType.Config)))!;
            Check(mode.PreserveSrtIds && mode.StructuredSrt, "saved task mode survived reload");
            Data = new SrtTranslateData("job", "translated.srt");
        }

        internal Dictionary<int,SrtData> Export()
        {
            SrtPersister.Save(StructuredSubtitle.Merge(Data.Dic_Source!, Data.Dic_Successful!, Data.Dic_Failed!), FilePath(GenerateFileType.Merged));
            var final = SrtPersister.Load(FilePath(GenerateFileType.Merged));
            Check(final.Keys.SequenceEqual([7,19]), "export preserves IDs and order");
            Check(final.All(pair => pair.Value.Time == Data.Dic_Source![pair.Key].Time), "preserved timestamps");
            return final;
        }

        public void Dispose()
        {
            Directory.SetCurrentDirectory(cwd);
            root.Delete(true);
        }
    }

    private static void Check(bool ok, string test)
    {
        if (!ok) throw new Exception("Failed: "+test);
    }
}
