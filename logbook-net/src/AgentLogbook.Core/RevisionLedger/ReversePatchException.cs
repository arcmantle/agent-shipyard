namespace AgentLogbook.Core.RevisionLedger;

/// <summary>
/// A reverse patch cannot be applied: it has an unsupported format, or it is malformed or does not fit
/// the text it is applied to.
/// </summary>
public sealed class ReversePatchException(string message) : FormatException(message);
