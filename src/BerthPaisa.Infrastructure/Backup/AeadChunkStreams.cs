// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace BerthPaisa.Infrastructure.Backup;

/// <summary>Thrown when an encrypted stream is truncated, reordered, extended or was written with a different key.</summary>
public sealed class BackupIntegrityException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// AES-256-GCM chunked stream. Each chunk on disk is: u32 length (big-endian) || nonce(12) || ciphertext || tag(16).
/// AAD = streamId(32) || u64 chunk index || u8 final flag, so chunks can't be reordered, dropped, duplicated or
/// appended, and a stream cut off before its final chunk is rejected.
/// </summary>
internal static class AeadChunks
{
    public const int NonceSize = 12;
    public const int TagSize = 16;

    public static byte[] Aad(ReadOnlySpan<byte> streamId, long index, bool final)
    {
        var aad = new byte[streamId.Length + 9];
        streamId.CopyTo(aad);
        BinaryPrimitives.WriteInt64BigEndian(aad.AsSpan(streamId.Length), index);
        aad[^1] = final ? (byte)1 : (byte)0;
        return aad;
    }
}

/// <summary>Write-only encrypting stream; call <see cref="Stream.Dispose()"/> to write the final chunk.</summary>
internal sealed class AeadChunkWriter : Stream
{
    private readonly Stream _inner;
    private readonly AesGcm _gcm;
    private readonly byte[] _streamId;
    private readonly byte[] _buffer;
    private int _filled;
    private long _index;
    private bool _finished;

    public AeadChunkWriter(Stream inner, ReadOnlySpan<byte> key, byte[] streamId, int chunkSize)
    {
        _inner = inner;
        _gcm = new AesGcm(key, AeadChunks.TagSize);
        _streamId = streamId;
        _buffer = GC.AllocateArray<byte>(chunkSize, pinned: true);
    }

    public override void Write(ReadOnlySpan<byte> data)
    {
        ObjectDisposedException.ThrowIf(_finished, this);
        while (data.Length > 0)
        {
            var n = Math.Min(data.Length, _buffer.Length - _filled);
            data[..n].CopyTo(_buffer.AsSpan(_filled));
            _filled += n;
            data = data[n..];
            if (_filled == _buffer.Length) Flush(final: false);
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    private void Flush(bool final)
    {
        var plain = _buffer.AsSpan(0, _filled);
        var output = new byte[4 + AeadChunks.NonceSize + plain.Length + AeadChunks.TagSize];
        BinaryPrimitives.WriteInt32BigEndian(output, output.Length - 4);
        var nonce = output.AsSpan(4, AeadChunks.NonceSize);
        RandomNumberGenerator.Fill(nonce);
        _gcm.Encrypt(nonce, plain, output.AsSpan(4 + AeadChunks.NonceSize, plain.Length), output.AsSpan(4 + AeadChunks.NonceSize + plain.Length), AeadChunks.Aad(_streamId, _index, final));
        _inner.Write(output);
        CryptographicOperations.ZeroMemory(_buffer.AsSpan(0, _filled));
        _filled = 0;
        _index++;
    }

    protected override void Dispose(bool disposing)
    {
        if (!_finished)
        {
            _finished = true;
            Flush(final: true);
            _inner.Flush();
            _gcm.Dispose();
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => !_finished;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>Read-only decrypting stream. Throws <see cref="BackupIntegrityException"/> on any tampering, truncation or wrong key.</summary>
internal sealed class AeadChunkReader : Stream
{
    private readonly Stream _inner;
    private readonly AesGcm _gcm;
    private readonly byte[] _streamId;
    private readonly int _maxSealed;
    private byte[] _plain = [];
    private int _pos;
    private long _index;
    private bool _sawFinal;

    public AeadChunkReader(Stream inner, ReadOnlySpan<byte> key, byte[] streamId, int chunkSize)
    {
        _inner = inner;
        _gcm = new AesGcm(key, AeadChunks.TagSize);
        _streamId = streamId;
        _maxSealed = AeadChunks.NonceSize + chunkSize + AeadChunks.TagSize;
    }

    public override int Read(Span<byte> dest)
    {
        while (_pos == _plain.Length)
        {
            if (_sawFinal)
            {
                if (_inner.ReadByte() != -1) throw new BackupIntegrityException("The backup has unexpected data after its end.");
                return 0;
            }
            NextChunk();
        }
        var n = Math.Min(dest.Length, _plain.Length - _pos);
        _plain.AsSpan(_pos, n).CopyTo(dest);
        _pos += n;
        return n;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    private void NextChunk()
    {
        Span<byte> len = stackalloc byte[4];
        if (_inner.ReadAtLeast(len, 4, throwOnEndOfStream: false) < 4) throw new BackupIntegrityException("The backup file is incomplete (it was cut off).");
        var sealedLen = BinaryPrimitives.ReadInt32BigEndian(len);
        if (sealedLen < AeadChunks.NonceSize + AeadChunks.TagSize || sealedLen > _maxSealed) throw new BackupIntegrityException("The backup file is damaged.");
        var sealedBytes = new byte[sealedLen];
        if (_inner.ReadAtLeast(sealedBytes, sealedLen, throwOnEndOfStream: false) < sealedLen) throw new BackupIntegrityException("The backup file is incomplete (it was cut off).");
        var ctLen = sealedLen - AeadChunks.NonceSize - AeadChunks.TagSize;
        CryptographicOperations.ZeroMemory(_plain);
        _plain = GC.AllocateArray<byte>(ctLen, pinned: true);
        _pos = 0;
        // Try as a normal chunk, then as the final chunk; exactly one AAD can authenticate.
        foreach (var final in new[] { false, true })
        {
            try
            {
                _gcm.Decrypt(sealedBytes.AsSpan(0, AeadChunks.NonceSize), sealedBytes.AsSpan(AeadChunks.NonceSize, ctLen), sealedBytes.AsSpan(sealedLen - AeadChunks.TagSize),
                    _plain, AeadChunks.Aad(_streamId, _index, final));
                _sawFinal = final;
                _index++;
                return;
            }
            catch (AuthenticationTagMismatchException) { }
        }
        throw new BackupIntegrityException("The backup password is wrong, or the file was changed or damaged.");
    }

    protected override void Dispose(bool disposing)
    {
        CryptographicOperations.ZeroMemory(_plain);
        _gcm.Dispose();
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
