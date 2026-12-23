using Microsoft.AspNetCore.Http.Features;
using Minio;
using MongoDB.Driver;
using Task2.Models;
using Task2.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
var silo = builder.Configuration.GetSection("Silo");
var mongo = builder.Configuration.GetSection("MongoDb");
var uploadLimitBytes = silo.GetValue<long>("UploadLimitBytes", 100 * 1024 * 1024);
const long multipartOverheadBytes = 1024 * 1024;

builder.WebHost.ConfigureKestrel(options =>
    options.Limits.MaxRequestBodySize = uploadLimitBytes + multipartOverheadBytes);
builder.Services.Configure<FormOptions>(options =>
    options.MultipartBodyLengthLimit = uploadLimitBytes + multipartOverheadBytes);

builder.Services.AddSingleton<IMinioClient>(_ => new MinioClient()
    .WithEndpoint(silo["Endpoint"] ?? "localhost:9000")
    .WithCredentials(silo["AccessKey"] ?? "labadmin", silo["SecretKey"] ?? "labpassword123")
    .WithSSL(silo.GetValue<bool>("UseSSL"))
    .Build());
builder.Services.AddSingleton<IMongoClient>(_ => new MongoClient(
    mongo["ConnectionString"] ?? "mongodb://labadmin:labpassword123@localhost:27017/?authSource=admin"));
builder.Services.AddSingleton(serviceProvider => serviceProvider.GetRequiredService<IMongoClient>()
    .GetDatabase(mongo["Database"] ?? "task2files")
    .GetCollection<FileRecord>(mongo["Collection"] ?? "files"));
builder.Services.AddSingleton<IFileStore, FileStore>();

builder.Services.AddControllers();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseAuthorization();

app.MapControllers();

app.Run();