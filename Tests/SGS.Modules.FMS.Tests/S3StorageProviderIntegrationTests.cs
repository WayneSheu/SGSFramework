using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SGS.Modules.FMS.Application.Security;
using SGS.Modules.FMS.Infrastructure.Options;
using SGS.Modules.FMS.Infrastructure.Storage;
using SGSFramework.Core.FileManagement;
using Xunit;

namespace SGS.Modules.FMS.Tests;

/// <summary>
/// S3 驅動整合測試：需要真實的 S3 相容服務（本機以 deploy/dev/fms-storage 的 docker compose 啟動）。
/// 未設定環境變數 FMS_TEST_S3_URL / FMS_TEST_S3_ACCESS_KEY / FMS_TEST_S3_SECRET_KEY 時直接略過（CI 不受影響）。
/// </summary>
public sealed class S3StorageProviderIntegrationTests : IDisposable
{
    private readonly S3StorageProvider? _provider;
    private readonly string _bucket = "fms-it-" + Guid.NewGuid().ToString("N")[..12];

    public S3StorageProviderIntegrationTests()
    {
        var url = Environment.GetEnvironmentVariable("FMS_TEST_S3_URL");
        var access = Environment.GetEnvironmentVariable("FMS_TEST_S3_ACCESS_KEY");
        var secret = Environment.GetEnvironmentVariable("FMS_TEST_S3_SECRET_KEY");
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(access) || string.IsNullOrWhiteSpace(secret)) return;

        _provider = new S3StorageProvider(StorageTarget.LocalPrivate,
            new S3StorageOptions { ServiceUrl = url, AccessKey = access, SecretKey = secret, AutoCreateBucket = true, PartSizeMb = 5 },
            NullLogger.Instance);
    }

    public void Dispose() => _provider?.Dispose();

    private static async Task<byte[]> ReadAll(Stream stream)
    {
        await using var s = stream;
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms);
        return ms.ToArray();
    }

    [Fact]
    public async Task Small_object_roundtrip_exists_and_delete()
    {
        if (_provider is null) return;
        var data = RandomNumberGenerator.GetBytes(10_000);

        await _provider.UploadAsync(_bucket, "a/b/small.bin", new MemoryStream(data), "application/octet-stream");

        (await _provider.ExistsAsync(_bucket, "a/b/small.bin")).Should().BeTrue();
        (await ReadAll(await _provider.OpenReadAsync(_bucket, "a/b/small.bin"))).Should().Equal(data);
        (await _provider.DeleteAsync(_bucket, "a/b/small.bin")).Should().BeTrue();
        (await _provider.ExistsAsync(_bucket, "a/b/small.bin")).Should().BeFalse();
        (await _provider.DeleteAsync(_bucket, "a/b/small.bin")).Should().BeFalse(); // 冪等
    }

    [Fact]
    public async Task Large_unknown_length_stream_uses_multipart_and_roundtrips()
    {
        if (_provider is null) return;
        var data = RandomNumberGenerator.GetBytes(13 * 1024 * 1024 + 123); // 超過兩個 5MB 分段
        await using var source = new NonSeekableStream(data);

        await _provider.UploadAsync(_bucket, "large.bin", source, "application/octet-stream");

        (await ReadAll(await _provider.OpenReadAsync(_bucket, "large.bin"))).Should().Equal(data);
    }

    [Fact]
    public async Task Existing_key_is_refused_and_missing_key_throws_not_found()
    {
        if (_provider is null) return;
        await _provider.UploadAsync(_bucket, "dup.bin", new MemoryStream([1]), "application/octet-stream");

        var dup = () => _provider.UploadAsync(_bucket, "dup.bin", new MemoryStream([2]), "application/octet-stream");
        var missing = () => _provider.OpenReadAsync(_bucket, "nope.bin");

        await dup.Should().ThrowAsync<IOException>();
        await missing.Should().ThrowAsync<FileNotFoundException>();
    }

    [Fact]
    public async Task Read_stream_supports_seek_with_range_requests()
    {
        if (_provider is null) return;
        var data = Enumerable.Range(0, 300_000).Select(i => (byte)(i % 251)).ToArray();
        await _provider.UploadAsync(_bucket, "range.bin", new MemoryStream(data), "application/octet-stream");

        await using var stream = await _provider.OpenReadAsync(_bucket, "range.bin");
        stream.CanSeek.Should().BeTrue();
        stream.Length.Should().Be(data.Length);
        stream.Seek(200_000, SeekOrigin.Begin);
        var buffer = new byte[100];
        await stream.ReadExactlyAsync(buffer);

        buffer.Should().Equal(data.AsSpan(200_000, 100).ToArray());
    }

    [Fact]
    public async Task Presigned_url_downloads_the_object()
    {
        if (_provider is null) return;
        var data = RandomNumberGenerator.GetBytes(2_000);
        await _provider.UploadAsync(_bucket, "pre.bin", new MemoryStream(data), "application/octet-stream");

        var url = await _provider.GetPresignedUrlAsync(_bucket, "pre.bin", TimeSpan.FromMinutes(5), "x.bin");
        using var http = new HttpClient();

        (await http.GetByteArrayAsync(url)).Should().Equal(data);
    }

    [Fact]
    public async Task Encrypted_object_roundtrips_with_random_access_decryption()
    {
        if (_provider is null) return;
        var plain = RandomNumberGenerator.GetBytes(300_000);
        var key = RandomNumberGenerator.GetBytes(FileCipherFormat.KeySize);

        await using (var encrypting = new EncryptingReadStream(new MemoryStream(plain), key, 64 * 1024, leaveOpen: false))
            await _provider.UploadAsync(_bucket, "enc.sgse", encrypting, "application/octet-stream");

        // 儲存端為密文
        var stored = await ReadAll(await _provider.OpenReadAsync(_bucket, "enc.sgse"));
        stored.AsSpan(0, 4).SequenceEqual("SGSE"u8).Should().BeTrue();

        await using var decrypting = await DecryptingReadStream.OpenAsync(await _provider.OpenReadAsync(_bucket, "enc.sgse"), key, plain.Length);
        decrypting.Seek(150_000, SeekOrigin.Begin);
        var buffer = new byte[5_000];
        await decrypting.ReadExactlyAsync(buffer);
        buffer.Should().Equal(plain.AsSpan(150_000, 5_000).ToArray());
    }

    /// <summary>模擬請求串流：不可定位、長度未知</summary>
    private sealed class NonSeekableStream(byte[] data) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var n = Math.Min(Math.Min(buffer.Length, 37_000), data.Length - _position); // 刻意小於分段大小
            data.AsSpan(_position, n).CopyTo(buffer);
            _position += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
