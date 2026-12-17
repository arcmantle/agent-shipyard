using AgentLogbook.Core.Json;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Synchronize;

/// <summary>The files that a project archive export wrote. <see cref="Files"/> holds absolute paths, in ordinal order.</summary>
public sealed record ProjectArchiveWriteResult(string Mode, string Scope, string OutputPath, IReadOnlyList<string> Files);

/// <summary>One document of the manifest: the Markdown file that a user can edit, and the SHA-256 (lower-case hex) of the stored UTF-8 text. A plan entry shares its file with the other entries of its plan.</summary>
public sealed record ArchiveDocument(string Section, string Id, string File, string OriginalHash);

public sealed record ArchiveManifest(string ProjectId, bool InstructionsIncluded, IReadOnlyList<ArchiveDocument> Documents, int Version = ProjectArchive.Version);

/// <summary>The bundle that an archive holds, with the references of the records that a Markdown edit changed.</summary>
public sealed record ProjectArchiveContent(MigrationBundle Bundle, ArchiveManifest Manifest, IReadOnlyList<string> EditedReferences, TenantArchiveContent? Tenant = null);

/// <summary>
/// The project archive files, format version 3: a directory with <c>manifest.json</c>, <c>structure.json</c>, the Markdown file of each record,
/// and the optional <c>instructions/</c> files.
/// The structure file holds the bundle without the texts; the texts are the Markdown files.
/// There is no copy of the texts: the manifest holds the hash of each stored text (<c>originalHash</c>), and a Markdown file whose text has another hash is an edit.
/// A new revision from an edit has no older steps: the stored text that its reverse patch needs is not in the archive, so the history of an edited record before the edit is cut.
/// The plan entries of one plan are one file (<c>planEntries/&lt;plan reference&gt;--&lt;slug&gt;.md</c>, see <see cref="PlanEntryFile"/>).
/// The optional tenant-level section is in <c>tenant/</c> (see <see cref="TenantArchive"/>) with the manifest member <c>tenant</c>.
/// A history step holds only its reverse patch (no hash). Versions 1 and 2 had a source hash and a target hash in each step; they are refused, and the user exports again from the database.
/// A mirror write (the <c>mirror</c> parameter of <see cref="Write"/>) gives no <c>generatedAt</c> and no tenant section, in a stable order, so the same data gives the same bytes.
/// </summary>
public static partial class ProjectArchive
{
	public const string Format = "agent-logbook-project";
	public const int Version = 3;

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
	/// <exception cref="ArchiveException">The output path is not allowed, the bundle needs <c>--include-instructions</c>, or the tenant section breaks a rule.</exception>
	/// <exception cref="SynchronizeException">The bundle is not one complete project.</exception>
	public static ProjectArchiveWriteResult Write(MigrationBundle bundle, string projectId, string outputPath, string currentDirectory, bool includeInstructions, bool force, TenantArchiveContent? tenant = null, bool mirror = false)
	{
		ProjectBundle.Validate(bundle, projectId);
		if (mirror && tenant is not null)
		{
			throw new ArchiveException("A mirror archive has no tenant section.");
		}

		if (mirror)
		{
			// A mirror folder is replaced as a whole, and its bytes must not depend on the order of the store.
			bundle = Sorted(bundle);
			force = true;
		}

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
		var isLink = exists && new FileInfo(output).LinkTarget is not null;
		if (mirror && exists && (isLink || !Directory.Exists(output)))
		{
			// A mirror folder is replaced as a whole, so its old manifest does not matter, even when a merge left it unreadable.
			throw new ArchiveException("The mirror folder of the project is a link or a file and cannot be replaced.");
		}

		if (!mirror && exists && (!force || isLink || !File.Exists(manifestPath)))
		{
			throw new ArchiveException($"Export output already exists: {output}. Use --force only to replace a project archive.");
		}

		if (!mirror && exists)
		{
			ArchiveSchema.ValidateManifest(ParseJson(Utf8.GetString(File.ReadAllBytes(manifestPath)), "manifest.json"));
		}

		var parent = Path.GetDirectoryName(output) ?? output;
		Directory.CreateDirectory(parent);
		var staging = Path.Combine(parent, $".logbook-export-{Guid.NewGuid():N}");
		Directory.CreateDirectory(staging);
		var files = new List<string>();
		void WriteFile(string file, string content) => WriteBytes(file, Utf8.GetBytes(content));
		void WriteBytes(string file, byte[] content)
		{
			var target = Path.GetFullPath(Path.Combine(staging, file));
			if (!target.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.Ordinal))
			{
				throw new ArchiveException($"Invalid archive path: {file}.");
			}

			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			File.WriteAllBytes(target, content);
			files.Add(Path.Combine(output, file));
		}

		try
		{
			var wire = ArchiveSchema.ValidateStructure(Encode(bundle));
			var documents = new JsonArray();
			var plans = wire["chains"]!["entities"]!.AsArray().Select(chain => chain!["head"]!.AsObject()).ToDictionary(head => head["id"]!.GetValue<string>(), StringComparer.Ordinal);
			// Only the plan entries share a file for now. A measurement of the shipyard project (3832 documents): 1654 plan entries in 45 plans, 311 comments on 182 issues,
			// 367 terms in 36 contexts. Comments per issue would save 129 files and terms per context 331, which is small against the 1609 files that the plan files saved,
			// so comments and terms keep one file each until a mirror is still too slow.
			var planFiles = new SortedDictionary<string, List<(string Reference, string CreatedAt, string Text)>>(StringComparer.Ordinal);
			foreach (var section in Sections)
			{
				foreach (var chain in wire["chains"]![section]!.AsArray())
				{
					var head = chain!["head"]!.AsObject();
					var reference = head["reference"]!.GetValue<string>();
					var text = HeadText(head);
					string file;
					if (section == "planEntries")
					{
						var planId = head["planId"]!.GetValue<string>();
						var plan = plans.GetValueOrDefault(planId);
						file = $"planEntries/{plan?["reference"]?.GetValue<string>() ?? planId}--{Slug(plan?["title"]?.GetValue<string>() ?? "plan", mirror)}.md";
						if (!planFiles.TryGetValue(file, out var entries))
						{
							planFiles[file] = entries = [];
						}

						entries.Add((reference, head["createdAt"]!.GetValue<string>(), text));
					}
					else
					{
						var title = (head["title"] ?? head["term"] ?? head["role"])?.GetValue<string>() ?? "comment";
						var group = head["kind"] is { } kind ? $"entities/{kind.GetValue<string>()}" : section;
						file = $"{group}/{reference}--{Slug(title, mirror)}.md";
						WriteFile(file, text);
					}

					SetHeadText(head, "");
					documents.Add((JsonNode)new JsonObject
					{
						["section"] = section,
						["id"] = head["id"]!.GetValue<string>(),
						["file"] = file,
						["originalHash"] = HashText(text),
					});
				}
			}

			foreach (var (file, entries) in planFiles)
			{
				WriteFile(file, PlanEntryFile.Encode(entries.OrderBy(entry => entry.CreatedAt, StringComparer.Ordinal).ThenBy(entry => entry.Reference, StringComparer.Ordinal).Select(entry => (entry.Reference, entry.Text))));
			}

			foreach (var (group, records) in wire["instructions"]!.AsObject().ToList())
			{
				foreach (var record in records!.AsArray().Select(item => item!.AsObject()))
				{
					var itemKey = record["itemKey"]!.GetValue<string>();
					var keyHash = Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(itemKey)))[..16];
					var file = $"instructions/{group}/{Slug(itemKey, mirror)}--{keyHash}--r{record["revision"]!.GetValue<int>()}.md";
					WriteFile(file, record["body"]!.GetValue<string>());
					record["body"] = file;
				}
			}

			var manifest = new JsonObject
			{
				["format"] = Format,
				["version"] = Version,
				["projectId"] = projectId,
			};
			if (!mirror)
			{
				manifest["generatedAt"] = Timestamp(DateTime.UtcNow);
			}

			manifest["instructionsIncluded"] = includeInstructions;
			manifest["documents"] = documents;
			if (tenant is not null)
			{
				foreach (var (path, content) in TenantArchive.Files(tenant))
				{
					WriteBytes(path, content);
				}

				manifest["tenant"] = new JsonObject { ["file"] = TenantArchive.IndexFile };
			}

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
	/// <exception cref="ArchiveException">The archive is damaged, has an unsupported version (only version 3 is supported), or a path leaves the archive.</exception>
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

		var readBytes = BytesReader(root);
		string ReadFile(string file) => Utf8.GetString(readBytes(file));

		var manifestNode = ParseJson(ReadFile("manifest.json"), "manifest.json");
		if (manifestNode is not JsonObject header || header["format"]?.GetValue<object>() is not JsonElement { ValueKind: JsonValueKind.String } format || format.GetString() != Format
			|| !IsPositiveInteger(header["version"], out var version))
		{
			throw new ArchiveException("Invalid project archive: manifest.json: expected the format \"agent-logbook-project\" and a positive integer version.");
		}

		if (version < Version)
		{
			throw new ArchiveException(
				$"Unsupported project archive version: {version}. Archive versions 1 and 2 cannot be read: their history steps hold hashes that are no longer used. Export the project again from the database. Supported version: {Version}.");
		}

		if (version > Version)
		{
			throw new ArchiveException($"Unsupported project archive version: {version}. Supported version: {Version}.");
		}

		var content = ReadStructure(manifestNode, ReadFile);
		return ((JsonObject)manifestNode).ContainsKey("tenant") ? content with { Tenant = TenantArchive.Read(readBytes) } : content;
	}

	private static Func<string, byte[]> BytesReader(string root) => file =>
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
			return File.ReadAllBytes(resolved);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new ArchiveException($"The archive file cannot be read: {file}.");
		}
	};

	/// <summary>Reads and checks the tenant section from a folder named <c>tenant</c> (the folder <c>&lt;tenant-id&gt;/tenant/</c> of the Git mirror).</summary>
	/// <exception cref="ArchiveException">The folder is not named tenant, is damaged, or breaks a rule of the tenant section.</exception>
	public static TenantArchiveContent ReadTenantFolder(string tenantFolder)
	{
		string root;
		try
		{
			var full = ArchivePaths.RealPath(tenantFolder);
			if (!string.Equals(Path.GetFileName(full), TenantArchive.Folder, StringComparison.Ordinal) || Path.GetDirectoryName(full) is not { } parent)
			{
				throw new ArchiveException($"The tenant folder must be named {TenantArchive.Folder}: {tenantFolder}.");
			}

			root = parent;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new ArchiveException($"The tenant folder cannot be read: {tenantFolder}.");
		}

		return TenantArchive.Read(BytesReader(root));
	}

	private static ProjectArchiveContent ReadStructure(JsonNode manifestNode, Func<string, string> read)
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

		// A plan entry shares the file of its plan. Every other document has its own file.
		var paths = documents.Where(document => document["section"]!.GetValue<string>() != "planEntries").Select(document => document["file"]!.GetValue<string>())
			.Concat(documents.Where(document => document["section"]!.GetValue<string>() == "planEntries").Select(document => document["file"]!.GetValue<string>()).Distinct()).ToList();
		if (paths.Distinct().Count() != paths.Count)
		{
			throw new ArchiveException("Duplicate archive document path.");
		}

		var planTexts = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
		var claimed = new HashSet<(string File, string Reference)>();
		var edits = new List<(string Section, string Id)>();
		foreach (var document in documents)
		{
			var section = document["section"]!.GetValue<string>();
			var id = document["id"]!.GetValue<string>();
			var file = document["file"]!.GetValue<string>();
			var head = wire["chains"]![section]!.AsArray().Select(chain => chain!["head"]!.AsObject()).First(candidate => candidate["id"]!.GetValue<string>() == id);
			string body;
			if (section == "planEntries")
			{
				if (!planTexts.TryGetValue(file, out var texts))
				{
					planTexts[file] = texts = PlanEntryFile.Decode(file, read(file));
				}

				var reference = head["reference"]!.GetValue<string>();
				body = texts.TryGetValue(reference, out var found) ? found : throw new ArchiveException($"Invalid plan entry file {file}: the entry {reference} is missing.");
				claimed.Add((file, reference));
			}
			else
			{
				body = read(file);
			}

			SetHeadText(head, body);
			if (HashText(body) != document["originalHash"]!.GetValue<string>())
			{
				edits.Add((section, id));
			}
		}

		foreach (var (file, texts) in planTexts)
		{
			if (texts.Keys.FirstOrDefault(reference => !claimed.Contains((file, reference))) is { } unknown)
			{
				throw new ArchiveException($"Invalid plan entry file {file}: the entry {unknown} is not in the manifest.");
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
		// An edited record has no stored original text to check, so the edit seals its new head before the check.
		var edited = ApplyEdits(Decode(wire), edits);
		ProjectBundle.Validate(edited.Bundle, projectId);
		return new ProjectArchiveContent(
			edited.Bundle,
			new ArchiveManifest(projectId, instructionsIncluded, [.. documents.Select(document => new ArchiveDocument(
				document["section"]!.GetValue<string>(), document["id"]!.GetValue<string>(), document["file"]!.GetValue<string>(), document["originalHash"]!.GetValue<string>()))]),
			edited.References);
	}

	/// <summary>The bundle with every list in a fixed order, so that the same records give the same files whatever order the store returned.</summary>
	private static MigrationBundle Sorted(MigrationBundle bundle)
	{
		static List<T> By<T>(IEnumerable<T> items, Func<T, string> key) => [.. items.OrderBy(key, StringComparer.Ordinal)];
		var chains = bundle.Chains;
		var instructions = bundle.Instructions;
		return new MigrationBundle(
			new CanonicalChainBundle(
				By(chains.Entities, chain => chain.Head.Id),
				By(chains.Contexts, chain => chain.Head.Id),
				By(chains.ContextTerms, chain => chain.Head.Id),
				By(chains.IssueComments, chain => chain.Head.Id),
				By(chains.PlanEntries, chain => chain.Head.Id),
				chains.CompletionObservations is null ? null : By(chains.CompletionObservations, record => record.Id),
				By(chains.Users, user => user.Id)),
			By(bundle.Relations, relation => $"{relation.FromId}|{relation.ToId}|{relation.Type}"),
			By(bundle.IssueBreakdownDrafts, draft => draft.Id),
			By(bundle.ProjectSettings, settings => $"{settings.ProjectId}|{settings.ProspectorSettings}"),
			new MigrationInstructions(
				By(instructions.Overrides, item => $"{item.ItemKey}|{item.Kind}"),
				By(instructions.PersonalFragments, item => $"{item.ItemKey}|{item.Revision:D9}"),
				By(instructions.History, item => $"{item.ItemKey}|{item.Revision:D9}|{item.IsDefault}|{item.Kind}")));
	}

	/// <summary>
	/// Turns each edited record (its head already holds the edited text) into a new revision that the archive editor user wrote. The reverse patch to the
	/// older text needs that text, and the archive does not hold it, so the record keeps no older steps: its history before the edit is cut (see the
	/// remark at the end of the chain check in <see cref="ProjectBundle"/>).
	/// </summary>
	private static (MigrationBundle Bundle, List<string> References) ApplyEdits(MigrationBundle bundle, List<(string Section, string Id)> edits)
	{
		var editor = StableIdentity.DeriveUser("archive:markdown-edit");
		var now = Timestamp(DateTime.UtcNow);
		var references = new List<string>();
		var chains = bundle.Chains;

		foreach (var edit in edits)
		{
			switch (edit.Section)
			{
				case "entities":
					chains = chains with
					{
						Entities = Replace(chains.Entities, chain => chain.Head.Id == edit.Id, chain =>
						{
							var head = chain.Head with { BodySource = "authored", Revision = chain.Head.Revision + 1, UpdatedAt = now, UpdatedBy = editor.Id };
							head = head with { ContentHash = ProjectBundle.HeadHash(head) };
							references.Add(head.Reference);
							return new CanonicalEntityChain(head, []);
						}),
					};
					break;
				case "contexts":
					chains = chains with
					{
						Contexts = Replace(chains.Contexts, chain => chain.Head.Id == edit.Id, chain =>
						{
							var head = chain.Head with { Revision = chain.Head.Revision + 1, UpdatedAt = now, UpdatedBy = editor.Id };
							head = head with { ContentHash = ProjectBundle.HeadHash(head) };
							references.Add(head.Reference);
							return new CanonicalContextChain(head, []);
						}),
					};
					break;
				case "contextTerms":
					chains = chains with
					{
						ContextTerms = Replace(chains.ContextTerms, chain => chain.Head.Id == edit.Id, chain =>
						{
							var head = chain.Head with { Revision = chain.Head.Revision + 1, UpdatedAt = now, UpdatedBy = editor.Id };
							head = head with { ContentHash = ProjectBundle.HeadHash(head) };
							references.Add(head.Reference);
							return new CanonicalContextTermChain(head, []);
						}),
					};
					break;
				case "issueComments":
					chains = chains with
					{
						IssueComments = Replace(chains.IssueComments, chain => chain.Head.Id == edit.Id, chain =>
						{
							var head = chain.Head with { Revision = chain.Head.Revision + 1, UpdatedAt = now, UpdatedBy = editor.Id };
							head = head with { ContentHash = ProjectBundle.HeadHash(head) };
							references.Add(head.Reference);
							return new CanonicalIssueCommentChain(head, []);
						}),
					};
					break;
				default:
					chains = chains with
					{
						PlanEntries = Replace(chains.PlanEntries, chain => chain.Head.Id == edit.Id, chain =>
						{
							var head = chain.Head with { Revision = chain.Head.Revision + 1, UpdatedAt = now, UpdatedBy = editor.Id };
							head = head with { ContentHash = ProjectBundle.HeadHash(head) };
							references.Add(head.Reference);
							return new CanonicalPlanEntryChain(head, []);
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
		var node = JsonTypes.SerializeToNode(bundle, RpcWire.JsonOptions)!;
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
		JsonTypes.Deserialize<MigrationBundle>(wire, RpcWire.JsonOptions) ?? throw new ArchiveException("Invalid project archive: structure.json: expected an object.");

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
			CheckText(checkedDocument.RootElement);
			return node;
		}
		catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
		{
			throw new ArchiveException($"Invalid project archive: {file}: {exception.Message}");
		}
	}

	/// <summary>Reads every string and member name once, so a lone UTF-16 surrogate escape fails here and not later as a raw exception.</summary>
	/// <exception cref="InvalidOperationException">A string holds a lone surrogate.</exception>
	internal static void CheckText(JsonElement element)
	{
		switch (element.ValueKind)
		{
			case JsonValueKind.String:
				_ = element.GetString();
				break;
			case JsonValueKind.Array:
				foreach (var item in element.EnumerateArray())
				{
					CheckText(item);
				}

				break;
			case JsonValueKind.Object:
				foreach (var property in element.EnumerateObject())
				{
					_ = property.Name;
					CheckText(property.Value);
				}

				break;
		}
	}

	private static bool IsPositiveInteger(JsonNode? node, out long value)
	{
		value = 0;
		return node is JsonValue json && json.GetValueKind() == JsonValueKind.Number && json.TryGetValue(out value) && value > 0;
	}

	/// <summary>The lower-case hexadecimal SHA-256 of the UTF-8 text: the <c>originalHash</c> of a document.</summary>
	internal static string HashText(string text) => Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(text)));

	private static string Timestamp(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

	/// <summary>A readable, safe file name part of a title: ASCII letters and digits with single dashes, at most 64 characters.</summary>
	/// <summary>
	/// The file-name part of a title or key. In a mirror, the text goes through the secret redactor first, so a secret in a title or an item key
	/// never reaches a path in git. The rule: the secret-like text becomes its placeholder, and the placeholder is slugged
	/// (<c>[REDACTED:github-token]</c> gives <c>redacted-github-token</c>). The manifest keeps the same path, so the read resolves it.
	/// </summary>
	internal static string Slug(string title, bool redact) => Slug(redact ? Mirror.SecretRedactor.Redact("name", title).Text : title);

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
