using Task2.Controllers.Dto;
using Task2.Models;

namespace Task2.Services;

public interface IFileStore
{
    Task<FileRecord> UploadAsync(IFormFile file, CancellationToken cancellationToken);
    Task<FileRecord?> GetMetaDataAsync(string id, CancellationToken cancellationToken);
    Task<bool> CopyObjectToAsync(string bucket, string objectKey, Stream destination, CancellationToken cancellationToken);
}