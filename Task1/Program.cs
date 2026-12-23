using Microsoft.AspNetCore.Http.Features;
using Minio;

var builder = WebApplication.CreateBuilder(args);

var silo = builder.Configuration.GetSection("Silo");
var bucket = silo["Bucket"] ?? "task1-files";
var uploadLimitBytes = silo.GetValue<long>("UploadLimitBytes", 100 * 1024 * 1024);
const long multipartOverheadBytes = 1024 * 1024;

builder.WebHost.ConfigureKestrel(options =>
    options.Limits.MaxRequestBodySize = uploadLimitBytes + multipartOverheadBytes);
builder.Services.Configure<FormOptions>(options =>
    options.MultipartBodyLengthLimit = uploadLimitBytes + multipartOverheadBytes);

var minio = new MinioClient()
    .WithEndpoint(silo["Endpoint"] ?? "localhost:9000")
    .WithCredentials(silo["AccessKey"] ?? "labadmin", silo["SecretKey"] ?? "labpassword123")
    .WithSSL(silo.GetValue<bool>("UseSSL"))
    .Build();
builder.Services.AddSingleton<IMinioClient>(minio);

// Add services to the container.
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