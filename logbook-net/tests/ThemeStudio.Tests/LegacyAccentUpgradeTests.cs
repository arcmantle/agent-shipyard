using System.Text.Json;

namespace ThemeStudio.Tests;

public class LegacyAccentUpgradeTests
{
	[Test]
	public async Task Old_built_in_blue_accent_moves_to_the_current_default_and_other_keys_stay()
	{
		var stored = """{"--accent":"#2e70e5","--accent-soft":"rgba(108, 180, 255, 0.16)","--accent-hover":"#4285f4","--bg-canvas":"#123456"}""";

		var upgraded = ThemeDefaults.UpgradeLegacyAccentTokens("dark", stored);

		await Assert.That(upgraded).IsNotNull();
		var tokens = JsonSerializer.Deserialize<Dictionary<string, string>>(upgraded!)!;
		await Assert.That(tokens["--accent"]).IsEqualTo("#d6ad4f");
		await Assert.That(tokens["--accent-soft"]).IsEqualTo("rgba(214, 173, 79, 0.16)");
		await Assert.That(tokens["--accent-hover"]).IsEqualTo("#e8c46a");
		await Assert.That(tokens["--bg-canvas"]).IsEqualTo("#123456");
	}

	[Test]
	public async Task An_accent_the_user_chose_is_not_replaced()
	{
		var stored = """{"--accent":"#ff0000","--accent-soft":"rgba(108, 180, 255, 0.16)"}""";

		var upgraded = ThemeDefaults.UpgradeLegacyAccentTokens("dark", stored);

		var tokens = JsonSerializer.Deserialize<Dictionary<string, string>>(upgraded!)!;
		await Assert.That(tokens["--accent"]).IsEqualTo("#ff0000");
		await Assert.That(tokens["--accent-soft"]).IsEqualTo("rgba(214, 173, 79, 0.16)");
	}

	[Test]
	public async Task Current_tokens_and_unknown_themes_are_left_alone()
	{
		await Assert.That(ThemeDefaults.UpgradeLegacyAccentTokens("dark", ThemeDefaults.QuartermasterDarkTokensJson)).IsNull();
		await Assert.That(ThemeDefaults.UpgradeLegacyAccentTokens("mine", """{"--accent":"#2e70e5"}""")).IsNull();
	}
}
