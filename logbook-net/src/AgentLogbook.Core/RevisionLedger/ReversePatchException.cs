namespace AgentLogbook.Core.RevisionLedger;

/// <summary>
/// A reverse patch cannot be applied: it has an unsupported format, a broken hash chain, or
/// malformed content.
/// </summary>
public sealed class ReversePatchException(string message) : FormatException(message);
