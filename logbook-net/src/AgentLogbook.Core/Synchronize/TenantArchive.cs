using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Json;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Synchronize;

/// <summary>One theme of the tenant. <see cref="TokensJson"/> and <see cref="CanvasScriptParamsJson"/> are JSON text.</summary>
public sealed record ArchiveTheme(
	string Id,
	string Name,
	string Slug,
	string BaseMode,
	bool IsSystem,
	bool IsActive,
	string TokensJson,
	string BackgroundMode,
	string? BackgroundImageId,
	string? CanvasScriptId,
	string CanvasScriptParamsJson,
	double BackgroundOpacity,
	int BackgroundBlurPx,
	double SurfaceOpacity,
	int SurfaceBlurPx,
	string CreatedAt,
	string UpdatedAt,
	string BackgroundImageFit = "cover",
	string? BackgroundImageCropJson = null);

/// <summary>One canvas script. The source is a <c>.ts</c> file in the archive.</summary>
public sealed record ArchiveCanvasScript(string Id, string Name, string Slug, string Description, string SourceTs, bool IsSystem, string CreatedAt, string UpdatedAt);

/// <summary>One background image. The data is an image file in the archive.</summary>
public sealed record ArchiveBackgroundImage(string Id, string FileName, string ContentType, string CreatedAt, byte[] Data);

/// <summary>One uploaded custom icon image of a project group. The data is an image file in the archive.</summary>
public sealed record ArchiveProjectGroupCustomIcon(string GroupId, string ContentType, string Hash, byte[] Data);

/// <summary>
/// The tenant-level section of archive version 3: themes, canvas scripts, background images, project groups with their member project IDs and optional custom icons, and the tenant-level context terms with their contexts.
/// Settings of a user and the list of projects are not part of it.
/// </summary>
public sealed record TenantArchiveContent(
	IReadOnlyList<ArchiveTheme> Themes,
	IReadOnlyList<ArchiveCanvasScript> CanvasScripts,
	IReadOnlyList<ArchiveBackgroundImage> BackgroundImages,
	IReadOnlyList<CanonicalContextChain> Contexts,
	IReadOnlyList<CanonicalContextTermChain> ContextTerms,
	IReadOnlyList<UserDirectoryRecord> Users,
	IReadOnlyList<ProjectGroupRecord>? ProjectGroups = null,
	IReadOnlyList<ArchiveProjectGroupCustomIcon>? ProjectGroupCustomIcons = null)
{
	public IReadOnlyList<ProjectGroupRecord> ProjectGroups { get; init; } = ProjectGroups ?? [];

	public IReadOnlyList<ArchiveProjectGroupCustomIcon> ProjectGroupCustomIcons { get; init; } = ProjectGroupCustomIcons ?? [];
}

/// <summary>
/// The files of the tenant-level section: <c>tenant/tenant.json</c>, a <c>.ts</c> file for each canvas script, and the image file of each background image.
/// All paths are relative to the archive root. The output has no time of the export, so the same content gives the same files.
/// </summary>
public static class TenantArchive
{
	public const string Folder = "tenant";
	public const string IndexFile = "tenant/tenant.json";

	/// <summary>The size limits of the Theme Studio tables (the same values as <c>Arcmantle.ThemeStudio.ThemeLimits</c>). A read of a folder refuses a larger or an empty file, so a restore does not fail in the database.</summary>
	public const int MaxImageBytes = 5 * 1024 * 1024;

	public const int MaxScriptBytes = 512 * 1024;

	private const string ScriptFolder = "tenant/canvasScripts/";
	private const string ImageFolder = "tenant/backgrounds/";
	private const string GroupIconFolder = "tenant/projectGroupIcons/";

	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

	private static readonly Dictionary<string, string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
	{
		["image/png"] = ".png",
		["image/jpeg"] = ".jpg",
		["image/webp"] = ".webp",
		["image/gif"] = ".gif",
		["image/avif"] = ".avif",
	};

	private static readonly JsonSerializerOptions IndentedJson = new()
	{
		WriteIndented = true,
		IndentSize = 2,
		NewLine = "\n",
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	/// <summary>The files of the section, in ordinal path order.</summary>
	/// <exception cref="ArchiveException">The content breaks a rule of the section.</exception>
	public static IReadOnlyList<(string Path, byte[] Content)> Files(TenantArchiveContent tenant, bool mirror = false)
	{
		Check(tenant);
		var files = new List<(string Path, byte[] Content)>();

		var scripts = new JsonArray();
		foreach (var script in tenant.CanvasScripts.OrderBy(item => item.Id, StringComparer.Ordinal))
		{
			var file = $"{ScriptFolder}{script.Id}--{ProjectArchive.Slug(script.Name, mirror)}.ts";
			files.Add((file, Utf8.GetBytes(script.SourceTs)));
			scripts.Add((JsonNode)new JsonObject
			{
				["id"] = script.Id, ["name"] = script.Name, ["slug"] = script.Slug, ["description"] = script.Description, ["isSystem"] = script.IsSystem,
				["file"] = file, ["createdAt"] = script.CreatedAt, ["updatedAt"] = script.UpdatedAt,
			});
		}

		var images = new JsonArray();
		foreach (var image in tenant.BackgroundImages.OrderBy(item => item.Id, StringComparer.Ordinal))
		{
			var extension = ImageExtensions.TryGetValue(image.ContentType, out var known) ? known : throw new ArchiveException($"Unsupported background image type: {image.ContentType}.");
			var file = $"{ImageFolder}{image.Id}--{ProjectArchive.Slug(Path.GetFileNameWithoutExtension(image.FileName), mirror)}{extension}";
			files.Add((file, image.Data));
			images.Add((JsonNode)new JsonObject
			{
				["id"] = image.Id, ["fileName"] = image.FileName, ["contentType"] = image.ContentType, ["file"] = file, ["createdAt"] = image.CreatedAt,
			});
		}

		var themes = new JsonArray();
		foreach (var theme in tenant.Themes.OrderBy(item => item.Id, StringComparer.Ordinal))
		{
			var themeNode = new JsonObject
			{
				["id"] = theme.Id, ["name"] = theme.Name, ["slug"] = theme.Slug, ["baseMode"] = theme.BaseMode, ["isSystem"] = theme.IsSystem, ["isActive"] = theme.IsActive,
				["tokens"] = ParseJson(theme.TokensJson, $"theme {theme.Slug} tokens"), ["backgroundMode"] = theme.BackgroundMode,
				["backgroundImageId"] = theme.BackgroundImageId, ["canvasScriptId"] = theme.CanvasScriptId,
				["canvasScriptParams"] = ParseJson(theme.CanvasScriptParamsJson, $"theme {theme.Slug} canvas script parameters"),
				["backgroundOpacity"] = theme.BackgroundOpacity, ["backgroundBlurPx"] = theme.BackgroundBlurPx, ["surfaceOpacity"] = theme.SurfaceOpacity,
				["surfaceBlurPx"] = theme.SurfaceBlurPx, ["createdAt"] = theme.CreatedAt, ["updatedAt"] = theme.UpdatedAt,
			};

			// Written only when set, so that a reader without these members still accepts an archive that does not use them.
			if (theme.BackgroundImageFit != "cover")
			{
				themeNode["backgroundImageFit"] = theme.BackgroundImageFit;
			}

			if (theme.BackgroundImageCropJson is { } crop)
			{
				themeNode["backgroundImageCrop"] = ParseJson(crop, $"theme {theme.Slug} background image crop");
			}

			themes.Add((JsonNode)themeNode);
		}

		var groupIconsById = tenant.ProjectGroupCustomIcons.ToDictionary(item => item.GroupId, StringComparer.Ordinal);
		var projectGroups = new JsonArray();
		foreach (var group in tenant.ProjectGroups.OrderBy(item => item.Id, StringComparer.Ordinal))
		{
			var projectIds = new JsonArray();
			foreach (var projectId in group.ProjectIds.OrderBy(id => id, StringComparer.Ordinal))
			{
				projectIds.Add((JsonNode?)JsonValue.Create(projectId));
			}

			var groupNode = new JsonObject
			{
				["id"] = group.Id, ["name"] = group.Name, ["description"] = group.Description, ["color"] = group.Color, ["icon"] = group.Icon,
				["sortOrder"] = group.SortOrder, ["projectIds"] = projectIds, ["createdAt"] = group.CreatedAt, ["updatedAt"] = group.UpdatedAt,
				["parentGroupId"] = group.ParentGroupId,
			};
			if (groupIconsById.TryGetValue(group.Id, out var customIcon))
			{
				var extension = ImageExtensions.TryGetValue(customIcon.ContentType, out var known)
					? known
					: throw new ArchiveException($"Unsupported project group custom icon type: {customIcon.ContentType}.");
				var file = $"{GroupIconFolder}{group.Id}--{ProjectArchive.Slug(group.Name, mirror)}{extension}";
				files.Add((file, customIcon.Data));
				groupNode["customIcon"] = new JsonObject
				{
					["contentType"] = customIcon.ContentType.ToLowerInvariant(),
					["hash"] = customIcon.Hash,
					["file"] = file,
				};
			}

			projectGroups.Add((JsonNode)groupNode);
		}

		var index = new JsonObject
		{
			["themes"] = themes,
			["canvasScripts"] = scripts,
			["backgroundImages"] = images,
			["projectGroups"] = projectGroups,
			["chains"] = new JsonObject
			{
				["contexts"] = Array(tenant.Contexts.OrderBy(chain => chain.Head.Id, StringComparer.Ordinal)),
				["contextTerms"] = Array(tenant.ContextTerms.OrderBy(chain => chain.Head.Id, StringComparer.Ordinal)),
				["users"] = Array(tenant.Users.OrderBy(user => user.Id, StringComparer.Ordinal)),
			},
		};
		ArchiveSchema.ValidateTenant(index);
		files.Add((IndexFile, Utf8.GetBytes($"{index.ToJsonString(IndentedJson)}\n")));
		files.Sort((left, right) => StringComparer.Ordinal.Compare(left.Path, right.Path));
		return files;
	}

	/// <summary>Reads the section. <paramref name="read"/> returns the bytes of a file by its path in the archive.</summary>
	/// <exception cref="ArchiveException">The section is damaged or breaks a rule.</exception>
	public static TenantArchiveContent Read(Func<string, byte[]> read)
	{
		var index = ArchiveSchema.ValidateTenant(ParseJson(Utf8.GetString(read(IndexFile)), IndexFile));

		string Path(JsonNode item, string folder)
		{
			var file = item["file"]!.GetValue<string>();
			return file.StartsWith(folder, StringComparison.Ordinal) && file.Length > folder.Length ? file : throw new ArchiveException($"Invalid tenant archive path: {file}.");
		}

		var scripts = index["canvasScripts"]!.AsArray().Select(item => new ArchiveCanvasScript(
			Text(item, "id"), Text(item, "name"), Text(item, "slug"), Text(item, "description"), Utf8.GetString(read(Path(item!, ScriptFolder))),
			item!["isSystem"]!.GetValue<bool>(), Text(item, "createdAt"), Text(item, "updatedAt"))).ToList();
		var images = index["backgroundImages"]!.AsArray().Select(item =>
		{
			var type = Text(item, "contentType");
			var file = Path(item!, ImageFolder);
			if (!ImageExtensions.TryGetValue(type, out var extension))
			{
				throw new ArchiveException($"Unsupported background image type: {type}.");
			}

			if (!file.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
			{
				throw new ArchiveException($"The background image file {file} does not match its type {type}.");
			}

			return new ArchiveBackgroundImage(Text(item, "id"), Text(item, "fileName"), type, Text(item, "createdAt"), read(file));
		}).ToList();
		var projectGroups = new List<ProjectGroupRecord>();
		var groupIcons = new List<ArchiveProjectGroupCustomIcon>();
		var groupIconFiles = new List<string>();
		if (index["projectGroups"] is JsonArray groupArray)
		{
			foreach (var item in groupArray)
			{
				var groupId = Text(item, "id");
				string? customIconHash = null;
				if (item!["customIcon"] is JsonObject customIconObj)
				{
					var type = Text(customIconObj, "contentType").ToLowerInvariant();
					var hash = Text(customIconObj, "hash");
					var file = Path(customIconObj, GroupIconFolder);
					if (!ImageExtensions.TryGetValue(type, out var extension))
					{
						throw new ArchiveException($"Unsupported project group custom icon type: {type}.");
					}

					if (!file.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
					{
						throw new ArchiveException($"The project group custom icon file {file} does not match its type {type}.");
					}

					groupIconFiles.Add(file);
					groupIcons.Add(new ArchiveProjectGroupCustomIcon(groupId, type, hash, read(file)));
					customIconHash = hash;
				}

				projectGroups.Add(new ProjectGroupRecord(
					groupId, Text(item, "name"), item["description"]?.GetValue<string>(), Text(item, "color"), Text(item, "icon"),
					item["sortOrder"]!.GetValue<int>(), [.. item["projectIds"]!.AsArray().Select(projectId => projectId!.GetValue<string>())],
					Text(item, "createdAt"), Text(item, "updatedAt"), customIconHash, item["parentGroupId"]?.GetValue<string>()));
			}
		}

		var files = index["canvasScripts"]!.AsArray().Select(item => item!["file"]!.GetValue<string>())
			.Concat(index["backgroundImages"]!.AsArray().Select(item => item!["file"]!.GetValue<string>()))
			.Concat(groupIconFiles)
			.ToList();
		if (files.Distinct(StringComparer.Ordinal).Count() != files.Count)
		{
			throw new ArchiveException("Two tenant archive records share one file.");
		}


		var themes = index["themes"]!.AsArray().Select(item => new ArchiveTheme(
			Text(item, "id"), Text(item, "name"), Text(item, "slug"), Text(item, "baseMode"), item!["isSystem"]!.GetValue<bool>(), item["isActive"]!.GetValue<bool>(),
			item["tokens"]!.ToJsonString(), Text(item, "backgroundMode"), item["backgroundImageId"]?.GetValue<string>(), item["canvasScriptId"]?.GetValue<string>(),
			item["canvasScriptParams"]!.ToJsonString(), item["backgroundOpacity"]!.GetValue<double>(), item["backgroundBlurPx"]!.GetValue<int>(),
			item["surfaceOpacity"]!.GetValue<double>(), item["surfaceBlurPx"]!.GetValue<int>(), Text(item, "createdAt"), Text(item, "updatedAt"),
			item["backgroundImageFit"]?.GetValue<string>() ?? "cover", item["backgroundImageCrop"]?.ToJsonString())).ToList();
		var chains = index["chains"]!;
		var tenant = new TenantArchiveContent(
			themes,
			scripts,
			images,
			Items<CanonicalContextChain>(chains["contexts"]!),
			Items<CanonicalContextTermChain>(chains["contextTerms"]!),
			Items<UserDirectoryRecord>(chains["users"]!),
			projectGroups,
			groupIcons);
		Check(tenant);
		return tenant;
	}

	private static string Text(JsonNode? item, string name) => item![name]!.GetValue<string>();

	private static JsonArray Array<T>(IEnumerable<T> records)
	{
		var array = new JsonArray();
		foreach (var record in records)
		{
			var node = JsonTypes.SerializeToNode(record, RpcWire.JsonOptions)!;
			// The wire form of a bundle has no null shortReference member.
			if (node is JsonObject { } chain && chain["head"] is JsonObject head && head["shortReference"] is null)
			{
				head.Remove("shortReference");
			}

			array.Add(node);
		}

		return array;
	}

	private static List<T> Items<T>(JsonNode array)
	{
		try
		{
			return [.. array.AsArray().Select(item => JsonTypes.Deserialize<T>(item, RpcWire.JsonOptions) ?? throw new ArchiveException("Invalid tenant archive record."))];
		}
		catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException)
		{
			throw new ArchiveException($"Invalid tenant archive record: {exception.Message}");
		}
	}

	private static JsonNode ParseJson(string text, string name)
	{
		try
		{
			var node = JsonNode.Parse(text) ?? throw new ArchiveException($"Invalid tenant archive: {name} is null.");
			// JsonNode accepts duplicate member names and fails later, so the document parser (which refuses them) checks the text here.
			using var checkedDocument = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
			ProjectArchive.CheckText(checkedDocument.RootElement);
			return node;
		}
		catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
		{
			throw new ArchiveException($"Invalid tenant archive: {name}: {exception.Message}");
		}
	}

	private static void Check(TenantArchiveContent tenant)
	{
		static bool Duplicate(IEnumerable<string> ids) => ids.GroupBy(id => id, StringComparer.Ordinal).Any(group => group.Count() > 1);

		if (Duplicate(tenant.Themes.Select(item => item.Id)) || Duplicate(tenant.CanvasScripts.Select(item => item.Id)) || Duplicate(tenant.BackgroundImages.Select(item => item.Id))
			|| Duplicate(tenant.ProjectGroups.Select(item => item.Id)) || Duplicate(tenant.ProjectGroupCustomIcons.Select(item => item.GroupId))
			|| Duplicate(tenant.Contexts.Select(chain => chain.Head.Id)) || Duplicate(tenant.ContextTerms.Select(chain => chain.Head.Id)))
		{
			throw new ArchiveException("Duplicate tenant archive record ID.");
		}

		var groupsById = tenant.ProjectGroups.ToDictionary(group => group.Id, StringComparer.Ordinal);
		var iconsByGroupId = tenant.ProjectGroupCustomIcons.ToDictionary(icon => icon.GroupId, StringComparer.Ordinal);
		foreach (var icon in tenant.ProjectGroupCustomIcons)
		{
			if (!groupsById.TryGetValue(icon.GroupId, out var group))
			{
				throw new ArchiveException($"The tenant archive custom icon {icon.GroupId} names a project group that is not in the archive.");
			}

			if (!ImageExtensions.ContainsKey(icon.ContentType))
			{
				throw new ArchiveException($"Unsupported project group custom icon type: {icon.ContentType}.");
			}

			if (icon.Data.Length == 0 || icon.Data.Length > ProjectGroupContract.MaxCustomIconBytes)
			{
				throw new ArchiveException($"The project group custom icon {icon.GroupId} must have 1 to {ProjectGroupContract.MaxCustomIconBytes} bytes.");
			}

			var actualHash = ProjectGroupContract.ComputeCustomIconHash(icon.Data);
			if (!string.Equals(actualHash, icon.Hash, StringComparison.Ordinal))
			{
				throw new ArchiveException($"The project group custom icon {icon.GroupId} hash does not match its bytes.");
			}

			if (!string.Equals(group.CustomIconHash, icon.Hash, StringComparison.Ordinal))
			{
				throw new ArchiveException($"The project group {group.Id} custom icon hash does not match its archive icon.");
			}
		}

		foreach (var group in tenant.ProjectGroups)
		{
			if (group.CustomIconHash is not null && !iconsByGroupId.ContainsKey(group.Id))
			{
				throw new ArchiveException($"The tenant archive project group {group.Id} names a custom icon that is not in the archive.");
			}
		}

		foreach (var group in tenant.ProjectGroups)
		{
			if (string.IsNullOrWhiteSpace(group.Name))
			{
				throw new ArchiveException($"The tenant archive project group {group.Id} has a blank name.");
			}

			if (!ProjectGroupContract.IsColor(group.Color))
			{
				throw new ArchiveException($"Unsupported project group color: {group.Color}.");
			}

			if (!ProjectGroupContract.IsIcon(group.Icon))
			{
				throw new ArchiveException($"Unsupported project group icon: {group.Icon}.");
			}

			if (group.ParentGroupId is not null)
			{
				if (string.Equals(group.ParentGroupId, group.Id, StringComparison.Ordinal))
				{
					throw new ArchiveException($"The tenant archive project group {group.Id} cannot be its own parent.");
				}

				if (!groupsById.ContainsKey(group.ParentGroupId))
				{
					throw new ArchiveException($"The tenant archive project group {group.Id} names a parent project group {group.ParentGroupId} that is not in the archive.");
				}
			}
		}

		var verifiedAcyclic = new HashSet<string>(StringComparer.Ordinal);
		foreach (var group in tenant.ProjectGroups)
		{
			if (verifiedAcyclic.Contains(group.Id))
			{
				continue;
			}

			var path = new HashSet<string>(StringComparer.Ordinal);
			var current = group;
			while (current is not null && !verifiedAcyclic.Contains(current.Id))
			{
				if (!path.Add(current.Id))
				{
					throw new ArchiveException($"The tenant archive project groups contain a parent cycle involving {current.Id}.");
				}

				current = current.ParentGroupId is not null ? groupsById[current.ParentGroupId] : null;
			}

			foreach (var visitedId in path)
			{
				verifiedAcyclic.Add(visitedId);
			}
		}

		if (tenant.ProjectGroups.GroupBy(group => group.Name.Trim(), StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
		{
			throw new ArchiveException("Duplicate tenant archive project group name.");
		}

		if (Duplicate(tenant.ProjectGroups.SelectMany(group => group.ProjectIds)))
		{
			throw new ArchiveException("The tenant archive assigns a project to more than one project group.");
		}

		foreach (var image in tenant.BackgroundImages)
		{
			if (!ImageExtensions.ContainsKey(image.ContentType))
			{
				throw new ArchiveException($"Unsupported background image type: {image.ContentType}.");
			}

			if (image.Data.Length == 0 || image.Data.Length > MaxImageBytes)
			{
				throw new ArchiveException($"The background image {image.Id} must have 1 to {MaxImageBytes} bytes.");
			}
		}

		foreach (var script in tenant.CanvasScripts)
		{
			if (Utf8.GetByteCount(script.SourceTs) > MaxScriptBytes)
			{
				throw new ArchiveException($"The canvas script {script.Id} is larger than {MaxScriptBytes} bytes.");
			}
		}

		if (tenant.Themes.Count(theme => theme.IsActive) > 1)
		{
			throw new ArchiveException("The tenant archive has more than one active theme.");
		}

		if (Duplicate(tenant.Themes.Select(theme => theme.Slug)) || Duplicate(tenant.CanvasScripts.Select(script => script.Slug)))
		{
			throw new ArchiveException("Duplicate tenant archive slug.");
		}

		var scriptIds = tenant.CanvasScripts.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
		var imageIds = tenant.BackgroundImages.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
		foreach (var theme in tenant.Themes)
		{
			if (theme.CanvasScriptId is not null && !scriptIds.Contains(theme.CanvasScriptId))
			{
				throw new ArchiveException($"The tenant archive theme {theme.Slug} names a canvas script that is not in the archive.");
			}

			if (theme.BackgroundImageId is not null && !imageIds.Contains(theme.BackgroundImageId))
			{
				throw new ArchiveException($"The tenant archive theme {theme.Slug} names a background image that is not in the archive.");
			}
		}

		var contextKeys = tenant.Contexts.Select(chain => chain.Head.Key).ToHashSet(StringComparer.Ordinal);
		if (tenant.Contexts.Any(chain => chain.Head.ScopeEntityId is not null) || tenant.ContextTerms.Any(chain => !contextKeys.Contains(chain.Head.ContextKey)))
		{
			throw new ArchiveException("The tenant archive has a context term that is not tenant-level.");
		}

		try
		{
			ProjectBundle.ValidateTenantChains(tenant.Contexts, tenant.ContextTerms);
		}
		catch (SynchronizeException exception)
		{
			throw new ArchiveException($"Invalid tenant archive: {exception.Message}");
		}
	}
}
