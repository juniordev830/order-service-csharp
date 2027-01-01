using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace OrderService;

/// <summary>Explicitly loopback-only, single-operator HTTP adapter for the in-memory domain.</summary>
public static class OrderHttpApi
{
    public sealed record CreateOrderRequest(string? OrderId, string? CustomerName, decimal TotalAmount);
    public sealed record StatusRequest(string? NextStatus, string? ExpectedStatus);

    private static bool ValidToken(string? token) => token is { Length: >= 32 and <= 128 }
        && token.All(c => c is >= '!' and <= '~');

    private static bool ValidId(string? value) => value is { Length: >= 1 and <= OrderRepository.MaxOrderIdLength }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static readonly string[] OrderListParameters = { "status", "page", "pageSize", "minAmount", "maxAmount" };

    // Restrict to at most 28 digits to avoid Decimal.TryParse silently
    // rounding an overly precise boundary. Accept only invariant decimal text.
    private static bool TryAmountBound(string? text, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrEmpty(text) || text.Length > 29 ||
            text[0] == '.' || text[^1] == '.' ||
            text.Count(c => c == '.') > 1 ||
            text.Any(c => !char.IsAsciiDigit(c) && c != '.') ||
            text.Count(char.IsAsciiDigit) > 28)
            return false;
        return decimal.TryParse(text, NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out amount);
    }

    private static readonly JsonSerializerOptions InputOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    // Flat request DTOs: reject ambiguous aliases before deserializing, while
    // reading only through Kestrel's 16 KiB bounded request stream.
    private static async Task<(T? Value, IResult? Failure)> ReadRequest<T>(HttpContext context) where T : class
    {
        if (!context.Request.HasJsonContentType()
            || !MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var mediaType)
            || (mediaType.Charset.HasValue && !mediaType.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
            return (null, Error(415, "unsupported_media_type"));
        if (context.Request.ContentLength > 16 * 1024)
        {
            context.Response.Headers.Connection = "close";
            return (null, Error(413, "request_too_large"));
        }
        try
        {
            using var document = await JsonDocument.ParseAsync(context.Request.Body,
                cancellationToken: context.RequestAborted);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return (null, Error(400, "invalid_request"));
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
                if (!names.Add(property.Name))
                    return (null, Error(400, "duplicate_field"));
            var value = document.RootElement.Deserialize<T>(InputOptions);
            return value is null ? (null, Error(400, "invalid_request")) : (value, null);
        }
        catch (JsonException) { return (null, Error(400, "invalid_request")); }
        // JsonDocument decodes property names lazily. Malformed UTF-8 or
        // unpaired escaped surrogate code units may surface as
        // InvalidOperationException when reading a name or string value.
        catch (InvalidOperationException) { return (null, Error(400, "invalid_request")); }
    }

    private static IResult Error(int status, string code) => Results.Json(new { error = code }, statusCode: status);

    public static WebApplication Create(OrderRepository repository, string token, int port)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (!ValidToken(token)) throw new ArgumentException("Invalid local token.", nameof(token));
        if (port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        byte[] expectedDigest = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            EnvironmentName = Environments.Production
        });
        // Do not let environment/appsettings inject additional Kestrel endpoints.
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders(); // Avoid logging customer names, order IDs or authorization.
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, port);
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 16 * 1024;
        });
        builder.Services.AddSingleton(_ => new OrderCommandProcessor(repository));
        builder.Services.AddHostedService(services => services.GetRequiredService<OrderCommandProcessor>());
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow);
        var app = builder.Build();
        var commands = app.Services.GetRequiredService<OrderCommandProcessor>();
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            // Reject browser DNS rebinding and any configured non-loopback listener.
            if (context.Connection.LocalIpAddress is not { } local || !IPAddress.IsLoopback(local)
                || context.Request.Host.Host != "127.0.0.1")
            {
                await Error(400, "invalid_host").ExecuteAsync(context);
                return;
            }
            var values = context.Request.Headers.Authorization;
            if (values.Count != 1 || values[0] is not { } auth || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                || !ValidToken(auth[7..]) || !CryptographicOperations.FixedTimeEquals(
                    SHA256.HashData(Encoding.UTF8.GetBytes(auth[7..])), expectedDigest))
            {
                context.Response.Headers.WWWAuthenticate = "Bearer";
                await Error(401, "unauthorized").ExecuteAsync(context);
                return;
            }
            try { await next(context); }
            catch (BadHttpRequestException error) when (!context.Response.HasStarted)
            {
                if (error.StatusCode == 413) context.Response.Headers.Connection = "close";
                await Error(error.StatusCode, "invalid_request").ExecuteAsync(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            catch (Exception) when (!context.Response.HasStarted)
            { await Error(500, "internal_error").ExecuteAsync(context); }
        });

        app.MapPost("/orders", async (HttpContext context) =>
        {
            var input = await ReadRequest<CreateOrderRequest>(context);
            if (input.Failure is not null) return input.Failure;
            var request = input.Value!;
            if (!ValidId(request.OrderId) || request.CustomerName is not { Length: >= 1 and <= OrderRepository.MaxCustomerNameLength })
                return Error(400, "invalid_order");
            try
            {
                var receipt = await commands.CreateAsync(new Order(request.OrderId!, request.CustomerName, request.TotalAmount, "PENDING"), context.RequestAborted);
                return Results.Created($"/orders/{receipt.Order.OrderId}", receipt);
            }
            catch (OrderQueueUnavailableException) { return Error(503, "command_queue_unavailable"); }
            catch (OrderCapacityExceededException) { return Error(507, "order_catalog_full"); }
            catch (ArgumentException) { return Error(400, "invalid_order"); }
            catch (InvalidOperationException) { return Error(409, "order_exists"); }
        });
        app.MapGet("/orders/{id}", (string id) =>
        {
            if (!ValidId(id)) return Error(400, "invalid_id");
            var order = repository.GetOrderWithHistory(id);
            return order is null ? Error(404, "order_not_found") : Results.Ok(order);
        });
        app.MapPatch("/orders/{id}/status", async (string id, HttpContext context) =>
        {
            var input = await ReadRequest<StatusRequest>(context);
            if (input.Failure is not null) return input.Failure;
            var request = input.Value!;
            if (!ValidId(id) || request.NextStatus is not { Length: >= 1 and <= OrderRepository.MaxStatusLength }
                || request.ExpectedStatus is not { Length: >= 1 and <= OrderRepository.MaxStatusLength })
                return Error(400, "invalid_status");
            try { return Results.Ok(await commands.TransitionAsync(id, request.NextStatus, request.ExpectedStatus, context.RequestAborted)); }
            catch (OrderQueueUnavailableException) { return Error(503, "command_queue_unavailable"); }
            catch (ArgumentException) { return Error(400, "invalid_status"); }
            catch (KeyNotFoundException) { return Error(404, "order_not_found"); }
            catch (InvalidOperationException) { return Error(409, "status_conflict"); }
        });
        // Aggregate without serializing any customer, ID, or history fields.
        app.MapGet("/summary/orders", (HttpContext context) =>
        {
            if (context.Request.Query.Count != 0) return Error(400, "invalid_filter");
            try { return Results.Ok(OrderFinancials.Summarize(repository)); }
            catch (OverflowException) { return Error(422, "amount_overflow"); }
        });
        app.MapGet("/summary/orders/counts", (HttpContext context) =>
        {
            if (context.Request.Query.Count != 0) return Error(400, "invalid_filter");
            return Results.Ok(OrderFinancials.CountByStatus(repository));
        });
        app.MapGet("/summary/orders/counts/as-of", (HttpContext context) =>
        {
            var query = context.Request.Query;
            string[] formats = { "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'" };
            if (query.Count != 1 || !query.TryGetValue("at", out var values) ||
                values.Count != 1 || values[0] is not { Length: >= 20 and <= 28 } text ||
                text.EndsWith(".Z", StringComparison.Ordinal) ||
                !DateTimeOffset.TryParseExact(text, formats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var reference))
                return Error(400, "invalid_filter");
            return Results.Ok(repository.CountByStatusAt(reference));
        });
        app.MapGet("/orders", (HttpContext context) =>
        {
            // A misspelled filter must never silently turn into an unfiltered
            // catalogue response. Query keys retain case-insensitive binding.
            var query = context.Request.Query;
            foreach (var parameter in query)
                if (parameter.Value.Count != 1 ||
                    !OrderListParameters.Contains(parameter.Key, StringComparer.OrdinalIgnoreCase))
                    return Error(400, "invalid_filter");

            var status = query.TryGetValue("status", out var statuses) ? statuses[0] : null;
            if (status is { Length: > OrderRepository.MaxStatusLength } ||
                (query.ContainsKey("status") && string.IsNullOrWhiteSpace(status)))
                return Error(400, "invalid_filter");

            int page = 0, pageSize = 20;
            if ((query.TryGetValue("page", out var pages) &&
                    !int.TryParse(pages[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out page)) ||
                (query.TryGetValue("pageSize", out var sizes) &&
                    !int.TryParse(sizes[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out pageSize)))
                return Error(400, "invalid_filter");

            bool hasMinimum = query.TryGetValue("minAmount", out var minimums);
            bool hasMaximum = query.TryGetValue("maxAmount", out var maximums);
            decimal minimum = 0m, maximum = 0m;
            if (hasMinimum != hasMaximum ||
                (hasMinimum && (!TryAmountBound(minimums[0], out minimum) ||
                    !TryAmountBound(maximums[0], out maximum) || minimum > maximum)))
                return Error(400, "invalid_filter");

            try
            {
                return Results.Ok(hasMinimum
                    ? OrderInsights.QueryByAmount(repository, minimum, maximum, status, page, pageSize)
                    : OrderInsights.Query(repository, status, page, pageSize));
            }
            catch (ArgumentException) { return Error(400, "invalid_filter"); }
            catch (OverflowException) { return Error(422, "amount_overflow"); }
        });
        return app;
    }
}
