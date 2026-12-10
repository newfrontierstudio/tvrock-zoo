using System.Text;
using System.Text.Json;

namespace ZooStorage;

internal sealed class DurableJsonRecoveryException(string path)
    : IOException($"JSONを復旧できません。本体とバックアップを保全しました: {path}");

internal static class DurableJson
{
    static readonly object Gate = new();

    internal static string Read(string path) =>
        ReadOptional(path) ?? throw new FileNotFoundException("JSONファイルがありません。", path);

    internal static string? ReadOptional(string path, Func<string, bool>? validate = null)
    {
        lock (Gate)
        {
            string? body = ReadIfPresent(path);
            if (body != null && Valid(body, validate)) return body;

            string? backup = ReadIfPresent(path + ".bak");
            if (body == null && backup == null) return null;
            if (backup == null || !Valid(backup, validate)) throw new DurableJsonRecoveryException(path);

            Publish(path, backup, body != null, null);
            return backup;
        }
    }

    internal static void Write(string path, string text, Func<string, bool>? validate = null)
    {
        if (!Valid(text, validate)) throw new JsonException("有効なJSONを保存してください。");
        lock (Gate)
        {
            string? current = ReadOptional(path, validate);
            Publish(path, text, current != null, current != null ? path + ".bak" : null);
        }
    }

    static string? ReadIfPresent(string path)
    {
        try { return File.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    static bool Valid(string text, Func<string, bool>? validate)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind != JsonValueKind.Null && (validate?.Invoke(text) ?? true);
        }
        catch (JsonException) { return false; }
    }

    static void Publish(string path, string text, bool replace, string? backup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
        {
            stream.Write(Encoding.UTF8.GetBytes(text));
            stream.Flush(true);
        }

        if (replace) File.Replace(temp, path, backup);
        else File.Move(temp, path);
    }
}
