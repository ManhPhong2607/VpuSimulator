namespace VpuSimulator.Application.Interfaces;

public sealed record UploadJob(string ObjectKey, string FilePath, bool IsTemporary);

public interface IUploadQueue
{
    int Depth { get; }
    ValueTask<bool> EnqueueAsync(UploadJob job, CancellationToken cancellationToken = default);
}

public interface IObjectStorageBootstrap
{
    Task EnsureBucketAsync(CancellationToken cancellationToken = default);
}

