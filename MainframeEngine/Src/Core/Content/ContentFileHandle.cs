using Microsoft.Win32.SafeHandles;

namespace MainframeEngine;

/// <summary>
/// A content file open for positional reads (<see cref="ContentFiles.OpenHandle"/>): texture streaming reads KTX2 levels
/// with it on the job workers (ADR 0302). A disk file reads through <see cref="RandomAccess"/>; a mounted source's stream
/// (a pack's stored entry: positional, decrypted in place) is seeked under a lock. Reads allocate nothing.
/// </summary>
internal sealed class ContentFileHandle : IDisposable
{
    private readonly SafeFileHandle? _file;
    private readonly Stream? _stream;
    private readonly Lock _gate = new();

    internal ContentFileHandle(SafeFileHandle file) => _file = file;

    internal ContentFileHandle(Stream stream) => _stream = stream;

    /// <summary>Reads exactly <paramref name="buffer"/>'s length from <paramref name="offset"/>; throws at the end of the file.</summary>
    public void Read(long offset, Span<byte> buffer)
    {
        if (_file is not null)
        {
            while (!buffer.IsEmpty)
            {
                var read = RandomAccess.Read(_file, buffer, offset);
                if (read <= 0)
                    throw new EndOfStreamException("The file ends before the range read.");
                buffer = buffer[read..];
                offset += read;
            }

            return;
        }

        lock (_gate)
        {
            _stream!.Position = offset;
            _stream.ReadExactly(buffer);
        }
    }

    public void Dispose()
    {
        _file?.Dispose();
        _stream?.Dispose();
    }
}
