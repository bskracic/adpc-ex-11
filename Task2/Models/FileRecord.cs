using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Task2.Models;

public sealed class FileRecord
{
    [BsonId]
    public ObjectId MongoId { get; set; } = ObjectId.GenerateNewId();

    [BsonElement("id")]
    public string Id { get; set; } = "";

    [BsonElement("ownerId")]
    public string OwnerId { get; set; } = "";

    [BsonElement("originalName")]
    public string OriginalName { get; set; } = "";

    [BsonElement("contentType")]
    public string ContentType { get; set; } = "application/octet-stream";

    [BsonElement("size")]
    public long Size { get; set; }

    [BsonElement("sha256")]
    public string Sha256 { get; set; } = "";

    [BsonElement("bucket")]
    public string Bucket { get; set; } = "";

    [BsonElement("objectKey")]
    public string ObjectKey { get; set; } = "";

    [BsonElement("uploadedAt")]
    public DateTime UploadedAt { get; set; }

    [BsonElement("tags")]
    public List<string> Tags { get; set; } = [];
}