namespace AgentWayfinder.Core.Graph;

public static class Confidence
{
	public const string Extracted = "extracted";
	public const string Inferred = "inferred";
	public const string Ambiguous = "ambiguous";

	public static bool IsValid(string? value) =>
		string.Equals(value, Extracted, StringComparison.Ordinal) ||
		string.Equals(value, Inferred, StringComparison.Ordinal) ||
		string.Equals(value, Ambiguous, StringComparison.Ordinal);
}
