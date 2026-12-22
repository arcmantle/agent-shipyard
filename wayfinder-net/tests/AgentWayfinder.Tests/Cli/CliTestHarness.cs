using System.CommandLine;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Daemon;

namespace AgentWayfinder.Tests.Cli;

internal sealed class CliTestWorkspace : IDisposable
{
	public CliTestWorkspace()
	{
		Root = Path.Combine(
			AppContext.BaseDirectory,
			"cli-tests",
			Guid.NewGuid().ToString("N")[..8]);
		Directory.CreateDirectory(Root);
	}

	public string Root { get; }

	public string DatabasePath => Path.Combine(Root, "test-graph.db");

	public string WriteFile(string relativePath, string content)
	{
		var fullPath = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
		var parent = Path.GetDirectoryName(fullPath);
		if (!string.IsNullOrEmpty(parent))
		{
			Directory.CreateDirectory(parent);
		}
		File.WriteAllText(fullPath, content);
		return fullPath;
	}

	public void SeedTypeScriptSample()
	{
		WriteFile("package.json", """{"name":"cli-sample","type":"module"}""");
		WriteFile(
			"src/auth.ts",
			"""
			import { verifyToken } from './token';

			export function validateRequest(rawToken: string): boolean {
				return verifyToken(rawToken);
			}
			""");
		WriteFile(
			"src/token.ts",
			"""
			export function verifyToken(token: string): boolean {
				return token.length > 0;
			}
			""");
	}

	public void Dispose()
	{
		var resolvedSocket = IndexerSocketPath.Resolve(Root);
		IndexerControlServer.TryDeleteSocketFile(resolvedSocket);

		if (Directory.Exists(Root))
		{
			try
			{
				Directory.Delete(Root, recursive: true);
			}
			catch (IOException)
			{
				// Best-effort cleanup.
			}
		}
	}
}

internal sealed record CliRunResult(int ExitCode, string Stdout, string Stderr);

internal static class CliTestHarness
{
	public static async Task<CliRunResult> InvokeAsync(
		string[] args,
		HttpMessageHandler? httpMessageHandler = null,
		string? stdinText = null,
		CancellationToken cancellationToken = default)
	{
		using var stdout = new StringWriter();
		using var stderr = new StringWriter();
		using var stdin = new StringReader(stdinText ?? string.Empty);
		var io = new CliIo(stdout, stderr, stdin);

		var root = new RootCommand("Agent Wayfinder Test Root");
		CliCommands.RegisterCoreCommands(root, io, httpMessageHandler);

		var parseResult = root.Parse(args);
		var exitCode = await parseResult.InvokeAsync(
			new InvocationConfiguration
			{
				Output = stdout,
				Error = stderr,
			},
			cancellationToken).ConfigureAwait(false);

		return new CliRunResult(exitCode, stdout.ToString(), stderr.ToString());
	}
}

internal sealed class StubOllamaEmbeddingHandler : HttpMessageHandler
{
	protected override async Task<HttpResponseMessage> SendAsync(
		HttpRequestMessage request,
		CancellationToken cancellationToken)
	{
		var body = request.Content is not null
			? await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)
			: string.Empty;

		using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
		var inputs = new List<string>();
		if (doc.RootElement.TryGetProperty("input", out var inputProp) &&
			inputProp.ValueKind == JsonValueKind.Array)
		{
			foreach (var item in inputProp.EnumerateArray())
			{
				inputs.Add(item.GetString() ?? string.Empty);
			}
		}
		if (inputs.Count == 0)
		{
			inputs.Add(string.Empty);
		}

		var embeddings = new float[inputs.Count][];
		for (var i = 0; i < inputs.Count; i++)
		{
			var text = inputs[i];
			var isToken = text.Contains("token", StringComparison.OrdinalIgnoreCase) ||
				text.Contains("verify", StringComparison.OrdinalIgnoreCase);
			var isAuth = text.Contains("auth", StringComparison.OrdinalIgnoreCase) ||
				text.Contains("validate", StringComparison.OrdinalIgnoreCase);

			embeddings[i] = isToken && !isAuth
				? [0.1f, 0.99f, 0.05f, 0.05f]
				: isAuth
					? [0.99f, 0.1f, 0.05f, 0.05f]
					: [0.5f, 0.5f, 0.5f, 0.5f];
		}

		var jsonBuilder = new StringBuilder();
		jsonBuilder.Append("{\"embeddings\":[");
		for (var i = 0; i < embeddings.Length; i++)
		{
			if (i > 0)
			{
				jsonBuilder.Append(',');
			}
			jsonBuilder.Append('[');
			for (var j = 0; j < embeddings[i].Length; j++)
			{
				if (j > 0)
				{
					jsonBuilder.Append(',');
				}
				jsonBuilder.Append(embeddings[i][j].ToString("G", CultureInfo.InvariantCulture));
			}
			jsonBuilder.Append(']');
		}
		jsonBuilder.Append("]}");

		return new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = new StringContent(jsonBuilder.ToString(), Encoding.UTF8, "application/json"),
		};
	}
}
