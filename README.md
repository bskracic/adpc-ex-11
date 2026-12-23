# Lab: Document and Object Storage with MongoDB and Silo (Minio fork)

## 0. Environment setup

**You need:** Docker with Compose, .NET 10 SDK, Python 3.11 or newer, and optionally MongoDB Compass.

[Silo](https://github.com/pgsty/silo) is a community-maintained, S3-compatible fork of MinIO. It keeps the `MINIO_*` variables and the S3 API, so MinIO client libraries work with it.

Save as `compose.yaml`:

```yaml
services:
  silo:
    image: docker.io/pgsty/silo:RELEASE.2026-12-16T00-00-00Z
    command: server /data --console-address ":9001"
    environment:
      MINIO_ROOT_USER: labadmin
      MINIO_ROOT_PASSWORD: labpassword123
    ports:
      - "9000:9000"   # S3 API
      - "9001:9001"   # web console
    volumes:
      - silo-data:/data
    healthcheck:
      test: ["CMD", "mc", "ready", "local"]
      interval: 5s
      timeout: 5s
      retries: 12

  mongo:
    image: mongo:8.0
    environment:
      MONGO_INITDB_ROOT_USERNAME: labadmin
      MONGO_INITDB_ROOT_PASSWORD: labpassword123
    ports:
      - "27017:27017"
    volumes:
      - mongo-data:/data/db
    healthcheck:
      test: ["CMD", "mongosh", "--quiet", "--eval", "db.adminCommand('ping').ok"]
      interval: 5s
      timeout: 5s
      retries: 12

volumes:
  silo-data:
  mongo-data:
```

```bash
docker compose up -d
docker compose ps          # both services should become "healthy"
docker compose down        # stop, keep data
docker compose down -v     # stop, delete data
```

| Service | Address |
|---|---|
| Silo S3 API | `localhost:9000` |
| Silo console | http://localhost:9001 |
| MongoDB | `mongodb://labadmin:labpassword123@localhost:27017/?authSource=admin` |

> These credentials are for the lab only.

# Segment 1: MongoDB explained

Solutions will be available in the directory called `Example`.
 
**Domain:** biologists record animal observations in the field. Records are irregular: some individual animals are weighed, some are only heard, some observations contain several individuals.
 
```bash
dotnet new console -n FieldLab
cd FieldLab
dotnet add package MongoDB.Driver --version 3.14.1
```
 
`Models.cs`:
 
```csharp
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
 
public sealed class Individual
{
    [BsonIgnoreIfNull]              // null is not written at all
    public double? WeightKg { get; set; }
 
    public bool Tagged { get; set; }
}
 
public sealed class Observation
{
    public ObjectId Id { get; set; }
    public string Species { get; set; } = "";
    public string Region { get; set; } = "";
    public string Observer { get; set; } = "";
    public DateTime ObservedAt { get; set; }
    public int Count { get; set; }
 
    public List<Individual> Individuals { get; set; } = [];
 
    [BsonExtraElements]             // keeps fields the class doesn't know
    public BsonDocument? Extra { get; set; }
}
 
public static class Seed
{
    static readonly string[] Species = ["Lynx lynx", "Ursus arctos", "Canis lupus",
        "Lutra lutra", "Gyps fulvus", "Proteus anguinus", "Tursiops truncatus",
        "Testudo hermanni", "Capreolus capreolus", "Sus scrofa"];
    static readonly string[] Regions = ["Velebit", "Gorski Kotar", "Lika", "Cres", "Kopacki Rit"];
 
    public static IEnumerable<Observation> Generate(int n, int seed = 42)
    {
        var rng = new Random(seed);
        var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < n; i++)
            yield return new Observation
            {
                Species = Species[rng.Next(Species.Length)],
                Region = Regions[rng.Next(Regions.Length)],
                Observer = $"biologist{rng.Next(1, 41):00}",
                ObservedAt = start.AddMinutes(rng.Next(0, 1_500_000)),
                Count = rng.Next(1, 51),
                Individuals = Enumerable.Range(0, rng.Next(1, 4)).Select(_ => new Individual
                {
                    WeightKg = rng.Next(100) < 60 ? Math.Round(rng.NextDouble() * 200, 1) : null,
                    Tagged = rng.Next(4) == 0
                }).ToList()
            };
    }
}
```
 
`Count` is the number of animals seen; `Individuals` lists those the biologist could describe, so the two can differ.
 
`Program.cs` (start with this, then append each example below):
 
```csharp
using System.Diagnostics;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Conventions;
using MongoDB.Driver;
 
// Must run before the first class is mapped: C# PascalCase -> camelCase
ConventionRegistry.Register("camel",
    new ConventionPack { new CamelCaseElementNameConvention() }, _ => true);
 
var client = new MongoClient(
    "mongodb://labadmin:labpassword123@localhost:27017/?authSource=admin");
var db = client.GetDatabase("fieldlab");
 
db.DropCollection("observations");
var observations = db.GetCollection<Observation>("observations");
observations.InsertMany(Seed.Generate(2_000));
var f = Builders<Observation>.Filter;
```
 
## 1. BSON: saving and retrieving data
 
MongoDB stores **BSON**, a binary form of JSON with more types: `ObjectId`, `Date`, `Int32`, `Int64`, `Decimal128`, `Binary`. A document is limited to **16 MB**.
 
```csharp
// Typed insert: the driver serializes the class and fills in Id
var sighting = new Observation
{
    Species = "Lynx lynx", Region = "Velebit", Observer = "ana",
    ObservedAt = DateTime.UtcNow, Count = 1
};
observations.InsertOne(sighting);
Console.WriteLine($"{sighting.Id} created {sighting.Id.CreationTime:O}");
 
// Untyped insert: any shape is accepted
var raw = db.GetCollection<BsonDocument>("observations");
var audio = new BsonDocument
{
    { "species", "Canis lupus" },
    { "region", "Lika" },
    { "observer", "marko" },
    { "observedAt", DateTime.UtcNow },
    { "count", 3 },
    { "audio", new BsonDocument { { "durationSec", 42 }, { "device", "AudioMoth" } } }
};
raw.InsertOne(audio);
 
// The unknown "audio" field survives a typed read thanks to [BsonExtraElements]
var loaded = observations.Find(f.Eq(o => o.Id, audio["_id"].AsObjectId)).Single();
Console.WriteLine(loaded.Extra?.ToJson());
Console.WriteLine($"BSON size: {loaded.ToBson().Length} bytes");
 
// Projection (fetch only what you need) and atomic update
Console.WriteLine(raw.Find(new BsonDocument("_id", audio["_id"]))
    .Project(Builders<BsonDocument>.Projection.Include("species").Exclude("_id"))
    .First());
 
observations.UpdateOne(
    f.Eq(o => o.Id, sighting.Id),
    Builders<Observation>.Update.Inc(o => o.Count, 1).Set("notes", "seen near the den"));
```
 
**Discuss:** Who enforces the schema now? What is the precision of a BSON `Date`, and what happens to time zones?
 
## 2. Querying: filters and null types
 
### Filters
 
```csharp
var recent = f.Eq(o => o.Region, "Velebit") & f.Gte(o => o.Count, 10)
    & f.In(o => o.Species, ["Lynx lynx", "Ursus arctos"]);
foreach (var o in observations.Find(recent).SortByDescending(o => o.ObservedAt).Limit(5).ToList())
    Console.WriteLine($"{o.Species} x{o.Count} {o.ObservedAt:d}");
```
 
### Arrays: the query that lies
 
We want observations that contain **a tagged animal heavier than 150 kg**.
 
```csharp
var wrong = f.Eq("individuals.tagged", true) & f.Gt("individuals.weightKg", 150.0);
var right = f.ElemMatch(o => o.Individuals, i => i.Tagged && i.WeightKg > 150);
 
Console.WriteLine($"{observations.CountDocuments(wrong)} vs {observations.CountDocuments(right)}");
```
 
The first query may satisfy each condition with a *different* element. `$elemMatch` requires one element to satisfy both.
 
### Null, missing and wrong type
 
**Predict every result before you run it.**
 
```csharp
db.DropCollection("nullLab");
var lab = db.GetCollection<BsonDocument>("nullLab");
lab.InsertMany([
    new BsonDocument { { "name", "a" }, { "weightKg", 12.5 } },
    new BsonDocument { { "name", "b" }, { "weightKg", "12" } },
    new BsonDocument { { "name", "c" }, { "weightKg", BsonNull.Value } },
    new BsonDocument { { "name", "d" } },
    new BsonDocument { { "name", "e" }, { "weightKg", new BsonArray { 5, 30 } } }
]);
 
string[] queries =
[
    "{ weightKg: null }",
    "{ weightKg: { $exists: false } }",
    "{ weightKg: { $type: 'null' } }",
    "{ weightKg: { $gt: 10 } }",
    "{ weightKg: { $ne: null } }"
];
foreach (var q in queries)
{
    var names = lab.Find(BsonDocument.Parse(q)).ToList().Select(d => d["name"].AsString);
    Console.WriteLine($"{q,-35} -> {string.Join(",", names)}");
}
 
var sorted = lab.Find(new BsonDocument()).Sort("{ weightKg: 1 }").ToList();
Console.WriteLine("sorted: " + string.Join(",", sorted.Select(d => d["name"].AsString)));
```
 
Now apply the same rules to the model, where `weightKg` sits inside an array:
 
```csharp
string[] weightQueries =
[
    "{ 'individuals.weightKg': null }",
    "{ 'individuals.weightKg': { $ne: null } }",
    "{ individuals: { $elemMatch: { weightKg: { $ne: null } } } }"
];
foreach (var q in weightQueries)
    Console.WriteLine($"{q} -> {observations.CountDocuments(BsonDocument.Parse(q))}");
```
 
**Discuss:** Which query means "at least one unweighed", "all weighed" and "at least one weighed"? How does `[BsonIgnoreIfNull]` change which query you need?
 
### Optional guard rail: schema validation
 
```csharp
db.RunCommand<BsonDocument>(BsonDocument.Parse("""
{ collMod: "observations",
  validator: { $jsonSchema: {
    required: ["species", "count"],
    properties: {
      count: { bsonType: "int", minimum: 1 },
      individuals: { bsonType: "array", items: {
        bsonType: "object",
        properties: { weightKg: { bsonType: "double", minimum: 0 } } } } } } } }
"""));
```
 
Now try to insert an observation with `count: 0`.
 
## 3. Indexes: measure, don't guess
 
An index is a sorted structure that lets MongoDB avoid reading every document. We compare four numbers from `explain("executionStats")`:
 
| Metric | Good sign |
|---|---|
| `totalDocsExamined` | close to `nReturned` |
| `totalKeysExamined` | close to `nReturned` |
| Plan stages | `IXSCAN`, no `COLLSCAN`, no `SORT` |
| `executionTimeMillis` | low (noisy, so we take a median) |
 
### Test harness
 
```csharp
db.DropCollection("bench");
var bench = db.GetCollection<Observation>("bench");
foreach (var batch in Seed.Generate(500_000).Chunk(10_000))
    bench.InsertMany(batch);
 
static IEnumerable<string> Stages(BsonValue v) => v switch
{
    BsonDocument d => d.Elements.SelectMany(e =>
        e.Name == "stage" ? new[] { e.Value.AsString } : Stages(e.Value)),
    BsonArray a => a.SelectMany(Stages),
    _ => []
};
 
void Index(string name, string keys, string? partial = null)
{
    var options = new CreateIndexOptions<Observation> { Name = name };
    if (partial is not null) options.PartialFilterExpression = BsonDocument.Parse(partial);
    bench.Indexes.CreateOne(new CreateIndexModel<Observation>(BsonDocument.Parse(keys), options));
}
 
void Measure(string label, string filter, string? sort = null,
             string? projection = null, BsonValue? hint = null, int limit = 0)
{
    var find = new BsonDocument { { "find", "bench" }, { "filter", BsonDocument.Parse(filter) } };
    if (sort is not null) find["sort"] = BsonDocument.Parse(sort);
    if (projection is not null) find["projection"] = BsonDocument.Parse(projection);
    if (hint is not null) find["hint"] = hint;
    if (limit > 0) find["limit"] = limit;
 
    var command = new BsonDocument { { "explain", find }, { "verbosity", "executionStats" } };
    var runs = Enumerable.Range(0, 5).Select(_ => db.RunCommand<BsonDocument>(command)).ToList();
    var stats = runs[0]["executionStats"];
    var times = runs.Select(r => r["executionStats"]["executionTimeMillis"].ToInt32()).Order().ToList();
 
    Console.WriteLine($"{label,-28} returned={stats["nReturned"],7} " +
        $"keys={stats["totalKeysExamined"],7} docs={stats["totalDocsExamined"],7} " +
        $"ms={times[2],4} [{string.Join(" <- ", Stages(runs[0]["queryPlanner"]["winningPlan"]))}]");
}
 
var natural = new BsonDocument("$natural", 1);   // forces a collection scan
```
 
`hint` forces a specific index so that the comparison is fair. Afterwards, remove it and check what the query planner chooses by itself.
 
### Experiment 1 and 2: no index, single field, compound order (ESR)
 
**ESR guideline:** order compound keys as **E**quality, **S**ort, **R**ange.
 
```csharp
Index("species", "{ species: 1 }");
Index("ers", "{ species: 1, count: 1, observedAt: -1 }");
Index("esr", "{ species: 1, observedAt: -1, count: 1 }");
 
foreach (var min in new[] { 5, 50 })
{
    var q = $"{{ species: 'Lynx lynx', count: {{ $gte: {min} }} }}";
    var s = "{ observedAt: -1 }";
    Console.WriteLine($"\ncount >= {min}");
    Measure("collection scan", q, s, hint: natural, limit: 50);
    Measure("single field", q, s, hint: "species", limit: 50);
    Measure("equality-range-sort", q, s, hint: "ers", limit: 50);
    Measure("equality-sort-range", q, s, hint: "esr", limit: 50);
}
```
 
**Discuss:** Which plans contain `SORT`? Why does the gap change when the range becomes very selective? ESR is a guideline, not a law.
 
### Experiment 3: the prefix rule
 
```csharp
bench.Indexes.DropAll();
Index("region_observer", "{ region: 1, observer: 1 }");
Measure("region (prefix)", "{ region: 'Cres' }");
Measure("region + observer", "{ region: 'Cres', observer: 'biologist07' }");
Measure("observer only", "{ observer: 'biologist07' }");
```
 
### Experiment 4: covered queries
 
```csharp
var covered = "{ region: 'Cres', observer: 'biologist07' }";
Measure("fetches documents", covered);
Measure("covered by index", covered, projection: "{ _id: 0, region: 1, observer: 1 }");
```
 
### Experiment 5: partial indexes
 
Only about 4% of observations are large groups (`count >= 49`). Why index the rest if we only search these?
 
```csharp
bench.Indexes.DropAll();
Index("full", "{ region: 1, count: 1 }");
Index("partial", "{ region: 1, count: 1 }", partial: "{ count: { $gte: 49 } }");
 
var herds = "{ region: 'Lika', count: { $gte: 49 } }";
Measure("full index", herds, hint: "full");
Measure("partial index", herds, hint: "partial");
 
var sizes = bench.Aggregate<BsonDocument>(
    new[] { BsonDocument.Parse("{ $collStats: { storageStats: {} } }") }).First();
Console.WriteLine(sizes["storageStats"]["indexSizes"]);
```
 
**Discuss:** Can the partial index serve `count >= 10`? Why not?
 
### Experiment 6: indexes are not free
 
```csharp
void TimeInserts(int indexCount)
{
    db.DropCollection("writes");
    var target = db.GetCollection<Observation>("writes");
    string[] fields = ["species", "region", "observer", "observedAt", "count", "individuals.weightKg"];
    foreach (var field in fields.Take(indexCount))
        target.Indexes.CreateOne(new CreateIndexModel<Observation>(new BsonDocument(field, 1)));
 
    var docs = Seed.Generate(100_000).ToList();
    var sw = Stopwatch.StartNew();
    foreach (var batch in docs.Chunk(10_000)) target.InsertMany(batch);
    Console.WriteLine($"{indexCount} extra indexes: {sw.ElapsedMilliseconds} ms");
}
TimeInserts(0);
TimeInserts(6);
```
 
`individuals.weightKg` creates a **multikey** index, with entries for array elements rather than one per document.
 
**Record your results:**
 
| Experiment | Variant | keys | docs | ms | Why? |
|---|---|---|---|---|---|
| | | | | | |
 
## 4. Aggregation: `$unwind`, `$group`, `$topN`, `$bucket`, `$facet`
 
A pipeline passes documents through stages, each feeding the next.
 
| Stage / operator | Purpose |
|---|---|
| `$unwind` | one output document per array element |
| `$group` | aggregate by a key |
| `$topN` | accumulator: best *n* per group, by a sort order |
| `$bucket` | histogram with boundaries you define |
| `$facet` | several sub-pipelines over the same input |
 
```csharp
void Run(params string[] stages)
{
    var pipeline = stages.Select(BsonDocument.Parse).ToArray();
    foreach (var d in observations.Aggregate<BsonDocument>(pipeline).ToList())
        Console.WriteLine(d);
}
 
// $unwind + $group: tagged and untagged individuals by species
Run("{ $unwind: '$individuals' }",
    """
    { $group: { _id: { species: "$species", tagged: "$individuals.tagged" },
                n: { $sum: 1 }, avgWeightKg: { $avg: "$individuals.weightKg" } } }
    """,
    "{ $sort: { n: -1 } }",
    "{ $limit: 5 }");
 
// $topN: three largest groups seen in each region
Run("""
{ $group: { _id: "$region",
    largest: { $topN: { n: 3, sortBy: { count: -1 },
                        output: { species: "$species", count: "$count" } } } } }
""");
 
// $bucket: lower boundary inclusive, upper exclusive
Run("{ $unwind: '$individuals' }",
    """
    { $bucket: { groupBy: "$individuals.weightKg", boundaries: [0, 10, 50, 100, 201],
                 default: "not weighed", output: { n: { $sum: 1 } } } }
    """);
 
// $facet: one dashboard, one round trip
Run("{ $match: { region: { $in: ['Velebit', 'Lika'] } } }",
    """
    { $facet: {
        perMonth: [
          { $group: { _id: { $dateTrunc: { date: "$observedAt", unit: "month" } }, n: { $sum: 1 } } },
          { $sort: { _id: 1 } } ],
        taggedRatio: [
          { $unwind: "$individuals" },
          { $group: { _id: "$individuals.tagged", n: { $sum: 1 } } } ],
        groupSizes: [
          { $bucket: { groupBy: "$count", boundaries: [1, 5, 10, 25, 51],
                       default: "other", output: { n: { $sum: 1 } } } } ]
    } }
    """);
```
 
Remember:
 
- Put `$match` **before** `$facet`. Stages inside a facet cannot use indexes.
- The `$facet` output is one document, so the 16 MB limit applies.
- `$bucket` fails on a value outside the boundaries unless `default` is set.
 
**Try it yourself:** for each species, find the two observers with the most observations. *Hint: two `$group` stages.*


# Segment 2: Exercise tasks

**Domain:** an image upload service that collects as much metadata as is useful.

## Task 1: File API with object storage only

**Goal:** an ASP.NET REST API that uploads a file and returns it by a unique id. Use **only Silo**. Do not persist the file name, MIME type or any other metadata.

**Library:** [`Minio`](https://www.nuget.org/packages/Minio) 7.0.0 (.NET SDK).

```bash
dotnet new web -n ImageApi
cd ImageApi
dotnet add package Minio --version 7.0.0
```

| Endpoint | Behaviour |
|---|---|
| `POST /files` | accepts `multipart/form-data`, returns `201` and the id |
| `GET /files/{id}` | streams the file, `404` if unknown |

**Hints**

```csharp
// Register one client for the whole app
builder.Services.AddSingleton<IMinioClient>(_ => new MinioClient()
    .WithEndpoint("localhost:9000")
    .WithCredentials("labadmin", "labpassword123")
    .WithSSL(false)
    .Build());

// File upload in a minimal API (read about antiforgery before disabling it)
app.MapPost("/files", async (IFormFile file, IMinioClient minio) => { /* ... */ })
   .DisableAntiforgery();
```

Useful members: `BucketExistsAsync`, `MakeBucketAsync`, `PutObjectAsync`, `StatObjectAsync`, `GetObjectAsync`, `PutObjectArgs` (`WithBucket`, `WithObject`, `WithStreamData`, `WithObjectSize`), `GetObjectArgs.WithCallbackStream`, `IFormFile.OpenReadStream`, `Results.Stream`, `Results.Created`.

Object storage still knows the byte size and keeps a default content type. It knows nothing else unless you tell it, and in this task you don't.

**Test**

```bash
curl -i -F "file=@photo.jpg" http://localhost:5000/files    # use your app's port
curl -o downloaded.bin http://localhost:5000/files/<id>
```

**Discuss**

- What file name and type does the downloader get?
- Who owns this file? Who may read or delete it?
- Which business record (user, order, patient) does it belong to?
- Is a hard-to-guess id access control?
- How would you find all files uploaded last week?

## Task 2: Object storage + metadata in MongoDB

**Goal:** extend Task 1. Bytes stay in Silo, facts about the file go to MongoDB.

**Libraries:** `Minio` 7.0.0 and `MongoDB.Driver` 3.14.1.

```bash
dotnet add package MongoDB.Driver --version 3.14.1
```

**Minimum metadata:** id, owner id, original file name, content type, size, SHA-256, bucket, object key, upload time (UTC), status, tags.

| Endpoint | Behaviour |
|---|---|
| `POST /files` | stores object and metadata |
| `GET /files/{id}` | download with correct name and type |
| `GET /files/{id}/metadata` | metadata only |
| `GET /files` | caller's files, paged, newest first |
| `DELETE /files/{id}` | removes the file |

For this lab, identify the caller with an `X-User-Id` header. **This is not authentication**, because anyone can send any value.

**Hints**

```csharp
builder.Services.AddSingleton<IMongoClient>(_ => new MongoClient(connectionString));

// Filter by id AND owner in the same query
var filter = Builders<FileRecord>.Filter.Where(x => x.Id == id && x.OwnerId == userId);

// Hashing a stream (mind the stream position afterwards)
var hash = await SHA256.HashDataAsync(stream);
```

Useful members: `InsertOneAsync`, `UpdateOneAsync`, `Indexes.CreateOneAsync`, `PutObjectArgs.WithContentType`, `RemoveObjectAsync`, `Results.File` / `Results.Stream` with `fileDownloadName`.

**Think before you code**

- There is no transaction across Silo and MongoDB. What happens if the second write fails? What can a `status` field do for you?
- Which should be deleted first, the object or the record?
- Can you trust the client's file name and content type?
- Which index does `GET /files` need? Verify it with `explain`.
- Why should the object key not be the original file name?

## Task 3A: Image metadata pipeline (Python)

**Goal:** process a folder of phone photos, upload each to Silo, and build a pandas DataFrame with one row per image: agreed metadata columns plus `s3_path`.

```bash
python -m venv .venv
source .venv/bin/activate          # Windows: .venv\Scripts\activate
pip install pillow pillow-heif pandas matplotlib defusedxml "minio>=7.2,<8" pymongo
```

Use **original** files from the camera. Messaging apps and social networks often strip metadata. Photos can reveal where you live, so only share images you are comfortable with.

### Step 1: discussion, how an image file is built

**JPEG** is a sequence of marked segments:

| Marker | Content |
|---|---|
| `SOI` | start of image |
| `APP0` | JFIF header |
| `APP1` | **EXIF**, and in a separate `APP1` segment **XMP** |
| `APP2` | usually the ICC colour profile |
| `DQT` | quantization tables (related to compression quality) |
| `SOF0` / `SOF2` | dimensions; baseline or progressive |
| `SOS` ... `EOI` | compressed image data, end of image |

- **EXIF** is a binary, TIFF-like structure of tags in directories (IFDs): camera, exposure, time, GPS.
- **XMP** is XML (RDF): keywords, rating, editing history, vendor extensions.
- **HEIF/HEIC** is a box-based container (ISO base media file format). HEIC usually means HEVC compression. It can hold several images, thumbnails and depth maps, with EXIF and XMP stored as separate items. Pillow needs `pillow-heif` to open it.

### Step 2: agree on the schema

This is a starting proposal. Add or remove columns together.

| Column | Source | Type |
|---|---|---|
| `file_name`, `file_size_bytes`, `sha256` | file system, content | string, int, string |
| `format`, `mime_type`, `width`, `height`, `color_mode` | image header | string, string, int, int, string |
| `is_progressive`, `has_icc_profile` | JPEG segments | bool |
| `camera_make`, `camera_model`, `software`, `lens_model` | EXIF | string |
| `captured_at`, `utc_offset` | EXIF | datetime, string |
| `orientation` | EXIF | int |
| `exposure_time_s`, `f_number`, `focal_length_mm` | EXIF | float |
| `focal_length_35mm`, `iso` | EXIF | int |
| `flash_fired` | EXIF (bit field) | bool |
| `gps_lat`, `gps_lon`, `gps_alt_m` | EXIF GPS | float (decimal degrees) |
| `rating` | XMP | int |
| `tags` | XMP keywords plus your own derived flags such as `no_gps`, `flash`, `portrait` | list of strings |
| `s3_path` | your upload | string, `s3://bucket/key` |

A missing value must stay **missing**. Do not replace it with `0` or `""`.

### Step 3: find out how to extract it

Use documentation and generative tools. Verify what they tell you against real files.

**Hints**

```python
from PIL import Image, ExifTags
from pillow_heif import register_heif_opener

register_heif_opener()                  # lets Image.open read HEIC

with Image.open(path) as img:
    exif = img.getexif()                # top-level tags only
    detail = exif.get_ifd(ExifTags.IFD.Exif)
    gps = exif.get_ifd(ExifTags.IFD.GPSInfo)
    xmp = img.getxmp()                  # needs defusedxml

# Numeric tag id -> readable name
ExifTags.TAGS, ExifTags.GPSTAGS
```

Useful members: `img.info`, `Path.rglob`, `hashlib.sha256`, `Minio(..., secure=False)`, `bucket_exists`, `make_bucket`, `fput_object`, `pd.DataFrame(list_of_dicts)`, `pd.to_datetime`, `df.info()`.

**Watch out for:** rational number types, GPS stored as degrees/minutes/seconds with `N/S/E/W` references, the EXIF date format `YYYY:MM:DD HH:MM:SS`, stored size versus displayed orientation, and files with no EXIF at all.

**Deliverable:** the script, the populated bucket, and `df.info()` plus `df.head()` output.

## Task 3B: Aggregation report

**Goal:** load the DataFrame into MongoDB and produce a report with **matplotlib** figures. All aggregation must happen **in MongoDB**, not in pandas.

**Required**

- One aggregation using `$facet` that returns all report sections.
- `$unwind` and `$group` for tag frequency.
- `$topN` for the 3 largest images per camera model.
- `$bucket` for the ISO distribution, with a bucket for missing values.
- At least 4 figures, each with a title, axis labels and one sentence of interpretation.
- A report file (Markdown or HTML) that embeds the saved figures.

**Ideas:** images per camera, photos by hour of day, share of images with GPS per camera, focal length versus file size.

**Hints**

```python
# NaN and NaT are not the same as null. Check what arrives in MongoDB.
clean = df.astype(object).where(df.notna(), None)
records = clean.to_dict("records")

pipeline = [{"$facet": {
    "per_camera": [],     # your stages
    "tags": [],
    "largest": [],
    "iso_histogram": [],
}}]
result = next(collection.aggregate(pipeline))

fig, ax = plt.subplots()
ax.bar(labels, values)
fig.savefig("per_camera.png", dpi=150, bbox_inches="tight")
```

Useful members: `MongoClient`, `insert_many`, `replace_one(..., upsert=True)`, `$dateToParts`, `$hour`, `$ifNull`, `$cond`.

**Think about**

- What happens to your counts if you run the pipeline twice?
- Do missing values appear as `null`, `NaN` or not at all?
- Which conclusions can you **not** draw from a small set of photos?