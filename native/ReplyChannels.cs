namespace HereSprint;

// Some GGUF chat templates emit a leading think block in the content stream.
// Once visible prose starts, pass it through unchanged, including literal tags in examples.
internal sealed class ReplyChannels(Action<string> answer, Action<string> reasoning)
{
    private const string Open = "<think>";
    private const string Close = "</think>";
    private string _pending = "";
    private bool _inReasoning;
    private bool _inAnswer;

    public void Reasoning(string text) => reasoning(text);

    public void Content(string text)
    {
        if (_inAnswer) { answer(text); return; }
        _pending += text;
        if (!_inReasoning)
        {
            var start = _pending.TrimStart();
            if (Open.StartsWith(start, StringComparison.Ordinal) && start.Length < Open.Length && _pending.Length < 128) return;
            if (!start.StartsWith(Open, StringComparison.Ordinal))
            {
                Finish();
                _inAnswer = true;
                return;
            }
            _inReasoning = true;
            _pending = start[Open.Length..];
        }

        int close = _pending.IndexOf(Close, StringComparison.Ordinal);
        if (close >= 0)
        {
            if (close > 0) reasoning(_pending[..close]);
            _pending = _pending[(close + Close.Length)..];
            _inReasoning = false;
            _inAnswer = true;
            Finish();
            return;
        }
        int ready = _pending.Length - Close.Length + 1;
        if (ready <= 0) return;
        if (char.IsLowSurrogate(_pending[ready])) ready--;
        if (ready > 0) reasoning(_pending[..ready]);
        _pending = _pending[ready..];
    }

    public void Finish()
    {
        if (_pending.Length == 0) return;
        if (_inReasoning) reasoning(_pending);
        else if (_inAnswer || !Open.StartsWith(_pending.TrimStart(), StringComparison.Ordinal)) answer(_pending);
        _pending = "";
    }
}
