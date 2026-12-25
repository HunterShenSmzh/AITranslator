using AITranslator.Translator.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AITranslator.View.Models
{
    public partial class ViewModel_TaskConfigView : ViewModel_ValidateBase
    {
        [Required(ErrorMessage = "必须选择翻译模板")]
        [ObservableProperty] private Template? templateConfig;
        [ObservableProperty] private ObservableCollection<KeyValueStr> replaces = new();
        [ObservableProperty] private bool structuredSrt;
        public bool CanSetStructuredSrt { get; private set; }

        public RequestStageDraft Single { get; } = new("单句");
        public RequestStageDraft Batch { get; } = new("批量");
        public RequestStageDraft Retry { get; } = new("校验重试");
        public RequestStageDraft[] RequestRows => [Single, Batch, Retry];
        [ObservableProperty] private string historyCount = "";
        [ObservableProperty] private string templateHistoryCount = "—";
        [ObservableProperty] private string templatePreviewNote = "";
        [ObservableProperty] private string extraNote = "";
        private TaskRequestOverrides? _validatedOverrides;

        partial void OnTemplateConfigChanged(Template? value) => RefreshTemplatePreview();

        private void RefreshTemplatePreview()
        {
            ConfigSave_DefaultTemplate? template = null;
            TemplatePreviewNote = "";
            if (TemplateConfig is not null)
            {
                try
                {
                    // Preview must not promote/delete recovery files or edit the template.
                    var path = PublicParams.GetTemplateFilePath(TemplateType.TemplateConfig, TemplateConfig.Name);
                    template = JsonConvert.DeserializeObject<ConfigSave_DefaultTemplate>(File.ReadAllText(path));
                    if (template is null) TemplatePreviewNote = "无法读取模板参数；请检查模板文件。";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                { TemplatePreviewNote = "无法预览模板参数；请检查模板文件。"; }
            }
            Single.Preview(template?.TranslatePrams_FirstSingle);
            Batch.Preview(template?.TranslatePrams_FirstMult);
            Retry.Preview(template?.TranslatePrams_Retry);
            TemplateHistoryCount = RequestStageDraft.Format(template?.HistoryCount, "—");
        }

        public void ResetRequestOverrides()
        {
            Single.Read(null);
            Batch.Read(null);
            Retry.Read(null);
            HistoryCount = "";
            ClearError();
            RefreshTemplatePreview();
        }

        public override bool ValidateError()
        {
            ICollection<ValidationResult> results = new List<ValidationResult>();
            Validator.TryValidateObject(this, new ValidationContext(this), results, true);

            HashSet<string> keys = new();
            foreach (var replace in Replaces)
            {
                if (string.IsNullOrWhiteSpace(replace.Key))
                { results.Add(new ValidationResult("存在空被替换字")); break; }
                if (!keys.Add(replace.Key))
                { results.Add(new ValidationResult("存在重复的被替换字")); break; }
            }

            if (!Single.TryBuild(out var single, out var singleError)) results.Add(new(singleError));
            if (!Batch.TryBuild(out var batch, out var batchError)) results.Add(new(batchError));
            if (!Retry.TryBuild(out var retry, out var retryError)) results.Add(new(retryError));

            int? history = null;
            if (!string.IsNullOrWhiteSpace(HistoryCount))
            {
                if (int.TryParse(HistoryCount, NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) && h is >= 0 and <= 50)
                    history = h;
                else results.Add(new("历史轮数应为 0–50"));
            }
            Error = results.Count != 0;
            ErrorMessage = string.Join("\r\n", results.Select(s => s.ErrorMessage));
            _validatedOverrides = Error || (single is null && batch is null && retry is null && history is null)
                ? null : new(single, batch, retry, history);
            return !Error;
        }

        public void CopyTo(TranslationTask task)
        {
            // Commit only a valid draft. Copy mutable entries in both directions.
            if (!ValidateError()) return;
            task.Replaces.Clear();
            foreach (var replace in Replaces)
                task.Replaces.Add(replace.ToStruct().ToClass());
            task.TemplateConfig = TemplateConfig;
            if (CanSetStructuredSrt) task.StructuredSrt = StructuredSrt;
            task.RequestOverrides = _validatedOverrides;
        }

        public static ViewModel_TaskConfigView Create(TranslationTask task)
        {
            var vm = new ViewModel_TaskConfigView();
            foreach (var replace in task.Replaces)
                vm.Replaces.Add(replace.ToStruct().ToClass());
            vm.TemplateConfig = task.TemplateConfig;
            vm.CanSetStructuredSrt = task.PreserveSrtIds;
            vm.StructuredSrt = task.StructuredSrt;
            var values = task.RequestOverrides;
            vm.Single.Read(values?.Single);
            vm.Batch.Read(values?.Batch);
            vm.Retry.Read(values?.Retry);
            vm.HistoryCount = RequestStageDraft.Format(values?.HistoryCount);
            return vm;
        }
    }
}
