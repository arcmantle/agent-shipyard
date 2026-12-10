using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Cli.Export;

/// <summary>The files that a project archive export wrote. <see cref="Files"/> holds absolute paths, in ordinal order.</summary>
internal sealed record ProjectArchiveWriteResult(string Mode, string Scope, string OutputPath, IReadOnlyList<string> Files);

/// <summary>One document of the manifest: the Markdown file that a user can edit, and the copy of the stored text.</summary>
internal sealed record ArchiveDocument(string Section, string Id, string File, string OriginalFile);

internal sealed record ArchiveManifest(string ProjectId, bool InstructionsIncluded, IReadOnlyList<ArchiveDocument> Documents);

/// <summary>The bundle that an archive holds, with the references of the records that a Markdown edit changed.</summary>
internal sealed record ProjectArchiveContent(MigrationBundle Bundle, ArchiveManifest Manifest, IReadOnlyList<string> EditedReferences);

/// <summary>
/// The project archive files, format version 1: a directory with <c>manifest.json</c>, <c>structure.json</c>, the Markdown file of each record,
/// the <c>history/</c> copies, and the optional <c>instructions/</c> files. It is the port of the TypeScript <c>project-archive*.ts</c>.
/// The structure file holds the bundle without the texts; the texts are the Markdown files.
/// </summary>
internal static partial class ProjectArchive
{
	public const string Format = "agent-logbook-project";
	public const int Version = 1;

	private static readonly string[] Sections = ["entities", "contexts", "contextTerms", "issueComments", "planEntries"];
	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

	private static readonly JsonSerializerOptions IndentedJson = new()
	{
		WriteIndented = true,
		IndentSize = 2,
		NewLine = "\n",
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	/// <summary>Writes the archive of one project. A failure leaves an existing archive as it was.</summary>
	/// <exception cref="ArchiveException">The output path is not allowed, or the bundle needs <c>--include-instructions</c>.</exception>
	/// <exception cref="SynchronizeException">The bundle is not one complete project.</exception>
	public static ProjectArchiveWriteResult Write(MigrationBundle bundle, string projectId, string outputPath, string currentDirectory, bool includeInstructions, bool force)
	{
		ProjectBundle.Validate(bundle, projectId);
		if (!includeInstructions && bundle.Instructions.Count > 0)
		{
			throw new ArchiveException("Personal instructions require --include-instructions.");
		}

		var output = Path.GetFullPath(outputPath, currentDirectory);
		var exists = Directory.Exists(output) || File.Exists(output);
		var physicalOutput = exists ? ArchivePaths.RealPath(output) : output;
		if (!Path.GetRelativePath(physicalOutput, ArchivePaths.RealPath(currentDirectory)).Split(Path.DirectorySeparatorChar)[0].Equals("..", StringComparison.Ordinal))
		{
			throw new ArchiveException("An export cannot replace the current directory or its parent.");
		}

		var manifestPath = Path.Combine(output, "manifest.json");
		if (exists && (!force || new FileInfo(output).LinkTarget is not null || !File.Exists(manifestPath)))
		{
			throw new ArchiveException($"Export output already exists: {output}. Use --force only to replace a project archive.");
		}

		if (exists)
		{
			ArchiveSchema.ValidateManifest(ParseJson(Utf8.GetString(File.ReadAllBytes(manifestPath)), "manifest.json"));
		}

		var parent = Path.GetDirectoryName(output) ?? output;
		Directory.CreateDirectory(parent);
		var staging = Path.Combine(parent, $".logbook-export-{Guid.NewGuid():N}");
		Directory.CreateDirectory(staging);
		var files = new List<string>();
		void WriteFile(string file, string content)
		{
			var target = Path.GetFullPath(Path.Combine(staging, file));
			if (!target.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.Ordinal))
			{
				throw new ArchiveException($"Invalid archive path: {file}.");
			}

			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			File.WriteAllText(target, content, Utf8);
			files.Add(Path.Combine(output, file));
		}

		try
		{
			var wire = ArchiveSchema.ValidateStructure(Encode(bundle));
			var documents = new JsonArray();
			foreach (var section in Sections)
			{
				foreach (var chain in wire["chains"]![section]!.AsArray())
				{
					var head = chain!["head"]!.AsObject();
					var title = (head["title"] ?? head["term"] ?? head["role"])?.GetValue<string>() ?? "comment";
					var reference = head["reference"]!.GetValue<string>();
					var group = head["kind"] is { } kind ? $"entities/{kind.GetValue<string>()}" : section;
					var file = $"{group}/{reference}--{Slug(title)}.md";
					var originalFile = $"history/{reference}/r{head["revision"]!.GetValue<int>()}.md";
					var text = HeadText(head);
					WriteFile(file, text);
					WriteFile(originalFile, text);
					SetHeadText(head, "");
					documents.Add(new JsonObject
					{
						["section"] = section,
						["id"] = head["id"]!.GetValue<string>(),
						["file"] = file,
						["originalFile"] = originalFile,
					});
				}
			}

			foreach (var (group, records) in wire["instructions"]!.AsObject().ToList())
			{
				foreach (var record in records!.AsArray().Select(item => item!.AsObject()))
				{
					var itemKey = record["itemKey"]!.GetValue<string>();
					var keyHash = Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(itemKey)))[..16];
					var file = $"instructions/{group}/{Slug(itemKey)}--{keyHash}--r{record["revision"]!.GetValue<int>()}.md";
					WriteFile(file, record["body"]!.GetValue<string>());
					record["body"] = file;
				}
			}

			var manifest = new JsonObject
			{
				["format"] = Format,
				["version"] = Version,
				["projectId"] = projectId,
				["generatedAt"] = Timestamp(DateTime.UtcNow),
				["instructionsIncluded"] = includeInstructions,
				["documents"] = documents,
			};
			WriteFile("structure.json", $"{wire.ToJsonString(IndentedJson)}\n");
			WriteFile("manifest.json", $"{manifest.ToJsonString(IndentedJson)}\n");

			string? previous = exists ? Path.Combine(parent, $".logbook-previous-{Guid.NewGuid():N}") : null;
			if (previous is not null)
			{
				Directory.Move(output, previous);
			}

			try
			{
				Directory.Move(staging, output);
			}
			catch
			{
				if (previous is not null)
				{
					Directory.Move(previous, output);
				}

				throw;
			}

			if (previous is not null)
			{
				Directory.Delete(previous, recursive: true);
			}
		}
		finally
		{
			if (Directory.Exists(staging))
			{
				Directory.Delete(staging, recursive: true);
			}
		}

		files.Sort(StringComparer.Ordinal);
		return new ProjectArchiveWriteResult("directory", "project", output, files);
	}

	/// <summary>Reads and checks the archive in a directory. A Markdown file that differs from its history copy becomes a new revision.</summary>
	/// <exception cref="ArchiveException">The archive is damaged, has an unsupported version, or a path leaves the archive.</exception>
	/// <exception cref="SynchronizeException">The records break a rule of a project bundle.</exception>
	public static ProjectArchiveContent Read(string inputPath)
	{
		string root;
		try
		{
			root = ArchivePaths.RealPath(inputPath);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new ArchiveException($"The archive directory cannot be read: {inputPath}.");
		}

		string ReadFile(string file)
		{
			if (Path.IsPathRooted(file) || file.Contains('\\') || file.Split('/').Any(part => part is ".." or "" or "."))
			{
				throw new ArchiveException($"Invalid archive path: {file}.");
			}

			string resolved;
			try
			{
				resolved = ArchivePaths.RealPath(Path.Combine(root, file));
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				throw new ArchiveException($"The archive file cannot be read: {file}.");
			}

			var relative = Path.GetRelativePath(root, resolved);
			if (relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) || Path.IsPathRooted(relative))
			{
				throw new ArchiveException($"Archive path leaves the archive: {file}.");
			}

			try
			{
				return Utf8.GetString(File.ReadAllBytes(resolved));
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				throw new ArchiveException($"The archive file cannot be read: {file}.");
			}
		}

		var manifestNode = ParseJson(ReadFile("manifest.json"), "manifest.json");
		if (manifestNode is not JsonObject header || header["format"]?.GetValue<object>() is not JsonElement { ValueKind: JsonValueKind.String } format || format.GetString() != Format
			|| !IsPositiveInteger(header["version"], out var version))
		{
			throw new ArchiveException("Invalid project archive: manifest.json: expected the format \"agent-logbook-project\" and a positive integer version.");
		}

		if (version != Version)
		{
			throw new ArchiveException($"Unsupported project archive version: {version}. Supported versions: {Version}.");
		}

		return ReadVersion1(manifestNode, ReadFile);
	}

	private static ProjectArchiveContent ReadVersion1(JsonNode manifestNode, Func<string, string> read)
	{
		var manifest = ArchiveSchema.ValidateManifest(manifestNode);
		var wire = ArchiveSchema.ValidateStructure(ParseJson(read("structure.json"), "structure.json"));
		var documents = manifest["documents"]!.AsArray().Select(item => item!.AsObject()).ToList();

		string Key(string section, string id) => $"{section}:{id}";
		var expected = Sections.SelectMany(section => wire["chains"]![section]!.AsArray().Select(chain => Key(section, chain!["head"]!["id"]!.GetValue<string>()))).ToList();
		var actual = documents.Select(document => Key(document["section"]!.GetValue<string>(), document["id"]!.GetValue<string>())).ToList();
		if (actual.Distinct().Count() != actual.Count || expected.Count != actual.Count || expected.Any(key => !actual.Contains(key)))
		{
			throw new ArchiveException("Archive document index does not match its records.");
		}

		var paths = documents.SelectMany(document => new[] { document["file"]!.GetValue<string>(), document["originalFile"]!.GetValue<string>() }).ToList();
		if (paths.Distinct().Count() != paths.Count)
		{
			throw new ArchiveException("Duplicate archive document path.");
		}

		var edits = new List<(string Section, string Id, string Body)>();
		foreach (var document in documents)
		{
			var section = document["section"]!.GetValue<string>();
			var id = document["id"]!.GetValue<string>();
			var head = wire["chains"]![section]!.AsArray().Select(chain => chain!["head"]!.AsObject()).First(candidate => candidate["id"]!.GetValue<string>() == id);
			SetHeadText(head, read(document["originalFile"]!.GetValue<string>()));
			var body = read(document["file"]!.GetValue<string>());
			if (body != HeadText(head))
			{
				edits.Add((section, id, body));
			}
		}

		var instructionsIncluded = manifest["instructionsIncluded"]!.GetValue<bool>();
		var instructionRecords = wire["instructions"]!.AsObject().SelectMany(group => group.Value!.AsArray().Select(item => item!.AsObject())).ToList();
		foreach (var record in instructionRecords)
		{
			record["body"] = read(record["body"]!.GetValue<string>());
		}

		if (!instructionsIncluded && instructionRecords.Count > 0)
		{
			throw new ArchiveException("Archive contains unselected personal instructions.");
		}

		var projectId = manifest["projectId"]!.GetValue<string>();
		var bundle = Decode(wire);
		ProjectBundle.Validate(bundle, projectId);
		var edited = ApplyEdits(bundle, edits);
		ProjectBundle.Validate(edited.Bundle, projectId);
		return new ProjectArchiveContent(
			edited.Bundle,
			new ArchiveManifest(projectId, instructionsIncluded, [.. documents.Select(document => new ArchiveDocument(
				document["section"]!.GetValue<string>(), document["id"]!.GetValue<string>(), document["file"]!.GetValue<string>(), document["originalFile"]!.GetValue<string>()))]),
			edited.References);
	}

	/// <summary>Turns each edited text into a new revision that the archive editor user wrote. The stored history stays as it was.</summary>
	private static (MigrationBundle Bundle, List<string> References) ApplyEdits(MigrationBundle bundle, List<(string Section, string Id, string Body)> edits)
	{
		var editor = StableIdentity.DeriveUser("archive:markdown-edit");
		var now = Timestamp(DateTime.UtcNow);
		var references = new List<string>();
		var chains = bundle.Chains;

		CanonicalDelta Delta(int revision, ReverseFieldPatchTransition patch) =>
			new(Guid.NewGuid().ToString(), revision, editor.Id, now, patch.PatchFormat, patch.ReversePatch, patch.SourceHash, patch.TargetHash);

		foreach (var edit in edits)
		{
			switch (edit.Section)
			{
				case "entities":
					chains = chains with
					{
						Entities = Replace(chains.Entities, chain => chain.Head.Id == edit.Id, chain =>
						{
							var head = chain.Head with { Body = edit.Body, BodySource = "authored", Revision = chain.Head.Revision + 1, UpdatedAt = now, UpdatedBy = editor.Id };
							head = head with { ContentHash = ProjectBundle.HeadHash(head) };
							references.Add(head.Reference);
							var patch = ReverseFieldPatch.Create(ProjectBundle.EntityState(head), ProjectBundle.EntityState(chain.Head), ReversePatchRegistry.For(RevisionPatchRecordKind.Entity));
							return new CanonicalEntityChain(head, [.. chain.Deltas, Delta(head.Revision, patch)]);
						}),
					};
					break;
				case "contexts":
					chains = chains with
					{
						Contexts = Replace(chains.Contexts, chain => chain.Head.Id == edit.Id, chain =>
						{
							var head = chain.Head with { Summary = edit.Body, Revision = chain.Head.Revision + 1, UpdatedAt = now, UpdatedBy = editor.Id };
							head = head with { ContentHash = ProjectBundle.HeadHash(head) };
							references.Add(head.Reference);
							var patch = ReverseFieldPatch.Create(ProjectBundle.ContextState(head), ProjectBundle.ContextState(chain.Head), ReversePatchRegistry.For(RevisionPatchRecordKind.Context));
							return new CanonicalContextChain(head, [.. chain.Deltas, Delta(head.Revision, patch)]);
						}),
					};
					break;
				case "contextTerms":
					chains = chains with
					{
						ContextTerms = Replace(chains.ContextTerms, chain => chain.Head.Id == edit.Id, chain =>
						{
							var head = chain.Head with { Definition = edit.Body, Revision = chain.Head.Revision + 1, UpdatedAt = now, UpdatedBy = editor.Id };
							head = head with { ContentHash = ProjectBundle.HeadHash(head) };
							references.Add(head.Reference);
							var patch = ReverseFieldPatch.Create(ProjectBundle.TermState(head), ProjectBundle.TermState(chain.Head), ReversePatchRegistry.For(RevisionPatchRecordKind.ContextTerm));
							return new CanonicalContextTermChain(head, [.. chain.Deltas, Delta(head.Revision, patch)]);
						}),
					};
					break;
				case "issueComments":
					chains = chains with
					{
						IssueComments = Replace(chains.IssueComments, chain => chain.Head.Id == edit.Id, chain =>
						{
							var head = chain.Head with { Body = edit.Body, Revision = chain.Head.Revision + 1, UpdatedAt = now, UpdatedBy = editor.Id };
							head = head with { ContentHash = ProjectBundle.HeadHash(head) };
							references.Add(head.Reference);
							var patch = ReverseFieldPatch.Create(ProjectBundle.CommentState(head), ProjectBundle.CommentState(chain.Head), ReversePatchRegistry.For(RevisionPatchRecordKind.IssueComment));
							return new CanonicalIssueCommentChain(head, [.. chain.Deltas, Delta(head.Revision, patch)]);
						}),
					};
					break;
				default:
					chains = chains with
					{
						PlanEntries = Replace(chains.PlanEntries, chain => chain.Head.Id == edit.Id, chain =>
						{
							var head = chain.Head with { Body = edit.Body, Revision = chain.Head.Revision + 1, UpdatedAt = now, UpdatedBy = editor.Id };
							head = head with { ContentHash = ProjectBundle.HeadHash(head) };
							references.Add(head.Reference);
							var patch = ReverseFieldPatch.Create(ProjectBundle.PlanEntryState(head), ProjectBundle.PlanEntryState(chain.Head), ReversePatchRegistry.For(RevisionPatchRecordKind.PlanEntry));
							return new CanonicalPlanEntryChain(head, [.. chain.Deltas, Delta(head.Revision, patch)]);
						}),
					};
					break;
			}
		}

		if (edits.Count > 0 && !chains.Users.Any(user => user.Id == editor.Id))
		{
			chains = chains with { Users = [.. chains.Users, new UserDirectoryRecord(editor.Id, editor.AuthenticationSubject, "Archive Markdown edit", now)] };
		}

		return (bundle with { Chains = chains }, references);
	}

	private static IReadOnlyList<T> Replace<T>(IReadOnlyList<T> list, Func<T, bool> match, Func<T, T> replace) => [.. list.Select(item => match(item) ? replace(item) : item)];

	/// <summary>The wire form of a bundle: as the host sends it, without the <c>shortReference</c> members that are null.</summary>
	private static JsonNode Encode(MigrationBundle bundle)
	{
		var node = JsonSerializer.SerializeToNode(bundle, RpcWire.JsonOptions)!;
		foreach (var section in Sections)
		{
			foreach (var chain in node["chains"]![section]!.AsArray())
			{
				var head = chain!["head"]!.AsObject();
				if (head["shortReference"] is null)
				{
					head.Remove("shortReference");
				}
			}
		}

		return node;
	}

	private static MigrationBundle Decode(JsonNode wire) =>
		wire.Deserialize<MigrationBundle>(RpcWire.JsonOptions) ?? throw new ArchiveException("Invalid project archive: structure.json: expected an object.");

	// The text of a head: the summary of a context, the definition of a term, else the body.
	private static string HeadText(JsonObject head) =>
		(head["summary"] ?? head["definition"] ?? head["body"])!.GetValue<string>();

	private static void SetHeadText(JsonObject head, string text)
	{
		var name = head.ContainsKey("summary") ? "summary" : head.ContainsKey("definition") ? "definition" : "body";
		head[name] = text;
	}

	private static JsonNode? ParseJson(string text, string file)
	{
		try
		{
			var node = JsonNode.Parse(text);
			// JsonNode accepts duplicate member names and fails later, so the document parser (which refuses them) checks the text here.
			using var checkedDocument = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
			return node;
		}
		catch (Exception exception) when (exception is JsonException or ArgumentException)
		{
			throw new ArchiveException($"Invalid project archive: {file}: {exception.Message}");
		}
	}

	private static bool IsPositiveInteger(JsonNode? node, out long value)
	{
		value = 0;
		return node is JsonValue json && json.GetValueKind() == JsonValueKind.Number && json.TryGetValue(out value) && value > 0;
	}

	private static string Timestamp(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

	/// <summary>A readable, safe file name part of a title: ASCII letters and digits with single dashes, at most 64 characters.</summary>
	internal static string Slug(string title)
	{
		var builder = new StringBuilder();
		foreach (var character in title.Normalize(NormalizationForm.FormKD))
		{
			// The combining marks U+0300 to U+036F that the decomposition leaves behind.
			if (character is >= '̀' and <= 'ͯ')
			{
				continue;
			}

			var lower = char.ToLowerInvariant(character);
			builder.Append(lower is >= 'a' and <= 'z' or >= '0' and <= '9' ? lower : '-');
		}

		var slug = DashRuns().Replace(builder.ToString(), "-").Trim('-');
		slug = (slug.Length > 64 ? slug[..64] : slug).TrimEnd('-');
		return slug.Length > 0 ? slug : "record";
	}

	[System.Text.RegularExpressions.GeneratedRegex("-+")]
	private static partial System.Text.RegularExpressions.Regex DashRuns();
}
