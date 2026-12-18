using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Cli.Rendering;
using AgentLogbook.Mcp;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AgentLogbook.Cli.Tool;

/// <summary>
/// <c>alog tool</c> runs an MCP tool of agent-logbook from the command line, with the same name, the same JSON input and the same result as the MCP server.
/// It runs the server of <see cref="AgentLogbookMcp"/> in this process and calls it as an MCP client, so the command and the server share one code path.
/// The client offers no workspace roots, so the server uses the working directory as the workspace.
/// </summary>
internal static class ToolCommand
{
	public const string Name = "tool";

	private const string Usage =
		"""
		Usage:
		  alog tool --list                    List the tools with their descriptions.
		  alog tool <name> --schema           Show the input schema of a tool.
		  alog tool <name> [<json> | -]       Run a tool. The input is a JSON object, or - for the standard input. No input is {}.

		The names and the input are the same as in the MCP server. A read tool takes {"request":{"requests":[{...}, ...]}}: from 1 to 20 reads in one call, and the result has one item for each. A large result is written to a file in .agent-logbook/out/, and the output is the description of the file.
		""";

	public static async Task<int> RunAsync(
		string[] args,
		TextWriter stdout,
		TextWriter stderr,
		TextReader stdin,
		string workingDirectory,
		Func<string, string?> getEnvironmentVariable,
		CancellationToken cancellationToken)
	{
		if (args is [] or ["--help" or "-h"])
		{
			HumanConsole.WriteLine(args.Length == 0 ? stderr : stdout, Usage);
			return args.Length == 0 ? 1 : 0;
		}

		var list = args is ["--list"];
		if (!list && (args[0].StartsWith('-') || args.Length > 2 || args.Length == 2 && args[1] == "--list"))
		{
			return Fail(stderr, $"Unexpected argument. {Usage}");
		}

		var schema = args is [_, "--schema"];
		string input;
		try
		{
			input = list || schema || args.Length == 1 ? "{}" : args[1] == "-" ? await stdin.ReadToEndAsync(cancellationToken) : args[1];
		}
		catch (IOException exception)
		{
			return Fail(stderr, $"The input cannot be read. {exception.Message}");
		}

		JsonObject? arguments;
		try
		{
			arguments = JsonNode.Parse(input) as JsonObject;
		}
		catch (JsonException exception)
		{
			return Fail(stderr, $"The input is not valid JSON. {exception.Message}");
		}

		if (arguments is null)
		{
			return Fail(stderr, "The input must be a JSON object.");
		}

		var clientToServer = new Pipe();
		var serverToClient = new Pipe();
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		var server = AgentLogbookMcp.RunAsync(
			new AgentLogbookMcpOptions(workingDirectory, getEnvironmentVariable, CliApp.Version, ProjectIdentity: null, PersistConfirmations: true, ReadHostFolder: false, IncludeCodeModeTools: true),
			new ModelContextProtocol.Server.StreamServerTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream()),
			stop.Token);
		try
		{
			await using var client = await McpClient.CreateAsync(
				new StreamClientTransport(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream()),
				new McpClientOptions
				{
					ClientInfo = new Implementation { Name = CliApp.CommandName, Version = CliApp.Version },
				},
				cancellationToken: cancellationToken);

			return list ? await ListAsync(client, stdout, cancellationToken)
				: schema ? await SchemaAsync(client, args[0], stdout, stderr, cancellationToken)
				: await CallAsync(client, args[0], arguments, stdout, stderr, cancellationToken);
		}
		catch (McpException exception)
		{
			return Fail(stderr, exception.Message);
		}
		finally
		{
			await stop.CancelAsync();
			try
			{
				await server;
			}
			catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException or McpException)
			{
				// The server stops when the client disposes its transport.
			}
		}
	}

	private static async Task<int> ListAsync(McpClient client, TextWriter stdout, CancellationToken cancellationToken)
	{
		foreach (var tool in await client.ListToolsAsync(cancellationToken: cancellationToken))
		{
			var description = tool.Description ?? string.Empty;
			var end = description.IndexOf(". ", StringComparison.Ordinal);
			HumanConsole.WriteLine(stdout, $"{tool.Name}\t{(end < 0 ? description : description[..(end + 1)])}");
		}

		return 0;
	}

	private static async Task<int> SchemaAsync(McpClient client, string name, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
	{
		var tool = (await client.ListToolsAsync(cancellationToken: cancellationToken)).FirstOrDefault(item => item.Name == name);
		if (tool is null)
		{
			return Fail(stderr, $"Unknown tool: {name}. Use --list to see the tools.");
		}

		HumanConsole.WriteLine(stdout, tool.JsonSchema.GetRawText());
		return 0;
	}

	private static async Task<int> CallAsync(McpClient client, string name, JsonObject arguments, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
	{
		var tool = (await client.ListToolsAsync(cancellationToken: cancellationToken)).FirstOrDefault(item => item.Name == name);
		if (tool is null)
		{
			return Fail(stderr, $"Unknown tool: {name}. Use --list to see the tools.");
		}

		var missing = RequiredInput(tool).Where(field => !arguments.ContainsKey(field)).ToList();
		if (missing.Count > 0)
		{
			return Fail(stderr, $"Missing input: {string.Join(", ", missing)}. Use \"tool {name} --schema\" to see the input.");
		}

		var result = await client.CallToolAsync(
			name,
			arguments.ToDictionary(pair => pair.Key, pair => (object?)pair.Value),
			cancellationToken: cancellationToken);
		var blocks = result.Content.OfType<TextContentBlock>().Select(block => block.Text).ToList();
		if (blocks.Count == 0 && result.StructuredContent is { } structured)
		{
			blocks.Add(structured.GetRawText());
		}

		if (result.IsError == true)
		{
			return Fail(stderr, string.Join("\n", blocks));
		}

		HumanConsole.WriteLine(stdout, string.Join("\n", blocks));
		return 0;
	}

	private static List<string> RequiredInput(McpClientTool tool) =>
		tool.JsonSchema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array
			? required.EnumerateArray().Select(item => item.GetString()!).ToList()
			: [];

	private static int Fail(TextWriter stderr, string message)
	{
		HumanConsole.WriteLine(stderr, $"{CliApp.CommandName} {Name}: {message}");
		return 1;
	}
}
