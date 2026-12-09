using System.Text;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.TestHost;

/// <summary>
/// A fake login for the authenticated test host. The bearer token is <c>test.</c> and the base64url text of a JSON object with
/// <c>tenant</c>, <c>subject</c> and an optional <c>displayName</c>. There is no secret and no check of a real credential:
/// the test host listens on a loopback address only, and no product package contains it.
/// </summary>
internal sealed class TestTokenAuthProvider : IAuthProvider
{
	public const string Prefix = "test.";

	public object Metadata => new { provider = "test-token" };

	public bool RequiresLoopback => true;

	public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context)
	{
		var header = context.Request.Headers.Authorization.ToString();
		const string scheme = "Bearer ";
		if (!header.StartsWith(scheme + Prefix, StringComparison.Ordinal))
		{
			return ValueTask.FromResult<ApiIdentity?>(null);
		}

		try
		{
			var payload = Convert.FromBase64String(PadBase64(header[(scheme.Length + Prefix.Length)..]));
			using var document = JsonDocument.Parse(Encoding.UTF8.GetString(payload));
			var root = document.RootElement;
			var tenant = root.GetProperty("tenant").GetString();
			var subject = root.GetProperty("subject").GetString();
			var displayName = root.TryGetProperty("displayName", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
			return ValueTask.FromResult(string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(subject)
				? null
				: new ApiIdentity(tenant, subject, displayName));
		}
		catch (Exception exception) when (exception is FormatException or JsonException or KeyNotFoundException or InvalidOperationException)
		{
			return ValueTask.FromResult<ApiIdentity?>(null);
		}
	}

	private static string PadBase64(string base64Url)
	{
		var text = base64Url.Replace('-', '+').Replace('_', '/');
		return text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=');
	}
}
