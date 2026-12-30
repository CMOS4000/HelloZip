using System.Text;

namespace HelloZip.Core.Worker;

/// <summary>
/// Thread-safe bounded rolling tail buffer for worker stderr output. Always preserves the most
/// recent <c>Capacity</c> characters so crash diagnostics at process exit are never truncated
/// away by earlier noisy output.
/// </summary>
internal sealed class WorkerStderrBuffer
{
    private readonly int _capacity;
    private readonly object _sync = new();
    private readonly StringBuilder _buffer;

    public WorkerStderrBuffer(int capacity = 4096)
    {
        _capacity = Math.Max(64, capacity);
        _buffer = new StringBuilder(Math.Min(_capacity, 1024));
    }

    public void Append(char[] chars, int startIndex, int count)
    {
        if (count <= 0)
            return;
        lock (_sync)
        {
            if (count >= _capacity)
            {
                _buffer.Clear();
                _buffer.Append(chars, startIndex + (count - _capacity), _capacity);
                return;
            }
            _buffer.Append(chars, startIndex, count);
            if (_buffer.Length > _capacity)
                _buffer.Remove(0, _buffer.Length - _capacity);
        }
    }

    public override string ToString()
    {
        lock (_sync)
            return _buffer.ToString();
    }
}
