namespace Task2.Services;

using System.Security.Cryptography;
using Minio;
using Minio.DataModel.Args;
using Minio.Exceptions;
using MongoDB.Driver;
using Task2.Models;

public sealed class FileStore(
    IMongoCollection<FileRecord> files,
    IMinioClient silo,
    IConfiguration configuration,
    ILogger<FileStore> logger) : IFileStore
{
    private readonly string _bucket = configuration["Silo:Bucket"] ?? "task2-files";
    
    public async Task<FileRecord> UploadAsync(IFormFile file, CancellationToken cancellationToken)
    {
        var contentType = string.IsNullOrEmpty(file.ContentType);
        string sha256;
        await using (var hashStream = file.OpenReadStream())
            sha256 = Convert.ToHexString(await SHA256.HashDataAsync(hashStream, cancellationToken)).ToLowerInvariant();

        var id = Guid.NewGuid().ToString("D");
        var record = new FileRecord
        {
            Id = id,
            OriginalName = SanitizeFileName(file.FileName),
            ContentType = contentType ? "application/octet-stream" : file.ContentType,
            Size = file.Length,
            Sha256 = sha256,
            Bucket = _bucket,
            ObjectKey = id,
            UploadedAt = DateTime.UtcNow,
        };

        await files.InsertOneAsync(record, cancellationToken: cancellationToken);

        try
        {
            await using var uploadStream = file.OpenReadStream();
            await silo.PutObjectAsync(new PutObjectArgs()
                .WithBucket(_bucket)
                .WithObject(record.ObjectKey)
                .WithStreamData(uploadStream)
                .WithObjectSize(record.Size), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            await RemoveFailedUploadAsync(record);
            throw;
        }
        catch (Exception exception)
        {
            await RemoveFailedUploadAsync(record);
            throw new StorageUnavailableException("The file could not be uploaded to Silo.", exception);
        }

        return record;
    }

    public async Task<FileRecord?> GetMetaDataAsync(string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(id, "D", out _))
            return null;

        var record = await files.Find(file => file.Id == id)
            .FirstOrDefaultAsync(cancellationToken);

        return record;
    }

    public async Task<bool> CopyObjectToAsync(
        string bucket,
        string objectKey,
        Stream destination,
        CancellationToken cancellationToken)
    {
        try
        {
            await silo.GetObjectAsync(new GetObjectArgs()
                .WithBucket(bucket)
                .WithObject(objectKey)
                .WithCallbackStream(stream =>
                    stream.CopyToAsync(destination, cancellationToken).GetAwaiter().GetResult()), cancellationToken);
            return true;
        }
        catch (ObjectNotFoundException)
        {
            return false;
        }
    }
    
    # region HELPERS
    private static string SanitizeFileName(string fileName)
    {
        var leafName = Path.GetFileName(fileName.Replace('\\', '/'));
        var safeName = new string(leafName.Where(character => !char.IsControl(character)).Take(255).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(safeName) ? "file" : safeName;
    }
    
    private async Task RemoveFailedUploadAsync(FileRecord record)
    {
        try
        {
            await silo.RemoveObjectAsync(new RemoveObjectArgs()
                .WithBucket(record.Bucket)
                .WithObject(record.ObjectKey), CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not remove object for failed upload {FileId}", record.Id);
        }

        try
        {
            await files.DeleteOneAsync(file => file.Id == record.Id && file.OwnerId == record.OwnerId,
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not remove pending record for failed upload {FileId}", record.Id);
        }
    }
    
    #endregion
}

public sealed class StorageUnavailableException(string message, Exception innerException)
    : Exception(message, innerException);