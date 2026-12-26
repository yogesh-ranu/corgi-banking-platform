using System.Text;
using System.Diagnostics;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.AddNeobankData(config.GetConnectionString("Neobank"));
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<DbExceptionHandler>();
builder.Services.AddSingleton<SignatureVerifier>();
builder.Services.AddSingleton<ICardIssuer, FakeCardIssuer>();
builder.Services.AddHttpClient();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = "neobank",
        ValidAudience = "neobank",
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["Jwt:Key"]!)),
        RoleClaimType = "role",
        NameClaimType = "sub"
    };
});
builder.Services.AddAuthorization();

var app = builder.Build();

app.UseSwagger(options =>
{
    options.RouteTemplate = "swagger/{documentName}/swagger.json";
});
app.UseSwaggerUI(options =>
{
    options.RoutePrefix = "swagger";
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Neobank API v1");
});

app.UseExceptionHandler();
app.Use(async (ctx, next) =>
{
    var id = ctx.Request.Headers["X-Correlation-ID"].FirstOrDefault() ?? Guid.NewGuid().ToString("N");
    ctx.Response.Headers["X-Correlation-ID"] = id;
    using (app.Logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
        await next();
});
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// app.Lifetime.ApplicationStarted.Register(() =>
// {
//     try
//     {
//         Process.Start(new ProcessStartInfo
//         {
//             FileName = "http://localhost:5080/swagger",
//             UseShellExecute = true
//         });
//     }
//     catch (Exception ex)
//     {
//         app.Logger.LogWarning(ex, "Unable to open Swagger in a browser.");
//     }
// });

app.Run();
