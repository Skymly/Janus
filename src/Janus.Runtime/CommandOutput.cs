using System.Buffers;
using System.Text;
using System.Text.Unicode;

namespace Janus.Runtime;

// Windows pipes have no encoding tag. SDK tools often write UTF-8 even when
// the parent console uses an OEM code page. Decide separately for each pipe.
internal sealed class CommandOutput(StreamReader reader)
{
    private readonly byte[]? _bytes = OperatingSystem.IsWindows() ? new byte[512] : null;
    private Decoder? _decoder;
    private int _pending;
    private bool _ended;

    internal async ValueTask<int> ReadAsync(char[] target)
    {
        if (_bytes == null) return await reader.ReadAsync(target.AsMemory()).ConfigureAwait(false);
        while (!_ended)
        {
            var read = await reader.BaseStream.ReadAsync(_bytes.AsMemory(_pending)).ConfigureAwait(false);
            _ended = read == 0;
            var data = _bytes.AsSpan(0, read + _pending);
            _pending = 0;
            if (_decoder == null)
            {
                // Stream ASCII immediately. Defer the choice if the first
                // non-ASCII character straddles two reads.
                var status = Utf8.ToUtf16(data, target, out var used, out var count,
                    replaceInvalidSequences: false, isFinalBlock: _ended);
                if (status != OperationStatus.InvalidData && used == count)
                {
                    _pending = data.Length - used;
                    data[used..].CopyTo(_bytes);
                    if (count > 0) return count;
                    continue;
                }
                var encoding = data.StartsWith(Encoding.Unicode.Preamble) ? Encoding.Unicode :
                    data.StartsWith(Encoding.BigEndianUnicode.Preamble) ? Encoding.BigEndianUnicode :
                    status == OperationStatus.InvalidData ? reader.CurrentEncoding : Encoding.UTF8;
                if (data.StartsWith(encoding.Preamble)) data = data[encoding.Preamble.Length..];
                _decoder = encoding.GetDecoder();
            }
            var decoded = _decoder.GetChars(data, target, _ended);
            if (decoded > 0) return decoded;
        }
        return 0;
    }
}
