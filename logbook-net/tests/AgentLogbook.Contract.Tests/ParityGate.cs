namespace AgentLogbook.Contract.Tests;

/// <summary>
/// Skips a test unless <c>AGENT_LOGBOOK_PARITY_GATE=1</c>. The parity corpus is a separate database gate: a plain <c>dotnet test</c> of the solution must stay fast and must not start the hosts of the corpus.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class ParityGateAttribute() : SkipAttribute($"The parity corpus is a separate gate. Set {Variable}=1 to run it (see README.md, Contract tests).")
{
	internal const string Variable = "AGENT_LOGBOOK_PARITY_GATE";

	/// <summary>The number of parity workers (each has its own host and database). Default: the processor count, at most 4. <c>AGENT_LOGBOOK_PARITY_WORKERS</c> overrides it.</summary>
	internal static int Workers { get; } = int.TryParse(Environment.GetEnvironmentVariable("AGENT_LOGBOOK_PARITY_WORKERS"), out var count) && count > 0
		? count
		: Math.Clamp(Environment.ProcessorCount, 1, 4);

	public override Task<bool> ShouldSkip(TestRegisteredContext context) =>
		Task.FromResult(Environment.GetEnvironmentVariable(Variable) != "1");
}
