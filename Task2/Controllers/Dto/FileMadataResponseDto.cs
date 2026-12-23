namespace Task2.Controllers.Dto;

public sealed record FileMetadataResponseDto(
    string Id,
    string OriginalName,
    string ContentType,
    long Size,
    string Sha256,
    string Bucket,
    string ObjectKey,
    DateTimeOffset UploadedAt,
    IReadOnlyList<string> Tags);