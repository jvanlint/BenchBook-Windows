namespace BenchBook.Core.Backup;

/// <summary>CRC-32 as ZIP and PNG use it, worked out a piece at a time.</summary>
internal struct Crc32
{
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private uint _state;
    private bool _started;

    public void Append(ReadOnlySpan<byte> bytes)
    {
        if (!_started) { _state = 0xFFFFFFFFu; _started = true; }
        var c = _state;
        foreach (var b in bytes) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        _state = c;
    }

    public readonly uint Value => _started ? _state ^ 0xFFFFFFFFu : 0;

    public static uint Of(ReadOnlySpan<byte> bytes)
    {
        var crc = new Crc32();
        crc.Append(bytes);
        return crc.Value;
    }
}
