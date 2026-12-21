using System.Text.Json;
using Xunit;

namespace Arcmantle.ThemeStudio.Tests;

public sealed class CanvasScriptTypesParityTests
{
	[Fact]
	public void DeclarationsSource_matches_shared_canvas_types_file_and_has_no_legacy_branding()
	{
		var animationsDir = ThemeDefaultsAndModelsTests.ResolveAnimationsDirectory();
		var diskFile = Path.Combine(animationsDir, CanvasScriptTypes.DeclarationsFileName);
		Assert.True(File.Exists(diskFile), $"Expected {diskFile} to exist.");

		var expected = File.ReadAllText(diskFile).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
		var actual = CanvasScriptTypes.DeclarationsSource.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');

		Assert.Equal(expected, actual);
		Assert.DoesNotContain("Quartermaster", actual, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("Agent Logbook", actual, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void TsConfigSource_is_valid_json_and_includes_declarations_file()
	{
		using var doc = JsonDocument.Parse(CanvasScriptTypes.TsConfigSource);
		var include = doc.RootElement.GetProperty("include").EnumerateArray().Select(e => e.GetString()).ToArray();
		Assert.Contains("*.ts", include);
		Assert.Contains(CanvasScriptTypes.DeclarationsFileName, include);
	}
}
