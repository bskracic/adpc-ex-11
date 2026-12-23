using System.Net.Http.Headers;
using Microsoft.AspNetCore.Mvc;
using Task2.Controllers.Dto;
using Task2.Models;
using Task2.Services;

namespace Task2.Controllers;

[ApiController]
[Route("files")]
public sealed class FilesController(IFileStore store, IConfiguration configuration) : ControllerBase
{
    private readonly long _maxBytes = configuration.GetValue<long>("Silo:UploadLimitBytes", 100 * 1024 * 1024);

    /// <summary>Uploads a non-empty file for the owner in the request header.</summary>
    [HttpPost]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<FileMetadataResponseDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> Upload(IFormFile? file, CancellationToken cancellationToken)
    {
        
        if (file is null || file.Length == 0)
            return BadRequest("A non-empty file is required in the 'file' field.");

        if (file.Length > _maxBytes)
            return StatusCode(
                StatusCodes.Status413PayloadTooLarge,
                "The uploaded file exceeds the maximum allowed size.");
   
        if (!Request.HasFormContentType)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "A multipart form is required.");

        var metadata = await store.UploadAsync(file, cancellationToken);
        
        return CreatedAtAction(nameof(Download), new { id = metadata.Id }, metadata);
    }

    /// <summary>Gets metadata for an available file owned by the request owner.</summary>
    [HttpGet("{id}/metadata")]
    [ProducesResponseType<FileMetadataResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMetadata(
        string id,
        CancellationToken cancellationToken)
    {
        var metadata = await store.GetMetaDataAsync(id, cancellationToken);
        return metadata is null ? NotFound() : Ok(metadata);
    }

    /// <summary>Streams an owned file using its detected content type and sanitized filename.</summary>
    [HttpGet("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Download(string id, CancellationToken cancellationToken)
    {
        var metadata = await store.GetMetaDataAsync(id, cancellationToken);
        if (metadata is null)
            return NotFound();

        Response.ContentType = metadata.ContentType;
        Response.ContentLength = metadata.Size;
        Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
        {
            FileNameStar = metadata.OriginalName
        }.ToString();

        if (!await store.CopyObjectToAsync(metadata.Bucket, metadata.ObjectKey, Response.Body, cancellationToken))
        {
            Response.Clear();
            return NotFound();
        }

        return new EmptyResult();
    }
    
    private static FileMetadataResponseDto ToDto(FileRecord record) => new(
        record.Id,
        record.OriginalName,
        record.ContentType,
        record.Size,
        record.Sha256,
        record.Bucket,
        record.ObjectKey,
        new DateTimeOffset(DateTime.SpecifyKind(record.UploadedAt, DateTimeKind.Utc)),
        record.Tags);
}