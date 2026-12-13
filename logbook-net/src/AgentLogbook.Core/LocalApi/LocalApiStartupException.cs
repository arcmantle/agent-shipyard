namespace AgentLogbook.Core.LocalApi;

/// <summary>The Local API host did not start. No discovery file was published.</summary>
public sealed class LocalApiStartupException : Exception
{
	public LocalApiStartupException(string message)
		: base(message)
	{
	}

	public LocalApiStartupException(string message, Exception innerException)
		: base(message, innerException)
	{
	}
}
