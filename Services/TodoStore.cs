using System.IO;

namespace TopBar.Services;

internal sealed record TodoItem(string Text, bool Done = false);

/// <summary>The existing 0|text / 1|text file is also readable by older versions.</summary>
internal sealed class TodoStore
{
    private readonly string _path;
    private List<TodoItem> _items = [];
    private string? _loadedText;
    public IReadOnlyList<TodoItem> Items => _items;
    public string? Error { get; private set; }
    public event Action? Changed;

    public TodoStore(string? path = null)
    {
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LiquidGlass", "todo.txt");
        try
        {
            if (!File.Exists(_path)) return;
            _loadedText = File.ReadAllText(_path);
            using var reader = new StringReader(_loadedText);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                if (line.Length < 2 || line[1] != '|' || line[0] is not ('1' or '0'))
                    throw new InvalidDataException();
                _items.Add(new TodoItem(line[2..], line[0] == '1'));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error = "待办文件读取失败，已暂停写入。请检查 todo.txt 后重启澄。";
        }
    }

    public void SaveItem(TodoItem? original, string text)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        if (text.Length == 0) throw new ArgumentException("请填写待办内容。");
        var next = new List<TodoItem>(_items);
        if (original == null) next.Add(new TodoItem(text));
        else next[IndexOf(original)] = original with { Text = text };
        Commit(next);
    }

    public void Toggle(TodoItem item)
    {
        var next = new List<TodoItem>(_items);
        next[IndexOf(item)] = item with { Done = !item.Done };
        Commit(next);
    }

    public void Delete(TodoItem item)
    {
        var next = new List<TodoItem>(_items);
        next.RemoveAt(IndexOf(item));
        Commit(next);
    }

    // Identical titles are valid. Never apply an old editor to a different row.
    private int IndexOf(TodoItem item)
    {
        int i = _items.FindIndex(t => ReferenceEquals(t, item));
        if (i < 0) throw new InvalidOperationException("这条待办已更改，请关闭后重新打开。");
        return i;
    }

    private void Commit(List<TodoItem> next)
    {
        if (Error != null) throw new InvalidOperationException(Error);
        string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string? current = File.Exists(_path) ? File.ReadAllText(_path) : null;
            if (current != _loadedText) throw new InvalidOperationException("待办文件已在其他地方更改，请重启澄后再编辑。");
            string content = string.Concat(next.Select(item => (item.Done ? "1|" : "0|") + item.Text + Environment.NewLine));
            File.WriteAllText(temp, content);
            File.Move(temp, _path, overwrite: true);
            _loadedText = content;
            _items = next;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("保存失败，请检查文件权限或磁盘空间后重试。", ex);
        }
        finally
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Changed?.Invoke();
    }
}
