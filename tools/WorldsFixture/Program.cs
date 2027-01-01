using System.Net;
using MediaEngine.Application.Worlds;
using WorldsFixture;

var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
{
    EnvironmentName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? Environments.Production,
});
if (!builder.Environment.IsDevelopment()
    || Environment.GetEnvironmentVariable("WORLDS_FIXTURE_KEY") is not { } encoded
    || Convert.FromBase64String(encoded) is not { Length: 32 } key)
{
    throw new InvalidOperationException("Only available in Development with a per-run 32-byte fixture key.");
}

builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 5197));
builder.Services.AddRouting();
var app = builder.Build();
var fixture = new Fixture(TimeProvider.System, key);
fixture.Seed();

app.Use(async (context, next) =>
{
    var request = context.Request;
    if (request.Host.Value != "127.0.0.1:5197" || request.QueryString.HasValue
        || (request.Method == "POST" && request.Headers.Origin != "http://127.0.0.1:5197"))
    {
        context.Response.StatusCode = 403;
        return;
    }

    var headers = context.Response.Headers;
    headers.CacheControl = "no-store";
    headers["Referrer-Policy"] = "no-referrer";
    headers["Content-Security-Policy"] = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
    headers.XContentTypeOptions = "nosniff";
    await next();
});

static IResult Asset(string file, string mime) =>
    Results.File(Path.Combine(AppContext.BaseDirectory, "wwwroot", file), mime);
app.MapGet("/", () => Asset("index.html", "text/html; charset=utf-8"));
app.MapGet("/worlds/open", () => Asset("index.html", "text/html; charset=utf-8"));
app.MapGet("/fixture.js", () => Asset("fixture.js", "text/javascript; charset=utf-8"));
app.MapGet("/fixture.css", () => Asset("fixture.css", "text/css"));
app.MapGet("/tokens.css", () => Asset("tokens.css", "text/css"));
app.MapPost("/session", () =>
{
    lock (fixture)
    {
        return Results.Ok(fixture.State());
    }
});

app.MapPost("/action", (Command command) =>
{
    lock (fixture)
    {
        if (command.Session != fixture.Session)
        {
            return Results.Conflict();
        }
        var lookup = new WorldsLookup(command.Medium, command.Reference);
        return command.Action switch
        {
            "switch" when fixture.Switch(command.Profile) => Results.Ok(fixture.State()),
            "open" => Results.Ok(fixture.Open(lookup)),
            "begin" when fixture.Begin(command.PersonaId, lookup, command.Date) is { } offer => Results.Ok(offer),
            "approve" when fixture.Approve(command.Nonce, command.PersonaId, command.Ticket) is { } proof =>
                Results.Ok(new { proof }),
            "cancel" when fixture.Cancel(command.Nonce) => Results.Ok(new { }),
            _ => Results.BadRequest()
        };
    }
});
app.Run();

internal sealed record Command(string Action, Guid Session, string Medium = "", string Reference = "",
    Guid PersonaId = default, DateOnly Date = default, Guid Ticket = default, Guid Nonce = default, string? Profile = null);
