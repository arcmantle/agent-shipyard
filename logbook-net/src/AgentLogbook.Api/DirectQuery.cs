using System.Text.Json;
using AgentLogbook.Api.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using AgentLogbook.Storage;

namespace AgentLogbook.Api;

/// <summary>
/// The direct query endpoint of the Local API host: <c>POST /direct-query</c> with <c>{"statement":"..."}</c> runs one read-only
/// statement and returns <c>{"rows":[{"column":value}]}</c>. A failure returns <c>{"error":{"message":"...","sqlState":"..."}}</c>.
/// <see cref="ApiHost"/> maps the endpoint only for loopback local auth, so a deployment has no such route.
/// </summary>
internal static class DirectQuery
{
	public const string Path = "/direct-query";

	public static void Map(IEndpointRouteBuilder endpoints, IAuthProvider authProvider, IDirectQueryStore store)
	{
		// The explicit delegate type keeps the route on the IResult overload; a bare lambda would bind to RequestDelegate and drop the result.
		Func<HttpContext, Task<IResult>> handler = context => RunAsync(context, authProvider, store);
		endpoints.MapPost(Path, handler);
	}

	private static async Task<IResult> RunAsync(HttpContext context, IAuthProvider authProvider, IDirectQueryStore store)
	{
		if (await authProvider.AuthenticateAsync(context) is null)
		{
			return Failure(StatusCodes.Status401Unauthorized, "Invalid or expired bearer token.", null);
		}
		// A browser page can send a text/plain POST to a loopback address without a preflight, and DNS rebinding changes the Host.
		// Requiring JSON forces a preflight that the host never allows, and only loopback host names are accepted.
		if (!context.Request.HasJsonContentType())
		{
			return Failure(StatusCodes.Status415UnsupportedMediaType, "The request content type must be application/json.", null);
		}

		if (!IsLoopbackHost(context.Request.Host.Host))
		{
			return Failure(StatusCodes.Status403Forbidden, "The direct query endpoint accepts loopback host names only.", null);
		}

		string? statement;
		try
		{
			using var body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
			statement = body.RootElement.ValueKind == JsonValueKind.Object
				&& body.RootElement.TryGetProperty("statement", out var value)
				&& value.ValueKind == JsonValueKind.String
					? value.GetString()
					: null;
		}
		catch (JsonException)
		{
			statement = null;
		}

		if (string.IsNullOrWhiteSpace(statement))
		{
			return Failure(StatusCodes.Status400BadRequest, "The request body must be a JSON object with a non-empty string field \"statement\".", null);
		}

		try
		{
			var rows = await store.RunAsync(statement, context.RequestAborted);
			return Results.Content(Serialize(rows), "application/json");
		}
		catch (DirectQueryException exception)
		{
			return Failure(StatusCodes.Status400BadRequest, exception.Message, exception.SqlState);
		}
		catch (DirectQueryTimeoutException exception)
		{
			return Failure(StatusCodes.Status408RequestTimeout, exception.Message, null);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(StatusCodes.Status500InternalServerError, exception.Message, null);
		}
	}

	private static bool IsLoopbackHost(string host) =>
		host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
		|| (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var address) && System.Net.IPAddress.IsLoopback(address));

	private static string Serialize(IReadOnlyList<DirectQueryRow> rows)
	{
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			writer.WriteStartObject();
			writer.WriteStartArray("rows");
			foreach (var row in rows)
			{
				writer.WriteStartObject();
				foreach (var (name, value) in row.Columns)
				{
					writer.WritePropertyName(name);
					JsonSerializer.Serialize(writer, value);
				}

				writer.WriteEndObject();
			}

			writer.WriteEndArray();
			writer.WriteEndObject();
		}

		return System.Text.Encoding.UTF8.GetString(stream.ToArray());
	}

	private static IResult Failure(int statusCode, string message, string? sqlState) =>
		Results.Json(new { error = new { message, sqlState } }, statusCode: statusCode);
}
