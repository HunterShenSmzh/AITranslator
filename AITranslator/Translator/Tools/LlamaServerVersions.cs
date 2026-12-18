using System.IO;
using System.Text.Json;

namespace AITranslator.Translator.Tools;

internal sealed record LlamaServerVersion(Guid Id, string Name, string Executable)
{
    public string Label => $"{Name}  |  {Executable}";
}

// Only records paths. Importing and selecting a version never runs it or changes the legacy loader.
internal sealed class LlamaServerVersions(string statePath)
{
    public sealed record State(LlamaServerVersion[] Versions, Guid? Selected, Guid? Previous);

    public State Read()
    {
        try
        {
            using var stream = File.OpenRead(statePath);
            var state = JsonSerializer.Deserialize<State>(stream);
            if (state?.Versions == null || state.Versions.Any(v => v == null
                || v.Id == Guid.Empty || string.IsNullOrWhiteSpace(v.Name)
                || string.IsNullOrWhiteSpace(v.Executable))
                || state.Versions.Select(v => v.Id).Distinct().Count() != state.Versions.Length
                || (state.Selected is Guid current && !state.Versions.Any(v => v.Id == current))
                || (state.Previous is Guid previous && !state.Versions.Any(v => v.Id == previous)))
                throw new InvalidDataException("版本记录无效，未覆盖原文件。");
            return state;
        }
        catch (FileNotFoundException) { return new([], null, null); }
        catch (DirectoryNotFoundException) { return new([], null, null); }
        catch (JsonException ex) { throw new InvalidDataException("版本记录无法读取，未覆盖原文件。", ex); }
    }

    public LlamaServerVersion Import(string executable, string name)
    {
        var path = ValidateExecutable(executable);
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("请为这个版本填写名称。", nameof(name));
        var state = Read();
        var existing = state.Versions.FirstOrDefault(v =>
            StringComparer.OrdinalIgnoreCase.Equals(v.Executable, path));
        if (existing != null) return existing;
        var version = new LlamaServerVersion(Guid.NewGuid(), name.Trim(), path);
        Save(state with { Versions = [.. state.Versions, version] });
        return version;
    }

    public void Select(Guid id)
    {
        var state = Read();
        var version = state.Versions.SingleOrDefault(v => v.Id == id)
            ?? throw new InvalidDataException("找不到该版本。");
        ValidateExecutable(version.Executable);
        if (state.Selected != id)
            Save(state with { Selected = id, Previous = state.Selected });
    }

    public void Rollback()
    {
        var state = Read();
        if (state.Previous is not Guid id)
            throw new InvalidOperationException("还没有可回退的版本。");
        Select(id);
    }

    public static string ValidateExecutable(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("请选择 llama-server.exe 的完整路径。");
        path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetFileName(path), "llama-server.exe", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(path))
            throw new FileNotFoundException("找不到 llama-server.exe，请检查所选版本的解压目录。", path);
        return path;
    }

    private void Save(State state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        var temporary = statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, state);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, statePath, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
