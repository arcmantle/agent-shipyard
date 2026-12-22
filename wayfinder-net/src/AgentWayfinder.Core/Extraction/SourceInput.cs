namespace AgentWayfinder.Core.Extraction;

public readonly record struct SourceInput(
	string ProjectId,
	string SourcePath,
	ReadOnlyMemory<byte> Contents,
	bool OmitCatalogUnits = false);
