using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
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

public sealed class Individual
{
    [BsonIgnoreIfNull]       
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