using Aspose.Gis;
using Aspose.Gis.Geometries;
using Aspose.Gis.Rendering;
using Aspose.Gis.SpatialReferencing;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// ============================================================
// ALIGIS API
// ASP.NET CORE WEB API + ASPOSE.GIS
// Tek dosyalı GIS API örneği
// ============================================================

// ------------------------------------------------------------
// 1. SWAGGER, LOGGING VE JWT
// ------------------------------------------------------------

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Logging.AddConsole();

string jwtKey = builder.Configuration["Jwt:Key"]
    ?? throw new InvalidOperationException("JWT anahtarı eksik.");

string jwtIssuer = builder.Configuration["Jwt:Issuer"]
    ?? throw new InvalidOperationException("JWT Issuer eksik.");

string jwtAudience = builder.Configuration["Jwt:Audience"]
    ?? throw new InvalidOperationException("JWT Audience eksik.");

if (Encoding.UTF8.GetByteCount(jwtKey) < 32)
{
    throw new InvalidOperationException(
        "JWT anahtarı en az 32 byte olmalıdır.");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters =
            new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,

                ValidIssuer = jwtIssuer,
                ValidAudience = jwtAudience,

                IssuerSigningKey =
                    new SymmetricSecurityKey(
                        Encoding.UTF8.GetBytes(jwtKey))
            };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

// ------------------------------------------------------------
// 2. DOSYA DEPOLAMA
// ------------------------------------------------------------

string storagePath = Path.Combine(
    app.Environment.ContentRootPath,
    "GisStorage");

Directory.CreateDirectory(storagePath);

// Güvenli dosya yolu üretir.
string GetPath(string fileName)
{
    if (string.IsNullOrWhiteSpace(fileName))
        throw new ArgumentException("Dosya adı boş olamaz.");

    if (fileName != Path.GetFileName(fileName))
        throw new ArgumentException("Geçersiz dosya yolu.");

    if (fileName.Contains(".."))
        throw new ArgumentException("Geçersiz dosya adı.");

    return Path.Combine(storagePath, fileName);
}

// ------------------------------------------------------------
// 3. GIS FORMAT SÜRÜCÜLERİ
// ------------------------------------------------------------

FileDriver GetVectorDriver(string format)
{
    return format.Trim().ToLowerInvariant() switch
    {
        "geojson" => Drivers.GeoJson,
        "shapefile" => Drivers.Shapefile,
        "shp" => Drivers.Shapefile,
        "kml" => Drivers.Kml,
        "gml" => Drivers.Gml,
        "gpx" => Drivers.Gpx,
        "topojson" => Drivers.TopoJson,
        "csv" => Drivers.Csv,
        "osm" => Drivers.OsmXml,

        _ => throw new ArgumentException(
            "Desteklenmeyen GIS formatı.")
    };
}

string GetExtension(string format)
{
    return format.ToLowerInvariant() switch
    {
        "geojson" => ".geojson",
        "shapefile" or "shp" => ".shp",
        "kml" => ".kml",
        "gml" => ".gml",
        "gpx" => ".gpx",
        "topojson" => ".json",
        "csv" => ".csv",
        "osm" => ".osm",

        _ => throw new ArgumentException(
            "Desteklenmeyen çıktı formatı.")
    };
}

// ------------------------------------------------------------
// 4. GEOMETRİ YARDIMCI FONKSİYONLARI
// ------------------------------------------------------------

Geometry ParseGeometry(string wkt)
{
    if (string.IsNullOrWhiteSpace(wkt))
        throw new ArgumentException("WKT boş olamaz.");

    var geometry = Geometry.FromText(wkt);

    if (!geometry.IsValid)
        throw new ArgumentException("Geometri geçersiz.");

    return geometry;
}

// ------------------------------------------------------------
// API ROUTE
// ------------------------------------------------------------

var api = app.MapGroup("/api/gis")
    .WithTags("AliGis API")
    .RequireAuthorization();

// ------------------------------------------------------------
// 5. GIS DOSYASI YÜKLEME
// ------------------------------------------------------------

api.MapPost("/upload", async (IFormFile file) =>
{
    if (file.Length == 0)
        return Results.BadRequest("Dosya boş.");

    if (file.Length > 20 * 1024 * 1024)
        return Results.BadRequest(
            "Maksimum dosya boyutu 20 MB.");

    string extension = Path.GetExtension(file.FileName)
        .ToLowerInvariant();

    string[] allowed =
    {
        ".geojson",
        ".json",
        ".shp",
        ".shx",
        ".dbf",
        ".prj",
        ".kml",
        ".gml",
        ".gpx",
        ".csv",
        ".osm",
        ".tif",
        ".tiff"
    };

    if (!allowed.Contains(extension))
        return Results.BadRequest(
            "Desteklenmeyen dosya uzantısı.");

    string fileName =
        $"{Guid.NewGuid():N}{extension}";

    string path = GetPath(fileName);

    await using var stream = File.Create(path);

    await file.CopyToAsync(stream);

    return Results.Ok(new
    {
        Success = true,
        FileName = fileName,
        Size = file.Length
    });
})
.DisableAntiforgery();

// ------------------------------------------------------------
// 6. GIS DOSYASI OKUMA
// ------------------------------------------------------------

api.MapGet("/vector/read", (
    string fileName,
    string format) =>
{
    try
    {
        using var layer = VectorLayer.Open(
            GetPath(fileName),
            GetVectorDriver(format));

        var features = layer
            .Take(1000)
            .Select(feature => new
            {
                Geometry = feature.Geometry?.AsText()
            })
            .ToList();

        return Results.Ok(new
        {
            Count = layer.Count,

            GeometryType =
                layer.GeometryType.ToString(),

            Epsg =
                layer.SpatialReferenceSystem?.EpsgCode,

            Features = features
        });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

// ------------------------------------------------------------
// 7. GIS FORMAT DÖNÜŞTÜRME
// ------------------------------------------------------------

api.MapPost("/vector/convert", (
    ConvertRequest request) =>
{
    try
    {
        string source = GetPath(request.FileName);

        string outputName =
            $"{Guid.NewGuid():N}" +
            GetExtension(request.TargetFormat);

        string destination = GetPath(outputName);

        VectorLayer.Convert(
            source,
            GetVectorDriver(request.SourceFormat),
            destination,
            GetVectorDriver(request.TargetFormat));

        return Results.Ok(new
        {
            Success = true,
            Source = request.FileName,
            Output = outputName
        });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

// ------------------------------------------------------------
// 8. GEOMETRİ ANALİZİ
// ------------------------------------------------------------

api.MapPost("/geometry/analyze", (
    WktRequest request) =>
{
    try
    {
        var geometry = ParseGeometry(request.Wkt);

        return Results.Ok(new
        {
            Type = geometry.GeometryType.ToString(),

            IsValid = geometry.IsValid,

            IsSimple = geometry.IsSimple,

            IsEmpty = geometry.IsEmpty,

            HasZ = geometry.HasZ,

            HasM = geometry.HasM,

            Area = geometry.GetArea(),

            Wkt = geometry.AsText()
        });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

// ------------------------------------------------------------
// 9. SPATIAL ANALYSIS
// ------------------------------------------------------------

api.MapPost("/geometry/spatial", (
    SpatialRequest request) =>
{
    try
    {
        var first = ParseGeometry(request.FirstWkt);
        var second = ParseGeometry(request.SecondWkt);

        return Results.Ok(new
        {
            Intersects = first.Intersects(second),

            Contains = first.Contains(second),

            Within = first.Within(second),

            Touches = first.Touches(second),

            Overlaps = first.Overlaps(second),

            Disjoint = first.Disjoint(second),

            Crosses = first.Crosses(second),

            Distance = first.GetDistanceTo(second)
        });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

// ------------------------------------------------------------
// 10. BUFFER
// ------------------------------------------------------------

api.MapPost("/geometry/buffer", (
    BufferRequest request) =>
{
    try
    {
        if (!double.IsFinite(request.Distance) ||
            request.Distance < 0)
        {
            return Results.BadRequest(
                "Geçersiz buffer mesafesi.");
        }

        var geometry = ParseGeometry(request.Wkt);

        var buffer = geometry.GetBuffer(
            request.Distance,
            16);

        return Results.Ok(new
        {
            Operation = "Buffer",
            Distance = request.Distance,
            Wkt = buffer.AsText()
        });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

// ------------------------------------------------------------
// 11. UNION, INTERSECTION, DIFFERENCE
// ------------------------------------------------------------

api.MapPost("/geometry/process", (
    ProcessRequest request) =>
{
    try
    {
        var first = ParseGeometry(request.FirstWkt);
        var second = ParseGeometry(request.SecondWkt);

        var result = request.Operation
            .ToLowerInvariant() switch
        {
            "union" => first.Union(second),

            "intersection" =>
                first.Intersection(second),

            "difference" =>
                first.Difference(second),

            _ => throw new ArgumentException(
                "Geçersiz geometri işlemi.")
        };

        return Results.Ok(new
        {
            Operation = request.Operation,
            Wkt = result.AsText()
        });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

// ------------------------------------------------------------
// 12. KOORDİNAT DÖNÜŞÜMÜ
// EPSG:4326 <-> EPSG:3857
// ------------------------------------------------------------

api.MapPost("/coordinates/transform", (
    CoordinateRequest request) =>
{
    try
    {
        var geometry = ParseGeometry(request.Wkt);

        SpatialReferenceSystem source =
            request.SourceEpsg switch
            {
                4326 => SpatialReferenceSystem.Wgs84,
                3857 => SpatialReferenceSystem.WebMercator,

                _ => throw new ArgumentException(
                    "Kaynak EPSG desteklenmiyor.")
            };

        SpatialReferenceSystem target =
            request.TargetEpsg switch
            {
                4326 => SpatialReferenceSystem.Wgs84,
                3857 => SpatialReferenceSystem.WebMercator,

                _ => throw new ArgumentException(
                    "Hedef EPSG desteklenmiyor.")
            };

        var transformation =
            new SpatialReferenceSystemTransformation(
                source,
                target);

        var result = transformation.Transform(geometry);

        return Results.Ok(new
        {
            SourceEpsg = request.SourceEpsg,
            TargetEpsg = request.TargetEpsg,
            Wkt = result.AsText()
        });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

// ------------------------------------------------------------
// 13. HARİTA OLUŞTURMA
// PNG, SVG, JPEG, BMP
// ------------------------------------------------------------

api.MapGet("/map/render", (
    string fileName,
    string format,
    string output = "png") =>
{
    try
    {
        output = output.ToLowerInvariant();

        var renderer = output switch
        {
            "png" => Renderers.Png,
            "svg" => Renderers.Svg,
            "jpg" => Renderers.Jpeg,
            "bmp" => Renderers.Bmp,

            _ => throw new ArgumentException(
                "Geçersiz çıktı formatı.")
        };

        string outputName =
            $"{Guid.NewGuid():N}.{output}";

        string outputPath = GetPath(outputName);

        using (var map = new Map(800, 600))
        {
            map.Add(VectorLayer.Open(
                GetPath(fileName),
                GetVectorDriver(format)));

            map.Render(outputPath, renderer);
        }

        string contentType = output switch
        {
            "png" => "image/png",
            "svg" => "image/svg+xml",
            "jpg" => "image/jpeg",
            "bmp" => "image/bmp",
            _ => "application/octet-stream"
        };

        return Results.File(
            outputPath,
            contentType,
            outputName);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

// ------------------------------------------------------------
// 14. GEOTIFF RASTER ANALİZİ
// ------------------------------------------------------------

api.MapGet("/raster/info", (
    string fileName) =>
{
    try
    {
        using var raster =
            Drivers.GeoTiff.OpenLayer(
                GetPath(fileName));

        var bands = Enumerable.Range(
            0,
            raster.BandCount)
            .Select(index => new
            {
                Index = index,

                DataType =
                    raster.GetBand(index)
                        .DataType.ToString()
            })
            .ToList();

        return Results.Ok(new
        {
            Width = raster.Width,

            Height = raster.Height,

            BandCount = raster.BandCount,

            Epsg =
                raster.SpatialReferenceSystem?.EpsgCode,

            CellSize = raster.CellSize.ToString(),

            Bands = bands
        });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

// ------------------------------------------------------------
// 15. RASTER HÜCRE DEĞERİ OKUMA
// ------------------------------------------------------------

api.MapGet("/raster/cell", (
    string fileName,
    int x,
    int y) =>
{
    try
    {
        using var raster =
            Drivers.GeoTiff.OpenLayer(
                GetPath(fileName));

        if (x < 0 || y < 0 ||
            x >= raster.Width ||
            y >= raster.Height)
        {
            return Results.BadRequest(
                "Raster koordinatları geçersiz.");
        }

        var values = raster.GetValues(x, y);

        return Results.Ok(new
        {
            X = x,
            Y = y,
            Values = Enumerable.Range(
                0,
                raster.BandCount)
                .Select(i => values[i])
                .ToArray()
        });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

// ------------------------------------------------------------
// 16. SPATIAL INDEX
// ------------------------------------------------------------

api.MapPost("/spatial-index/create", (
    IndexRequest request) =>
{
    try
    {
        using var layer = VectorLayer.Open(
            GetPath(request.FileName),
            GetVectorDriver(request.Format));

        string indexName =
            $"{Guid.NewGuid():N}.idx";

        layer.UseSpatialIndex(
            GetPath(indexName));

        return Results.Ok(new
        {
            Success = true,
            IndexFile = indexName
        });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

// ------------------------------------------------------------
// 17. DOSYA İNDİRME
// ------------------------------------------------------------

api.MapGet("/download/{fileName}", (
    string fileName) =>
{
    try
    {
        string path = GetPath(fileName);

        if (!File.Exists(path))
            return Results.NotFound();

        return Results.File(
            path,
            "application/octet-stream",
            fileName);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex.Message);
    }
});

// ------------------------------------------------------------
// 18. DESTEKLENEN FORMATLAR
// ------------------------------------------------------------

api.MapGet("/formats", () =>
{
    return Results.Ok(new
    {
        Vector = new[]
        {
            "GeoJSON",
            "Shapefile",
            "KML",
            "GML",
            "GPX",
            "TopoJSON",
            "CSV",
            "OSM"
        },

        Raster = new[]
        {
            "GeoTIFF"
        },

        Render = new[]
        {
            "PNG",
            "SVG",
            "JPEG",
            "BMP"
        },

        CoordinateSystems = new[]
        {
            "EPSG:4326",
            "EPSG:3857"
        }
    });
});

// ------------------------------------------------------------
// 19. VERİTABANI ENTEGRASYON DURUMU
// ------------------------------------------------------------

api.MapGet("/database/status", () =>
{
    return Results.Ok(new
    {
        PostGis = new
        {
            SupportedByAspose = true,
            Connected = false,
            Message = "PostGIS bağlantısı yapılandırılmadı."
        },

        SqlServer = new
        {
            SupportedByAspose = true,
            Connected = false,
            Message = "SQL Server bağlantısı yapılandırılmadı."
        }
    });
});

// ------------------------------------------------------------
// 20. XYZ TILES ENTEGRASYON DURUMU
// ------------------------------------------------------------

api.MapGet("/tiles/status", () =>
{
    return Results.Ok(new
    {
        Format = "XYZ",
        SupportedByAspose = true,
        Configured = false,
        Message = "XYZ sağlayıcısı yapılandırılmadı."
    });
});

// ------------------------------------------------------------
// 21. HEALTH CHECK
// ------------------------------------------------------------

app.MapGet("/health", () =>
{
    return Results.Ok(new
    {
        Application = "AliGisApi",
        Status = "Running",
        Timestamp = DateTimeOffset.UtcNow
    });
});

// ------------------------------------------------------------
// 22. UYGULAMAYI BAŞLAT
// ------------------------------------------------------------

app.Run();

// ============================================================
// REQUEST MODELLERİ
// Aynı Program.cs dosyasındadır.
// ============================================================

public sealed record WktRequest(
    string Wkt);

public sealed record SpatialRequest(
    string FirstWkt,
    string SecondWkt);

public sealed record BufferRequest(
    string Wkt,
    double Distance);

public sealed record ProcessRequest(
    string FirstWkt,
    string SecondWkt,
    string Operation);

public sealed record CoordinateRequest(
    string Wkt,
    int SourceEpsg,
    int TargetEpsg);

public sealed record ConvertRequest(
    string FileName,
    string SourceFormat,
    string TargetFormat);

public sealed record IndexRequest(
    string FileName,
    string Format);