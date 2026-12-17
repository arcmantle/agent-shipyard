using System.Text.Json.Nodes;

namespace AgentLogbook.Core.RevisionLedger;

/// <summary>One reverse patch of a record with the revision it belongs to. The patch turns that revision into the one before it.</summary>
public sealed record HistoryPatch(int Revision, ReverseFieldPatchTransition Patch);

/// <summary>One version of a record that a replay could build.</summary>
public sealed record ReplayedVersion(int Revision, JsonObject State);

/// <summary>
/// The result of a history replay: the usable versions from the head down, and, when the replay stopped, a clear statement that older versions are
/// not available. A patch that cannot be applied is a normal result, not an error for the whole history.
/// </summary>
/// <param name="Versions">The usable versions, newest first. The first one is the head.</param>
/// <param name="OldestAvailableRevision">The oldest revision that could be built, or null when the whole history is available.</param>
/// <param name="UnavailableMessage">The statement for the reader, or null when the whole history is available.</param>
public sealed record HistoryReplayResult(IReadOnlyList<ReplayedVersion> Versions, int? OldestAvailableRevision, string? UnavailableMessage)
{
	public bool IsComplete => UnavailableMessage is null;
}

/// <summary>Builds the old versions of a record from its head and its reverse patches.</summary>
public static class HistoryReplay
{
	/// <summary>
	/// Walks from the head state down to revision 1. The replay stops at the first patch that is missing or cannot be applied; the versions
	/// that were built before that point are returned with a statement that the older versions are not available.
	/// </summary>
	public static HistoryReplayResult Replay(JsonObject headState, int headRevision, IEnumerable<HistoryPatch> patches, IReadOnlyList<ReversePatchField> registry)
	{
		ArgumentNullException.ThrowIfNull(headState);
		ArgumentNullException.ThrowIfNull(patches);
		ArgumentNullException.ThrowIfNull(registry);

		var byRevision = new Dictionary<int, HistoryPatch>();
		foreach (var patch in patches)
		{
			byRevision.TryAdd(patch.Revision, patch);
		}

		var versions = new List<ReplayedVersion> { new(headRevision, (JsonObject)headState.DeepClone()) };
		var state = headState;
		for (var revision = headRevision; revision > 1; revision--)
		{
			string reason;
			if (!byRevision.TryGetValue(revision, out var step))
			{
				reason = "the stored patch is missing";
			}
			else
			{
				try
				{
					state = ReverseFieldPatch.Apply(state, step.Patch, registry);
					versions.Add(new ReplayedVersion(revision - 1, state));
					continue;
				}
				catch (ReversePatchException exception)
				{
					reason = exception.Message;
				}
			}

			return new HistoryReplayResult(
				versions,
				revision,
				$"Revision {revision - 1} and older versions are not available: the stored patch of revision {revision} cannot be applied ({reason}).");
		}

		return new HistoryReplayResult(versions, null, null);
	}
}
