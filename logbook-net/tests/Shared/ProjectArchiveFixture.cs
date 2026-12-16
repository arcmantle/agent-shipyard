using System.Text;
using System.Text.Json.Nodes;

namespace AgentLogbook.Testing;

/// <summary>The project archive fixture, <c>Fixtures/project-archive.json</c>: a JSON file that holds the text of each archive file.</summary>
internal static class ProjectArchiveFixture
{
	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

	/// <summary>Unpacks a fixture archive (version 1 by default) into a new folder and returns the folder of the archive.</summary>
	public static string Unpack(string fixture = "project-archive.json")
	{
		var root = Directory.CreateTempSubdirectory("logbook-archive-").FullName;
		var archive = Path.Combine(root, "archive");
		var files = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture)))!["files"]!.AsObject();
		foreach (var (name, text) in files)
		{
			var target = Path.Combine(root, name);
			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			// A text file is a string. A binary file is an object with its bytes in base64.
			if (text is JsonObject binary)
			{
				File.WriteAllBytes(target, Convert.FromBase64String(binary["base64"]!.GetValue<string>()));
				continue;
			}

			File.WriteAllText(target, text!.GetValue<string>(), Utf8);
		}

		return archive;
	}
}
