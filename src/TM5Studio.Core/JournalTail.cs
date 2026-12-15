using System.Text;

namespace Studio;

// TM5 0.13.1 writes UTF-8. Commit only complete lines until the writer exits.
public sealed class JournalTail
{
    const int DisplayLimit = 16384;
    const int BatchSize = 65536;
    readonly byte[] buffer = new byte[BatchSize];
    readonly Decoder decoder = Encoding.UTF8.GetDecoder();
    readonly char[] chars = new char[Encoding.UTF8.GetMaxCharCount(BatchSize)];
    readonly byte[] boundary = new byte[64];
    DateTime created;
    long offset;
    int boundarySize;
    string pending = "";
    Result known = Result.Waiting;
    public event Action? Reset;
    public event Action<string>? Lines;
    public string Display { get; private set; } = "";

    public bool Update(string path, bool ended)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var stamp = File.GetCreationTimeUtc(file.SafeFileHandle);
        var length = file.Length;
        bool reset = stamp != created || length < offset || !MatchesBoundary(file);
        if (reset)
        {
            Reset?.Invoke();
            created = stamp;
            decoder.Reset();
            known = Result.Waiting;
            Display = pending = "";
            offset = boundarySize = 0;
        }
        file.Position = offset;
        do
        {
            int count = (int)Math.Min(length - offset, BatchSize);
            if (count == 0 && !ended) break;
            file.ReadExactly(buffer, 0, count);
            int size = decoder.GetChars(buffer, 0, count, chars, 0, ended && offset + count == length);
            string text = new(chars, 0, size);
            if (offset == 0 || Display.Length == 0) text = text.TrimStart('\uFEFF');
            offset += count;
            int keep = Math.Min(boundarySize, Math.Max(0, boundary.Length - count));
            boundary.AsSpan(boundarySize - keep, keep).CopyTo(boundary);
            int added = Math.Min(count, boundary.Length);
            buffer.AsSpan(count - added, added).CopyTo(boundary.AsSpan(keep));
            boundarySize = keep + added;
            if (text.Length != 0)
            {
                Display = Tail(Display + text);
                reset = true;
            }
            var block = pending + text;
            int split = ended && offset == length ? block.Length : block.LastIndexOf('\n') + 1;
            if (split > 0)
            {
                var lines = block[..split];
                Merge(Journal.Read(lines, false));
                Lines?.Invoke(lines);
            }
            pending = block[split..];
            if (pending.Length > DisplayLimit)
            {
                Merge(Journal.Read(pending, false) switch
                {
                    Result.Fault => Result.Fault,
                    Result.Errors => Result.Errors,
                    _ => Result.Waiting
                });
                pending = Tail(pending);
            }
        } while (ended && offset < length);
        return reset;
    }

    bool MatchesBoundary(FileStream file)
    {
        if (boundarySize == 0) return true;
        file.Position = offset - boundarySize;
        file.ReadExactly(buffer, 0, boundarySize);
        return buffer.AsSpan(0, boundarySize).SequenceEqual(boundary.AsSpan(0, boundarySize));
    }

    static string Tail(string value) => value.Length > DisplayLimit ? value[^DisplayLimit..] : value;

    static int Priority(Result result) => result switch
    {
        Result.Fault => 6, Result.Errors => 5, Result.Stopped => 4,
        Result.Passed => 3, Result.Completed => 2, Result.Running => 1, _ => 0
    };

    void Merge(Result next)
    {
        if (Priority(next) > Priority(known)) known = next;
    }

    public Result Outcome(bool ended, bool stopped, bool crash)
    {
        if (crash) return Result.Fault;
        if (known is Result.Errors or Result.Fault) return known;
        if (stopped) return Result.Stopped;
        if (ended && known is Result.Waiting or Result.Running) return Result.Unknown;
        return known;
    }
}
