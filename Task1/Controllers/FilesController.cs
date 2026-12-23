using Microsoft.AspNetCore.Mvc;
using Minio;
using Minio.DataModel.Args;
using Minio.Exceptions;

namespace Task1.Controllers;

[Route("files")]
[ApiController]
public class FilesController : ControllerBase
{
    private readonly IMinioClient _storage;

    private readonly int _maxBytes;
    private readonly string _bucketName;

    public FilesController(IMinioClient storage, IConfiguration config)
    {
        _storage = storage; 
        _maxBytes = config.GetValue<int>("Silo:UploadLimitBytes"); // could be better?
        _bucketName = config.GetValue<string>("Silo:Bucket") ?? "test"; // could be better?
    }

    [HttpPost]
    [Consumes("multipart/form-data")]
    // [RequestSizeLimit(_maxBytes)] // won't work!
    // [RequestFormLimits(MultipartBodyLengthLimit = _maxBytes)] // won't work!
    public async Task<IActionResult> Upload(IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
            return BadRequest("A non-empty file is required in the 'file' field.");

        if (file.Length > _maxBytes)
            return StatusCode(
                StatusCodes.Status413PayloadTooLarge,
                "The uploaded file exceeds the maximum allowed size.");

        var id = Guid.NewGuid();
        await using var stream = file.OpenReadStream();

        await _storage.PutObjectAsync(new PutObjectArgs()
                .WithBucket(_bucketName)
                .WithObject(id.ToString("D"))
                .WithStreamData(stream)
                .WithObjectSize(file.Length),
                // .WithContentType(string.IsNullOrEmpty(file.ContentType)
                //     ? "application/octet-stream"
                //     : file.ContentType),
            cancellationToken);

        return Created($"/files/{id:D}", new { id });
    }

    [HttpGet("old/{id}")]
    public async Task<IActionResult> GetOld(string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(id, "D", out var guid))
            return BadRequest();

        var objectKey = guid.ToString("D");

        long size;
        try
        {
            var stat = await _storage.StatObjectAsync(new StatObjectArgs()
                .WithBucket(_bucketName)
                .WithObject(objectKey), cancellationToken);
            size = stat.Size;
        }
        catch (ObjectNotFoundException)
        {
            return NotFound();
        }

        Response.ContentType = "application/octet-stream";
        Response.ContentLength = size;
        Response.Headers.ContentDisposition = $"attachment; filename=\"{objectKey}\"";
        
        await _storage.GetObjectAsync(new GetObjectArgs()
                .WithBucket(_bucketName)
                .WithObject(objectKey)
                .WithCallbackStream((source, token) => source.CopyToAsync(Response.Body, token)),
            cancellationToken);

        return new EmptyResult();
    }

    [HttpGet("{id}")]
    public async Task<IResult> Get(string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(id, "D", out var guid))
            return Results.BadRequest();

        var objectKey = guid.ToString("D");

        try
        {
            await _storage.StatObjectAsync(new StatObjectArgs()
                .WithBucket(_bucketName)
                .WithObject(objectKey), cancellationToken);
        }
        catch (ObjectNotFoundException)
        {
            return Results.NotFound();
        }

        return Results.Stream(
            output => _storage.GetObjectAsync(new GetObjectArgs()
                    .WithBucket(_bucketName)
                    .WithObject(objectKey)
                    .WithCallbackStream((source, token) => source.CopyToAsync(output, token)),
                cancellationToken),
            contentType: "application/octet-stream",
            fileDownloadName: objectKey);
    }
}