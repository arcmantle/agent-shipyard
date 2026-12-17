using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Mirror;

namespace AgentLogbook.Core.ShipyardData;

/// <summary>The user settings file cannot be read or written, or a name or value is not valid. The message says why. A broken file is never replaced.</summary>
public sealed class UserSettingsException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The outcome of one Git mirror run.</summary>
/// <param name="Succeeded">True only for a run with no failure at all (pushed or no change). A partial run is not a success.</param>
/// <param name="Redactions">The file names and detector names that the run redacted, never secret text. Null means none.</param>
/// <param name="Partial">True for a run that mirrored and pushed something but skipped a project or a tenant. It counts as done for the day.</param>
/// <param name="SkippedProjects">The IDs of the projects that the run skipped (with the tenant name when it is not the default tenant). IDs only, no secret. Null means none.</param>
public sealed record BackupGitRunResult(
	DateTimeOffset At,
	bool Succeeded,
	string Message,
	IReadOnlyList<RedactionFinding>? Redactions = null,
	bool Partial = false,
	IReadOnlyList<string>? SkippedProjects = null)
{
	/// <summary>The run counts as done for its day: a success, or a partial run that pushed something. A failed run does not.</summary>
	public bool CountsAsDone => Succeeded || Partial;

	/// <summary>The result to save for a mirror run.</summary>
	public static BackupGitRunResult From(GitMirrorResult result, DateTimeOffset at) => new(
		at,
		result.Succeeded,
		result.Message,
		result.Redactions,
		result.Outcome == GitMirrorOutcome.PartialFailure,
		[.. result.ProjectFailures.Select(failure => failure.TenantLabel == "default" ? failure.ProjectId : $"{failure.TenantLabel}/{failure.ProjectId}")]);
}

/// <summary>
/// The settings of one user, in <c>user-settings.json</c> in the Logbook folder of the Shipyard data folder. They follow the user across projects.
/// A missing file or a missing value gives the default. Skill improvement is on by default.
/// A write keeps every key of the file, also a key that this release does not know, so an older tool does not drop the setting of a newer one.
/// </summary>
public sealed partial class UserSettings(ShipyardLogbookFolder folder)
{
	/// <summary>After an agent performs a skill, the agent reviews the run and saves a small improvement of that skill. On by default.</summary>
	public const string SkillImprovementName = "skillImprovement";

	/// <summary>The Git mirror repository URL. Text. Empty or missing means the mirror is off. The host reads it on each check.</summary>
	public const string BackupGitRepoName = "backupGitRepo";

	/// <summary>The local time of day of the daily Git mirror run, as <c>HH:mm</c>. Missing means <see cref="DefaultBackupGitTime"/>.</summary>
	public const string BackupGitTimeName = "backupGitTime";

	/// <summary>
	/// The result of the last Git mirror run: an object with <c>at</c> (ISO 8601), <c>succeeded</c> and <c>message</c>.
	/// The mirror run writes it with <see cref="WriteBackupGitLastResult"/> after each run; status only reads it. Missing means no run yet.
	/// </summary>
	public const string BackupGitLastResultName = "backupGitLastResult";

	/// <summary>
	/// The time of the last successful Git mirror run (ISO 8601). <see cref="WriteBackupGitLastResult"/> writes it on each success and keeps it on a failure,
	/// so a failed run by hand does not hide a success. The host scheduler decides "done today" from this key. Missing or not valid means no success.
	/// </summary>
	public const string BackupGitLastSuccessName = "backupGitLastSuccess";

	/// <summary>
	/// The time of the last run that counts as done for its day (ISO 8601): a success, or a partial run that pushed something.
	/// <see cref="WriteBackupGitLastResult"/> writes it, and the host scheduler decides "done today" from it. A failed run keeps it.
	/// </summary>
	public const string BackupGitLastDoneName = "backupGitLastDone";

	public const string DefaultBackupGitTime = "12:00";

	/// <summary>The names of the on or off settings, in the order of the list. The backup values are text and have their own members.</summary>
	public static IReadOnlyList<string> Names { get; } = [SkillImprovementName];

	public bool SkillImprovement => ReadBool(Read(), SkillImprovementName) ?? true;

	/// <summary>The name of a setting as this release spells it. The match ignores case.</summary>
	/// <exception cref="UserSettingsException">There is no setting with this name.</exception>
	public static string CanonicalName(string name) =>
		Names.FirstOrDefault(known => string.Equals(known, name, StringComparison.OrdinalIgnoreCase))
		?? throw new UserSettingsException($"There is no setting \"{name}\". The settings are: {string.Join(", ", Names)}.");

	/// <summary>The value of one setting as text: <c>on</c> or <c>off</c>.</summary>
	public string Get(string name) => CanonicalName(name) switch
	{
		SkillImprovementName => Format(SkillImprovement),
		var other => throw new UserSettingsException($"There is no setting \"{other}\"."),
	};

	/// <summary>Saves one setting. <paramref name="value"/> is <c>on</c>, <c>off</c>, <c>true</c> or <c>false</c>.</summary>
	/// <exception cref="UserSettingsException">The name or the value is not valid, or the file cannot be read or written.</exception>
	public void Set(string name, string value)
	{
		var canonical = CanonicalName(name);
		var enabled = value.ToLowerInvariant() switch
		{
			"on" or "true" => true,
			"off" or "false" => false,
			_ => throw new UserSettingsException($"The value \"{value}\" is not valid. Use on or off."),
		};

		var document = Read();
		document[canonical] = enabled;
		Write(document);
	}

	/// <summary>The Git mirror repository URL, or null when none is set.</summary>
	public string? BackupGitRepo => ReadString(Read(), BackupGitRepoName) is { Length: > 0 } repo ? repo : null;

	/// <summary>The local time of day of the daily mirror run. Default 12:00.</summary>
	public TimeOnly BackupGitTime => ParseTime(ReadString(Read(), BackupGitTimeName) ?? DefaultBackupGitTime);

	/// <summary>The last mirror run, or null when there is none yet.</summary>
	public BackupGitRunResult? BackupGitLastResult => Read()[BackupGitLastResultName] switch
	{
		null => null,
		JsonObject result when result["at"] is JsonValue { } atValue && atValue.TryGetValue<string>(out var at)
			&& DateTimeOffset.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var time)
			=> new BackupGitRunResult(time, result["succeeded"] is JsonValue ok && ok.TryGetValue<bool>(out var flag) && flag, result["message"] is JsonValue text && text.TryGetValue<string>(out var message) ? message : string.Empty, ReadRedactions(result["redactions"]), result["partial"] is JsonValue partial && partial.TryGetValue<bool>(out var isPartial) && isPartial, ReadStrings(result["skippedProjects"])),
		_ => throw new UserSettingsException($"The user settings {folder.UserSettingsFile} cannot be read: \"{BackupGitLastResultName}\" is not valid."),
	};

	/// <summary>
	/// The time of the last run that counts as done for its day, or null. It is the later of the stored done time and the last success
	/// (a file from an older release has only the success). A value that is not valid gives null.
	/// </summary>
	public DateTimeOffset? BackupGitLastDone
	{
		get
		{
			var document = Read();
			var done = ReadTime(document, BackupGitLastDoneName);
			var success = ReadTime(document, BackupGitLastSuccessName);
			return done is { } d && success is { } s ? (d >= s ? d : s) : done ?? success;
		}
	}

	private static DateTimeOffset? ReadTime(JsonObject document, string name) =>
		document[name] is JsonValue value && value.TryGetValue<string>(out var text)
			&& DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var time)
			? time
			: null;

	/// <summary>The time of the last successful mirror run, or null when there is none. A value that is not valid gives null, so status and the host go on.</summary>
	public DateTimeOffset? BackupGitLastSuccess =>
		Read()[BackupGitLastSuccessName] is JsonValue value && value.TryGetValue<string>(out var text)
			&& DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var time)
			? time
			: null;

	private static List<string> ReadStrings(JsonNode? node) =>
		node is JsonArray items ? [.. items.OfType<JsonValue>().Select(item => item.TryGetValue<string>(out var text) ? text : null).OfType<string>()] : [];

	private static List<RedactionFinding> ReadRedactions(JsonNode? node) =>
		node is JsonArray items
			? [.. items.OfType<JsonObject>().Select(item => item["file"] is JsonValue file && file.TryGetValue<string>(out var fileName)
				&& item["detector"] is JsonValue detector && detector.TryGetValue<string>(out var detectorName)
				? new RedactionFinding(fileName, detectorName, item["count"] is JsonValue count && count.TryGetValue<int>(out var number) ? number : 0)
				: null).OfType<RedactionFinding>()]
			: [];

	/// <summary>True when the user never set a time, so the default applies.</summary>
	public bool IsDefaultBackupGitTime => ReadString(Read(), BackupGitTimeName) is null;

	/// <summary>Parses <c>HH:mm</c> (24 hours, two digits each).</summary>
	/// <exception cref="UserSettingsException">The text is not a time in this form.</exception>
	public static TimeOnly ParseTime(string value) =>
		TimeFormat().IsMatch(value) && TimeOnly.TryParseExact(value, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var time)
			? time
			: throw new UserSettingsException($"The time \"{value}\" is not valid. Use HH:mm from 00:00 to 23:59, for example 12:00.");

	[System.Text.RegularExpressions.GeneratedRegex(@"^([01]\d|2[0-3]):[0-5]\d$")]
	private static partial System.Text.RegularExpressions.Regex TimeFormat();

	// Rule for a repository URL. With a scheme (letters, digits, + - . before ://), the rest is the text after ://. Without a scheme, it is the whole text.
	// For http and https, any @ in the rest is a credential, also after a / (a password can hold a raw /): the user info is everything before the LAST @ of the rest.
	// For other schemes and for scp forms, the authority is the text up to the first /, and the user info is everything before the LAST @ of the authority.
	// There, the user info holds a credential when it has a colon. So git@host:path, ssh://git@host/x and git://tok@host/x are plain.
	private static (string Head, string UserInfo, string Tail, bool Credential) SplitRepo(string repo)
	{
		var schemeEnd = repo.IndexOf("://", StringComparison.Ordinal);
		var hasScheme = schemeEnd > 0 && repo.AsSpan(0, schemeEnd).IndexOfAnyExcept(SchemeCharacters) < 0;
		var start = hasScheme ? schemeEnd + 3 : 0;
		var web = hasScheme && (repo.AsSpan(0, schemeEnd).Equals("http", StringComparison.OrdinalIgnoreCase) || repo.AsSpan(0, schemeEnd).Equals("https", StringComparison.OrdinalIgnoreCase));
		var slash = web ? -1 : repo.IndexOf('/', start);
		var authorityEnd = slash >= 0 ? slash : repo.Length;
		var at = authorityEnd > start ? repo.LastIndexOf('@', authorityEnd - 1, authorityEnd - start) : -1;
		if (at < start)
		{
			return (repo, string.Empty, string.Empty, false);
		}

		var userInfo = repo[start..at];
		return (repo[..start], userInfo, repo[at..], web || userInfo.Contains(':'));
	}

	private static readonly System.Buffers.SearchValues<char> SchemeCharacters = System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+-.");

	private static bool HasCredential(string repo) => SplitRepo(repo).Credential;

	/// <summary>The repository URL with the secret part of its user info replaced by <c>***</c>. Use it for every display.</summary>
	public static string MaskRepo(string repo)
	{
		var (head, userInfo, tail, credential) = SplitRepo(repo);
		if (!credential)
		{
			return repo;
		}

		var colon = userInfo.IndexOf(':');
		// Keep the user name only when it is plain: a / ? # or \ before the colon means the secret started earlier.
		var masked = colon >= 0 && head.Length > 0 && userInfo.AsSpan(0, colon).IndexOfAny("/?#\\@") < 0 ? userInfo[..colon] + ":***" : "***";
		return head + masked + tail;
	}

	/// <summary>Saves the Git mirror repository and time. A null value keeps the stored one. Nothing is written when a value is not valid.</summary>
	/// <exception cref="UserSettingsException">The repository or time is not valid, or the file cannot be read or written.</exception>
	public void SetBackupGit(string? repo, string? time)
	{
		if (repo is not null && (repo.Length == 0 || repo.StartsWith('-') || repo.Any(char.IsWhiteSpace)))
		{
			throw new UserSettingsException($"The repository is not valid (the value is not shown, because it can hold a secret). Use a git URL without spaces, for example git@github.com:me/logbook-backup.git.");
		}

		if (repo is not null && HasCredential(repo))
		{
			throw new UserSettingsException("The repository URL has a password or token in it. Do not store it here. Use a plain URL and let the git credential helper (for GitHub: gh auth login) or an ssh key give the credentials.");
		}

		TimeOnly? parsed = time is null ? null : ParseTime(time);
		var document = Read();
		if (repo is not null)
		{
			document[BackupGitRepoName] = repo;
		}

		if (parsed is { } value)
		{
			document[BackupGitTimeName] = value.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
		}

		Write(document);
	}

	/// <summary>
	/// Saves the result of a mirror run, for <c>alog backup git status</c>, with the file and detector names of its redactions.
	/// A success also saves <see cref="BackupGitLastSuccessName"/>. A success or a partial run also saves <see cref="BackupGitLastDoneName"/>. A failure keeps both times.
	/// </summary>
	public void WriteBackupGitLastResult(BackupGitRunResult result)
	{
		var document = Read();
		document[BackupGitLastResultName] = new JsonObject
		{
			["at"] = result.At.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
			["succeeded"] = result.Succeeded,
			["message"] = result.Message,
			["redactions"] = new JsonArray([.. (result.Redactions ?? []).Select(finding => (JsonNode)new JsonObject { ["file"] = finding.FileName, ["detector"] = finding.DetectorName, ["count"] = finding.Count })]),
		};
		if (result.Partial)
		{
			((JsonObject)document[BackupGitLastResultName]!)["partial"] = true;
			((JsonObject)document[BackupGitLastResultName]!)["skippedProjects"] = new JsonArray([.. (result.SkippedProjects ?? []).Select(id => (JsonNode)JsonValue.Create(id)!)]);
		}

		var at = result.At.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
		if (result.Succeeded)
		{
			document[BackupGitLastSuccessName] = at;
		}

		if (result.CountsAsDone)
		{
			document[BackupGitLastDoneName] = at;
		}

		Write(document);
	}

	public static string Format(bool value) => value ? "on" : "off";

	private bool? ReadBool(JsonObject document, string name) => document[name] switch
	{
		null => null,
		JsonValue value when value.TryGetValue<bool>(out var flag) => flag,
		_ => throw new UserSettingsException($"The user settings {folder.UserSettingsFile} cannot be read: \"{name}\" must be true or false."),
	};

	private string? ReadString(JsonObject document, string name) => document[name] switch
	{
		null => null,
		JsonValue value when value.TryGetValue<string>(out var text) => text,
		_ => throw new UserSettingsException($"The user settings {folder.UserSettingsFile} cannot be read: \"{name}\" must be text."),
	};

	private JsonObject Read()
	{
		if (!File.Exists(folder.UserSettingsFile))
		{
			return [];
		}

		try
		{
			return JsonNode.Parse(File.ReadAllText(folder.UserSettingsFile)) as JsonObject
				?? throw new JsonException("The file must hold one JSON object.");
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			throw new UserSettingsException($"The user settings {folder.UserSettingsFile} cannot be read: {exception.Message}", exception);
		}
	}

	private void Write(JsonObject document)
	{
		var temporary = Path.Combine(folder.Path, $"{ShipyardLogbookFolder.UserSettingsFileName}.{Guid.NewGuid():N}.tmp");
		try
		{
			folder.EnsureExists();
			File.WriteAllText(temporary, document.ToJsonString(Indented));
			File.Move(temporary, folder.UserSettingsFile, overwrite: true);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new UserSettingsException($"The user settings {folder.UserSettingsFile} cannot be written: {exception.Message}", exception);
		}
		finally
		{
			File.Delete(temporary);
		}
	}

	private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
}
