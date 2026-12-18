using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using Microsoft.Extensions.Logging;
using VpuSimulator.Application.Interfaces;
using VpuSimulator.Application.Upload;

namespace VpuSimulator.Infrastructure.Storage;

public sealed class S3ObjectStorage : IObjectStorage, IObjectStorageBootstrap, IDisposable
{
    private const string JpegContentType = "image/jpeg";
    private static readonly TimeSpan BootstrapTimeout = TimeSpan.FromSeconds(10);

    private readonly ObjectStoreSettings _settings;
    private readonly ILogger? _logger;
    private readonly AmazonS3Client _client;

    public S3ObjectStorage(ObjectStoreSettings settings, ILogger? logger = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger;

        var config = new AmazonS3Config
        {
            ServiceURL = settings.ServiceUrl,
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0,
            Timeout = TimeSpan.FromSeconds(30),
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        _client = new AmazonS3Client(new BasicAWSCredentials(settings.AccessKey, settings.SecretKey), config);
    }

    public async Task<string> UploadAsync(string objectKey, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectKey);
        ArgumentNullException.ThrowIfNull(content);

        await _client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _settings.Bucket,
            Key = objectKey,
            InputStream = content,
            ContentType = JpegContentType,
            AutoCloseStream = false,
        }, cancellationToken).ConfigureAwait(false);

        return objectKey;
    }

    public async Task EnsureBucketAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(BootstrapTimeout);

        try
        {
            if (await AmazonS3Util.DoesS3BucketExistV2Async(_client, _settings.Bucket)
                    .WaitAsync(timeout.Token).ConfigureAwait(false))
            {
                _logger?.LogInformation("Object storage {Endpoint}: bucket '{Bucket}' đã có", _settings.Endpoint, _settings.Bucket);
                return;
            }

            await _client.PutBucketAsync(
                new PutBucketRequest { BucketName = _settings.Bucket, UseClientRegion = true },
                timeout.Token).ConfigureAwait(false);
            _logger?.LogInformation("Object storage {Endpoint}: đã tạo bucket '{Bucket}'", _settings.Endpoint, _settings.Bucket);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException(
                $"Object storage '{_settings.Endpoint}' không dùng được ({Describe(ex)}). " +
                "Kiểm tra ObjectStore:Endpoint, ObjectStore:UseSsl, khoá truy cập và dịch vụ storage đang chạy.", ex);
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        AmazonServiceException s => $"{s.GetType().Name} {s.ErrorCode}".Trim(),
        OperationCanceledException => $"quá {BootstrapTimeout.TotalSeconds:0}s không phản hồi",
        _ => ex.GetType().Name,
    };

    public void Dispose() => _client.Dispose();
}

