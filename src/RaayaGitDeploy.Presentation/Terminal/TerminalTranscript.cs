using System.Text;

namespace RaayaGitDeploy.Presentation.Terminal;

/// <summary>
/// Bounded readable transcript for the current text surface. This is intentionally not a
/// full VT screen emulator: SGR/OSC are consumed, basic carriage return/backspace and erase
/// line are applied, while alternate-screen applications and cursor-addressed layouts need
/// a dedicated terminal renderer.
/// </summary>
internal sealed class TerminalTranscript(int capacity)
{
    private readonly StringBuilder _text = new();
    private readonly StringBuilder _sequence = new();
    private int _lineStart;
    private int _cursor;
    private int _state; // 0=text, 1=ESC, 2=CSI, 3=OSC/string, 4=string ESC

    public string Text => _text.ToString();
    public string? CurrentLineAtEnd => _state == 0 && _cursor == _text.Length
        ? _text.ToString(_lineStart, _text.Length - _lineStart) : null;

    public void Append(string chunk)
    {
        foreach (var ch in chunk)
        {
            if (_state == 1)
            {
                _state = ch switch { '[' => 2, ']' or 'P' or '^' or '_' => 3, _ => 0 };
                _sequence.Clear();
                continue;
            }
            if (_state == 2)
            {
                if (ch is >= '@' and <= '~')
                {
                    if (ch == 'K')
                    {
                        if (_sequence.ToString() == "2")
                        {
                            _text.Length = _lineStart;
                            _cursor = _lineStart;
                        }
                        else if (_sequence.Length == 0 || _sequence.ToString() == "0")
                            _text.Length = _cursor;
                    }
                    _state = 0;
                }
                else if (_sequence.Length < 64) _sequence.Append(ch);
                continue;
            }
            if (_state == 3)
            {
                if (ch == '\u0007') _state = 0;
                else if (ch == '\u001b') _state = 4;
                continue;
            }
            if (_state == 4) { _state = ch == '\\' ? 0 : 3; continue; }

            switch (ch)
            {
                case '\u001b': _state = 1; break;
                case '\r': _cursor = _lineStart; break;
                case '\n':
                    _text.Append('\n');
                    _lineStart = _cursor = _text.Length;
                    break;
                case '\b': _cursor = Math.Max(_lineStart, _cursor - 1); break;
                default:
                    if (ch == '\t' || !char.IsControl(ch))
                    {
                        if (_cursor < _text.Length) _text[_cursor] = ch;
                        else _text.Append(ch);
                        _cursor++;
                    }
                    break;
            }
        }
        var excess = _text.Length - capacity;
        if (excess > 0)
        {
            if (excess < _text.Length && char.IsLowSurrogate(_text[excess])) excess++;
            _text.Remove(0, excess);
            _lineStart = Math.Max(0, _lineStart - excess);
            _cursor = Math.Max(0, _cursor - excess);
        }
    }

    public void Clear()
    {
        _text.Clear();
        _sequence.Clear();
        _cursor = _lineStart = _state = 0;
    }
}
