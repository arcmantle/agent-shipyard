using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Instructions;

namespace AgentLogbook.Cli.Plugin;

/// <summary>The output of one host command.</summary>
internal sealed record HostCommandResult(int ExitCode, string Output, string Error);

/// <summary>Runs the command line of an agent host, such as <c>copilot</c> or <c>claude</c>. Tests replace it, so no test starts a real host.</summary>
internal interface IPluginHostRunner
{
	Task<HostCommandResult> RunAsync(string command, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

/// <summary>Starts the host command as a process. A command that is not installed gives an <see cref="InstructionException"/>.</summary>
internal sealed class ProcessPluginHostRunner : IPluginHostRunner
{
	public async Task<HostCommandResult> RunAsync(string command, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
	{
		var info = new ProcessStartInfo(command)
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};
		foreach (var argument in arguments)
		{
			info.ArgumentList.Add(argument);
		}

		try
		{
			using var process = Process.Start(info) ?? throw new InstructionException($"Could not run {command}.");
			var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
			var error = process.StandardError.ReadToEndAsync(cancellationToken);
			await process.WaitForExitAsync(cancellationToken);
			return new HostCommandResult(process.ExitCode, await output, await error);
		}
		catch (System.ComponentModel.Win32Exception exception)
		{
			throw new InstructionException($"Could not run {command}: {exception.Message}");
		}
	}
}

/// <summary>The agent hosts that <c>plugin install --host</c> supports and the host command lines that install the local plugin.</summary>
internal static class PluginHosts
{
	public const string Copilot = "copilot";
	public const string Claude = "claude";

	public static readonly string[] Names = [Copilot, Claude];

	public static string Plugin => $"{PluginPackage.PluginName}@{PluginPackage.PluginName}";

	/// <summary>Adds the local marketplace, or updates it when the host knows it, and installs the plugin. Returns the commands that ran.</summary>
	public static async Task<IReadOnlyList<string>> InstallAsync(IPluginHostRunner runner, string host, string pluginFolder, CancellationToken cancellationToken)
	{
		var ran = new List<string>();
		var list = await RunAsync(runner, host, ["plugin", "marketplace", "list", "--json"], ran, cancellationToken);
		var steps = new List<string[]>
		{
			IsMarketplaceRegistered(list.Output)
				? ["plugin", "marketplace", "update", PluginPackage.PluginName]
				: ["plugin", "marketplace", "add", pluginFolder],
			host == Claude ? ["plugin", "install", Plugin, "--scope", "user"] : ["plugin", "install", Plugin],
		};
		foreach (var step in steps)
		{
			await RunAsync(runner, host, step, ran, cancellationToken);
		}

		return ran;
	}

	private static async Task<HostCommandResult> RunAsync(
		IPluginHostRunner runner, string host, string[] arguments, List<string> ran, CancellationToken cancellationToken)
	{
		var text = $"{host} {string.Join(' ', arguments)}";
		var result = await runner.RunAsync(host, arguments, cancellationToken);
		if (result.ExitCode != 0)
		{
			var detail = result.Error.Trim();
			throw new InstructionException($"{text} exited with code {result.ExitCode}.{(detail.Length > 0 ? $" {detail}" : string.Empty)}");
		}

		ran.Add(text);
		return result;
	}

	private static bool IsMarketplaceRegistered(string output)
	{
		try
		{
			using var document = JsonDocument.Parse(output);
			return document.RootElement.ValueKind == JsonValueKind.Array
				&& document.RootElement.EnumerateArray().Any(item =>
					item.ValueKind == JsonValueKind.Object
					&& item.TryGetProperty("name", out var name)
					&& name.ValueKind == JsonValueKind.String
					&& name.GetString() == PluginPackage.PluginName);
		}
		catch (JsonException)
		{
			throw new InstructionException("Could not parse the plugin marketplace list output of the host.");
		}
	}
}

/// <summary>Adds the plugin folder to the VS Code setting <c>chat.pluginLocations</c>. VS Code reads the plugin from that folder.</summary>
internal static class VsCodeSettings
{
	public const string Setting = "chat.pluginLocations";

	/// <summary>The user settings file of VS Code on this system.</summary>
	public static string DefaultPath(Func<string, string?> getEnvironmentVariable, string userHomeFolder)
	{
		if (OperatingSystem.IsWindows())
		{
			var appData = getEnvironmentVariable("APPDATA");
			return Path.Combine(string.IsNullOrEmpty(appData) ? Path.Combine(userHomeFolder, "AppData", "Roaming") : appData, "Code", "User", "settings.json");
		}

		return OperatingSystem.IsMacOS()
			? Path.Combine(userHomeFolder, "Library", "Application Support", "Code", "User", "settings.json")
			: Path.Combine(userHomeFolder, ".config", "Code", "User", "settings.json");
	}

	/// <summary>
	/// Sets <c>chat.pluginLocations[pluginFolder]</c> to true and keeps every other setting. A missing file is created. Returns false when
	/// the setting already held the folder. A file with comments is not rewritten, because a rewrite would delete them.
	/// </summary>
	/// <exception cref="InstructionException">The file is not valid JSON, holds comments, or holds a setting of the wrong type.</exception>
	public static bool AddPluginLocation(string settingsFile, string pluginFolder, bool dryRun = false)
	{
		JsonObject root;
		if (File.Exists(settingsFile))
		{
			var bytes = File.ReadAllBytes(settingsFile);
			root = Parse(bytes, settingsFile);
		}
		else
		{
			root = [];
		}

		JsonObject locations;
		switch (root[Setting])
		{
			case null:
				locations = [];
				root[Setting] = locations;
				break;
			case JsonObject existing:
				locations = existing;
				break;
			default:
				throw new InstructionException($"The VS Code setting {Setting} in '{settingsFile}' is not an object. Add the plugin folder '{pluginFolder}' by hand.");
		}

		if (locations[pluginFolder] is JsonValue current && current.TryGetValue<bool>(out var enabled) && enabled)
		{
			return false;
		}

		if (dryRun)
		{
			return true;
		}

		locations[pluginFolder] = true;
		// A link (for example from a dotfile manager) keeps pointing at its file: write the file that the link names.
		if (File.Exists(settingsFile))
		{
			settingsFile = new FileInfo(settingsFile).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? settingsFile;
		}
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settingsFile))!);
		var text = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, IndentSize = 4, NewLine = "\n" }) + "\n";
		var temporary = $"{settingsFile}.{Guid.NewGuid():N}.tmp";
		File.WriteAllText(temporary, text, new UTF8Encoding(false));
		File.Move(temporary, settingsFile, overwrite: true);
		return true;
	}

	private static JsonObject Parse(byte[] bytes, string settingsFile)
	{
		bytes = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes;
		if (Encoding.UTF8.GetString(bytes).Trim().Length == 0)
		{
			return [];
		}

		try
		{
			var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true });
			while (reader.Read())
			{
				if (reader.TokenType == JsonTokenType.Comment)
				{
					throw new InstructionException($"The VS Code settings file '{settingsFile}' has comments, and a rewrite would delete them. Add the plugin folder to {Setting} by hand.");
				}
			}

			return JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }) as JsonObject
				?? throw new InstructionException($"The VS Code settings file '{settingsFile}' is not a JSON object.");
		}
		catch (JsonException exception)
		{
			throw new InstructionException($"The VS Code settings file '{settingsFile}' is not valid JSON: {exception.Message}");
		}
	}
}
