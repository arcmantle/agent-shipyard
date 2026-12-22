using System.Text.Json;

namespace AgentWayfinder.Core.Discovery;

internal readonly record struct SourceSelection(
	IReadOnlyList<string>? Include,
	IReadOnlyList<string>? Exclude);

internal static class SourceSelectionReader
{
	internal const string ShipyardDirectory = ".agent-shipyard";
	internal const string LegacyShipyardDirectory = ".shipyard";
	private const string ToolDirectory = "wayfinder";
	private const string ConfigFileName = "config.json";
	private static ReadOnlySpan<byte> SourcesPropertyBytes => "\"sources\""u8;

	public static SourceSelection Read(string workspaceRoot)
	{
		IReadOnlyList<string>? include = null;
		IReadOnlyList<string>? exclude = null;

		var paths = GetConfigPaths(workspaceRoot);
		for (var i = 0; i < paths.Count; i++)
		{
			var file = ReadFile(paths[i]);
			if (file.Include is not null)
			{
				ValidatePatterns("include", file.Include);
				include = file.Include;
			}
			if (file.Exclude is not null)
			{
				ValidatePatterns("exclude", file.Exclude);
				exclude = file.Exclude;
			}
		}

		return new SourceSelection(include, exclude);
	}

	private static List<string> GetConfigPaths(string workspaceRoot)
	{
		var paths = new List<string>(2);
		var home = ResolveUserHomeDirectory();
		if (!string.IsNullOrEmpty(home))
		{
			paths.Add(GetConfigPath(home));
		}
		paths.Add(GetConfigPath(workspaceRoot));
		return paths;
	}

	private static string GetConfigPath(string root) =>
		Path.Combine(root, ShipyardDirectory, ToolDirectory, ConfigFileName);

	private static string? ResolveUserHomeDirectory()
	{
		var envVar = OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME";
		var home = Environment.GetEnvironmentVariable(envVar);
		if (!string.IsNullOrEmpty(home))
		{
			return home;
		}
		var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		return string.IsNullOrEmpty(profile) ? null : profile;
	}

	private static SourceSelection ReadFile(string path)
	{
		if (!File.Exists(path))
		{
			return default;
		}

		var bytes = File.ReadAllBytes(path);
		try
		{
			return ParseConfigBytes(bytes);
		}
		catch (JsonException ex)
		{
			if (bytes.AsSpan().IndexOf(SourcesPropertyBytes) < 0)
			{
				return default;
			}
			throw new FormatException($"parse source configuration \"{path}\": {ex.Message}", ex);
		}
	}

	private static SourceSelection ParseConfigBytes(byte[] bytes)
	{
		var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
		{
			AllowTrailingCommas = false,
			CommentHandling = JsonCommentHandling.Disallow,
		});

		if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
		{
			throw new JsonException("configuration root must be a JSON object");
		}

		IReadOnlyList<string>? include = null;
		IReadOnlyList<string>? exclude = null;

		while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
		{
			if (reader.TokenType != JsonTokenType.PropertyName)
			{
				throw new JsonException("expected property name");
			}

			var isSources = reader.ValueTextEquals("sources"u8);
			if (!reader.Read())
			{
				throw new JsonException("unexpected end of JSON");
			}

			if (!isSources)
			{
				reader.Skip();
				continue;
			}

			if (reader.TokenType == JsonTokenType.Null)
			{
				continue;
			}

			if (reader.TokenType != JsonTokenType.StartObject)
			{
				throw new FormatException("parse source configuration: \"sources\" must be an object");
			}

			(include, exclude) = ReadSourcesObject(ref reader);
		}

		return new SourceSelection(include, exclude);
	}

	private static (IReadOnlyList<string>? Include, IReadOnlyList<string>? Exclude) ReadSourcesObject(ref Utf8JsonReader reader)
	{
		IReadOnlyList<string>? include = null;
		IReadOnlyList<string>? exclude = null;

		while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
		{
			if (reader.TokenType != JsonTokenType.PropertyName)
			{
				throw new FormatException("parse source configuration: expected property name in \"sources\"");
			}

			if (reader.ValueTextEquals("include"u8))
			{
				include = ReadNullableStringArray(ref reader, "include");
			}
			else if (reader.ValueTextEquals("exclude"u8))
			{
				exclude = ReadNullableStringArray(ref reader, "exclude");
			}
			else
			{
				var unknown = reader.GetString();
				throw new FormatException($"parse source configuration: unknown field \"{unknown}\"");
			}
		}

		return (include, exclude);
	}

	private static List<string>? ReadNullableStringArray(ref Utf8JsonReader reader, string fieldName)
	{
		if (!reader.Read())
		{
			throw new FormatException($"parse source configuration: unexpected end while reading \"{fieldName}\"");
		}
		if (reader.TokenType == JsonTokenType.Null)
		{
			return null;
		}
		if (reader.TokenType != JsonTokenType.StartArray)
		{
			throw new FormatException($"parse source configuration: \"{fieldName}\" must be an array of strings");
		}

		var values = new List<string>();
		while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
		{
			if (reader.TokenType != JsonTokenType.String)
			{
				throw new FormatException($"parse source configuration: \"{fieldName}\" entries must be strings");
			}
			values.Add(reader.GetString() ?? string.Empty);
		}
		return values;
	}

	private static void ValidatePatterns(string kind, IReadOnlyList<string> patterns)
	{
		for (var i = 0; i < patterns.Count; i++)
		{
			try
			{
				GlobMatcher.ValidatePattern(patterns[i]);
			}
			catch (FormatException ex)
			{
				throw new FormatException($"invalid sources.{kind} pattern \"{patterns[i]}\": {ex.Message}", ex);
			}
		}
	}
}
